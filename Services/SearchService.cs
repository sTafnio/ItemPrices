using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;

namespace ItemPrices.Services;

/// <summary>
/// Handles searching for expensive item variations and building combined queries.
/// </summary>
public sealed class SearchService(IPoEApiClient api, TradeStatsService statsService, int maxStatFiltersPerSearch = 150)
{
    /// <summary>How many of the cheapest matching listings to inspect per chunk search.</summary>
    private const int MaxItemsPerVariationSearch = 40;

    /// <summary>Abort a config after this many consecutive fetch failures to avoid hammering the API forever.</summary>
    private const int MaxConsecutiveFetchFailures = 5;

    private readonly int _maxFilters = maxStatFiltersPerSearch > 0 ? maxStatFiltersPerSearch : 150;

    /// <summary>
    /// A single thing we want to price: an option of an enumerated stat, or a distinct mod pattern.
    /// </summary>
    private sealed record Candidate(string Key, string DisplayName, StatFilter Filter, string MatchToken);

    /// <summary>
    /// Strategy that picks which candidate(s) a fetched item corresponds to. An item can legitimately
    /// satisfy several candidates at once (e.g. Balance of Terror grants two mods per curse), so this
    /// returns every match, not just the first. Receives the item and the still-unmatched candidates.
    /// </summary>
    private delegate IReadOnlyList<Candidate> MatchStrategy(ResultItem item, IReadOnlyList<Candidate> available);

    /// <summary>
    /// Collect expensive variations for a config above the threshold.
    /// </summary>
    public async Task<List<SearchFilter>> CollectExpensiveVariationsAsync(
        ItemSearchConfig config,
        CurrencyRates rates,
        decimal threshold,
        CancellationToken cancellationToken = default)
    {
        var enumeratePattern = config.Patterns.FirstOrDefault(p => p.EnumerateOptions);

        var (candidates, matcher) = enumeratePattern is not null
            ? await BuildOptionCandidatesAsync(enumeratePattern).ConfigureAwait(false)
            : await BuildPatternCandidatesAsync(config).ConfigureAwait(false);

        if (candidates.Count == 0) return [];

        var priced = await CollectPricedAsync(candidates, config.Constraints, matcher, rates, cancellationToken)
            .ConfigureAwait(false);

        // Report variations we never found a price for (independent of threshold).
        var pricedKeys = priced.Select(p => p.Candidate.Key).ToHashSet();
        var missing = candidates.Where(c => !pricedKeys.Contains(c.Key)).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine($"  [INFO] No price info found for {missing.Count} variations:");
            foreach (var m in missing)
            {
                Console.WriteLine($"    - {m.DisplayName}");
            }
        }

        return priced
            .Where(p => p.Price >= threshold)
            .Select(p => new SearchFilter(p.Candidate.Filter.StatId, p.Candidate.Filter.OptionId, p.Candidate.DisplayName))
            .ToList();
    }

    /// <summary>
    /// Build a trade query that isolates a single Foulborn variant: the exact unique (name + base),
    /// mutated only, requiring all of the variant's own mutation mods present ("and") while excluding
    /// every other mutation mod of the same unique ("not"). The exclusion is what prevents a
    /// multi-mutation listing that merely shares one mod from polluting the variant's price.
    /// Callers must skip variants with no <see cref="FoulbornOverviewVariant.TradeStatIds"/> — without
    /// required mods the query would degenerate into "any foulborn of this unique except …".
    /// </summary>
    public static TradeQuery BuildVariantIsolationQuery(
        FoulbornOverviewGroup group,
        FoulbornOverviewVariant variant,
        GameVersion version)
    {
        if (variant.TradeStatIds.Count == 0)
        {
            throw new ArgumentException(
                "Variant has no trade stat IDs; it cannot be precisely isolated.", nameof(variant));
        }

        return TradeQueryBuilder.ForUniques()
            .WithName(group.BaseName)
            .WithType(group.BaseType)
            .OnlyFoulborn()
            .NotCorrupted()
            .WithStatFilters(variant.TradeStatIds.Select(StatFilter.Simple))
            .WithStatGroupType("and")
            .ExcludeStats(group.OtherMutationStatIds(variant))
            .WithVersion(version)
            .Build();
    }

    /// <summary>
    /// Build a trade query for the clean base unique — same name and base type, explicitly
    /// <em>not</em> foulborn and uncorrupted, so foulborn/corrupted listings don't pollute the base price.
    /// </summary>
    public static TradeQuery BuildBaseQuery(FoulbornOverviewGroup group, GameVersion version) =>
        TradeQueryBuilder.ForUniques()
            .WithName(group.BaseName)
            .WithType(group.BaseType)
            .NotFoulborn()
            .NotCorrupted()
            .WithVersion(version)
            .Build();

    /// <summary>How many of the cheapest matching listings to inspect when verifying a single query.</summary>
    private const int MaxVerifyItemsToInspect = 20;

    /// <summary>
    /// Run one trade query and return the cheapest live listing we can price in divine, or null if
    /// the search matched nothing (or nothing priced/convertible). This is the "double check": it
    /// confirms a Foulborn variant actually exists on trade at a real price rather than trusting
    /// poe.ninja's number.
    /// </summary>
    public async Task<VerifiedListing?> VerifyCheapestAsync(
        TradeQuery query,
        CurrencyRates rates,
        CancellationToken cancellationToken = default)
    {
        var json = TradeQuerySerializer.ToJson(query);
        var (searchId, itemIds) = await api.SearchAsync(json, cancellationToken).ConfigureAwait(false);
        if (searchId is null || itemIds.Count == 0) return null;

        var url = api.GetSearchUrl(searchId);
        var inspected = 0;

        // itemIds arrive cheapest-first (the query sorts by price asc); the first priced,
        // convertible listing is the market price. Skip offer-only and unknown-currency listings.
        foreach (var batch in itemIds.Chunk(10))
        {
            if (inspected >= MaxVerifyItemsToInspect) break;
            cancellationToken.ThrowIfCancellationRequested();

            var fetch = await api.FetchItemsAsync(batch, searchId, cancellationToken).ConfigureAwait(false);
            inspected += batch.Length;
            if (fetch.Status != FetchStatus.Success) continue;

            foreach (var item in fetch.Items)
            {
                if (item.Listing?.Price is not { } price) continue;
                if (rates.ConvertToDivine(price.Amount, price.Currency) is { } div)
                {
                    return new VerifiedListing(div, itemIds.Count, url);
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Create combined search(es) from filters and return search URLs.
    /// </summary>
    public async Task<List<string>> CreateCombinedSearchesAsync(
        IReadOnlyList<SearchFilter> filters,
        ItemConstraints? constraints = null,
        int? maxFiltersPerSearch = null,
        CancellationToken cancellationToken = default)
    {
        var urls = new List<string>();
        var chunkSize = maxFiltersPerSearch ?? _maxFilters;

        foreach (var chunk in filters.Chunk(chunkSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var statFilters = chunk.Select(f =>
                f.OptionId.HasValue
                    ? StatFilter.WithOption(f.StatId, f.OptionId.Value)
                    : StatFilter.Simple(f.StatId));

            var query = BuildQuery(constraints ?? ItemConstraints.None, statFilters);
            var (searchId, _) = await api.SearchAsync(query, cancellationToken).ConfigureAwait(false);

            if (searchId is not null)
            {
                urls.Add(api.GetSearchUrl(searchId));
            }
        }

        return urls;
    }

    // --- Candidate builders ---------------------------------------------------

    private async Task<(List<Candidate> Candidates, MatchStrategy Matcher)> BuildOptionCandidatesAsync(StatPattern pattern)
    {
        // Prefer the stable stat ID; fall back to resolving it from text (legacy configs).
        string? statId;
        IReadOnlyDictionary<int, string> allOptions;
        if (pattern.StatId is not null)
        {
            statId = pattern.StatId;
            allOptions = await statsService.LoadStatOptionsAsync(statId).ConfigureAwait(false);
        }
        else
        {
            (statId, allOptions) = await statsService.LoadStatOptionsByTextAsync(pattern.Text).ConfigureAwait(false);
        }

        if (statId is null)
        {
            Console.WriteLine($"  Could not find stat for pattern: {pattern.Text}");
            return ([], MatchByOption);
        }

        Console.WriteLine($"  Resolved to: {statId}");

        // allOptions values are already normalized by the stats cache.
        var candidates = allOptions
            .Select(kv => new Candidate(
                Key: $"opt:{kv.Key}",
                DisplayName: kv.Value,
                Filter: StatFilter.WithOption(statId, kv.Key),
                MatchToken: kv.Value))
            .ToList();

        return (candidates, MatchByOption);
    }

    private async Task<(List<Candidate> Candidates, MatchStrategy Matcher)> BuildPatternCandidatesAsync(ItemSearchConfig config)
    {
        var candidates = new List<Candidate>();
        var seenKeys = new HashSet<string>();
        var missingPatterns = new List<string>();

        foreach (var pattern in config.Patterns)
        {
            // Prefer the stable stat ID; fall back to resolving it from text (legacy configs).
            var id = pattern.StatId ?? await statsService.FindStatIdByTextAsync(pattern.Text).ConfigureAwait(false);
            if (id is null)
            {
                missingPatterns.Add(pattern.Text);
                continue;
            }

            // Dedup if multiple patterns resolve to the same stat id.
            if (!seenKeys.Add(id)) continue;

            // Match against the canonical stat text (what the item actually renders), not the
            // possibly-abbreviated config text. Falls back to config text if the stat has none.
            var canonical = await statsService.GetStatTextAsync(id).ConfigureAwait(false);

            candidates.Add(new Candidate(
                Key: id,
                DisplayName: pattern.Text,
                Filter: StatFilter.Simple(id),
                MatchToken: canonical ?? pattern.Text));
        }

        if (missingPatterns.Count > 0)
        {
            Console.WriteLine($"  [WARNING] Could not resolve {missingPatterns.Count}/{config.Patterns.Length} patterns:");
            foreach (var p in missingPatterns)
            {
                Console.WriteLine($"    - {p}");
            }
        }

        return (candidates, MatchByStat);
    }

    // --- Core collection driver (shared by both candidate kinds) --------------

    private async Task<List<(Candidate Candidate, decimal Price)>> CollectPricedAsync(
        IReadOnlyList<Candidate> candidates,
        ItemConstraints? constraints,
        MatchStrategy matcher,
        CurrencyRates rates,
        CancellationToken cancellationToken)
    {
        // Cheapest known price per candidate key.
        var results = new Dictionary<string, (Candidate Candidate, decimal Price)>();
        var attempted = new HashSet<string>();
        var consecutiveFetchFailures = 0;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunk = candidates
                .Where(c => !results.ContainsKey(c.Key) && !attempted.Contains(c.Key))
                .Take(_maxFilters)
                .ToList();

            if (chunk.Count == 0) break;

            var query = BuildQuery(constraints, chunk.Select(c => c.Filter));
            var (searchId, itemIds) = await api.SearchAsync(query, cancellationToken).ConfigureAwait(false);

            if (searchId is null || itemIds.Count == 0)
            {
                // Hard search error or genuinely nothing for these filters: don't retry this chunk.
                foreach (var c in chunk) attempted.Add(c.Key);
                continue;
            }

            var seen = new HashSet<string>();
            var fetchFailed = false;
            var itemsProcessed = 0;

            foreach (var batchIds in itemIds.Chunk(10))
            {
                if (itemsProcessed >= MaxItemsPerVariationSearch) break;

                var fetch = await api.FetchItemsAsync(batchIds, searchId, cancellationToken).ConfigureAwait(false);
                if (fetch.Status == FetchStatus.Failed)
                {
                    fetchFailed = true;
                    break; // Stop fetching this search; handled below with a bounded retry.
                }

                itemsProcessed += batchIds.Length;
                if (fetch.Status == FetchStatus.Empty) continue;

                MatchBatch(fetch.Items, chunk, seen, results, matcher, rates);

                if (seen.Count >= chunk.Count) break; // All candidates in chunk priced.
            }

            foreach (var key in seen) attempted.Add(key);

            if (fetchFailed)
            {
                if (++consecutiveFetchFailures >= MaxConsecutiveFetchFailures)
                {
                    Console.WriteLine($"  [ABORT] {MaxConsecutiveFetchFailures} consecutive fetch failures; stopping this item.");
                    break;
                }
                // Leave unseen candidates for a retry, but the counter bounds the loop.
            }
            else
            {
                consecutiveFetchFailures = 0;
                // If the search returned items but none matched any candidate, the chunk is exhausted.
                if (seen.Count == 0)
                {
                    foreach (var c in chunk) attempted.Add(c.Key);
                }
                // Otherwise the unseen candidates are retried in a narrower follow-up search.
            }
        }

        return results.Values.ToList();
    }

    /// <summary>
    /// Match a fetched batch of items (sorted ascending by price) to candidates, recording the cheapest price each.
    /// </summary>
    private static void MatchBatch(
        IReadOnlyList<ResultItem> items,
        IReadOnlyList<Candidate> chunk,
        HashSet<string> seen,
        Dictionary<string, (Candidate Candidate, decimal Price)> results,
        MatchStrategy matcher,
        CurrencyRates rates)
    {
        foreach (var item in items)
        {
            // Skip unpriced/offer-only listings so an unpriced cheapest item doesn't consume a candidate.
            if (item.Listing?.Price is null) continue;

            var amount = item.Listing.Price.Amount;
            var currency = item.Listing.Price.Currency;
            var priceInDiv = rates.ConvertToDivine(amount, currency);
            if (priceInDiv is null)
            {
                Console.WriteLine($"  [SKIP] Unknown currency '{currency}' ({amount} {currency}) - cannot price this listing.");
                continue;
            }

            var available = chunk.Where(c => !seen.Contains(c.Key)).ToList();
            if (available.Count == 0) break;

            // One item can satisfy several candidates; record its price for every match.
            foreach (var matched in matcher(item, available))
            {
                seen.Add(matched.Key);
                if (!results.TryGetValue(matched.Key, out var existing) || priceInDiv.Value < existing.Price)
                {
                    results[matched.Key] = (matched, priceInDiv.Value);
                    Console.WriteLine($"  [FOUND]  {priceInDiv:F2} div | {matched.DisplayName} ({amount} {currency})");
                }
            }
        }
    }

    // --- Match strategies -----------------------------------------------------

    /// <summary>
    /// Multi-stat matching: prefer the API's own stat IDs (<c>extended.hashes</c>) — authoritative and
    /// immune to mod-text wording differences. Falls back to canonical-text matching if a response
    /// carried no hash data. Returns every candidate the item has.
    /// </summary>
    private static IReadOnlyList<Candidate> MatchByStat(ResultItem item, IReadOnlyList<Candidate> available)
    {
        var statIds = item.Item.StatIds();
        if (statIds.Count > 0)
        {
            var present = statIds as HashSet<string> ?? new HashSet<string>(statIds, StringComparer.Ordinal);
            return available.Where(c => present.Contains(c.Filter.StatId)).ToList();
        }

        // Fallback: no hash data on this item — match by canonical mod text.
        var mods = NormalizedModTexts(item);
        if (mods.Count == 0) return [];

        var matches = new List<Candidate>();
        foreach (var c in available)
        {
            if (mods.Any(m => MatchMod(c.MatchToken, m))) matches.Add(c);
        }
        return matches;
    }

    /// <summary>
    /// Option matching: an option label is substituted into a stat template, so labels can be
    /// substrings of one another ("Large" vs "Very Large", "Sanctuary" vs "Sanctuary of Thought").
    /// Every variation shares the same stat ID, so IDs can't disambiguate here — pick the LONGEST
    /// option that appears in a mod as a whole token, avoiding misattribution to a shorter option.
    /// </summary>
    private static IReadOnlyList<Candidate> MatchByOption(ResultItem item, IReadOnlyList<Candidate> available)
    {
        var mods = NormalizedModTexts(item);
        foreach (var mod in mods)
        {
            var idx = BestWholeTokenIndex(mod, available, c => c.MatchToken);
            if (idx >= 0) return [available[idx]];
        }
        return [];
    }

    /// <summary>
    /// Normalized rendered mod texts (<c>description</c>) of an item's explicit mods;
    /// empty when the response carried none.
    /// </summary>
    private static List<string> NormalizedModTexts(ResultItem item) =>
        item.Item.ExplicitMods?
            .Select(m => m.Description)
            .OfType<string>()
            .Select(Normalize)
            .ToList() ?? [];

    /// <summary>
    /// Index of the item whose token is the LONGEST whole-token match inside <paramref name="mod"/>,
    /// or -1 if none match. Longest-wins disambiguates labels that are substrings of one another.
    /// </summary>
    internal static int BestWholeTokenIndex<T>(string mod, IReadOnlyList<T> items, Func<T, string> tokenOf)
    {
        var best = -1;
        var bestLen = -1;
        for (var i = 0; i < items.Count; i++)
        {
            var token = tokenOf(items[i]);
            if (token.Length > bestLen && ContainsWholeToken(mod, token))
            {
                best = i;
                bestLen = token.Length;
            }
        }
        return best;
    }

    /// <summary>Test seam: which label (if any) an item mod resolves to, by longest whole-token match.</summary>
    internal static string? BestOptionLabel(string normalizedMod, IReadOnlyList<string> optionLabels)
    {
        var idx = BestWholeTokenIndex(normalizedMod, optionLabels, s => s);
        return idx >= 0 ? optionLabels[idx] : null;
    }

    /// <summary>
    /// Test seam: indices of every pattern that matches at least one mod (anchored whole-line regex).
    /// Mirrors the canonical-text fallback in <see cref="MatchByStat"/> — used to assert that
    /// co-occurring mods on one item all get attributed.
    /// </summary>
    internal static List<int> MatchingPatternIndices(IReadOnlyList<string> mods, IReadOnlyList<string> patterns)
    {
        var result = new List<int>();
        for (var i = 0; i < patterns.Count; i++)
        {
            if (mods.Any(m => MatchMod(patterns[i], m))) result.Add(i);
        }
        return result;
    }

    /// <summary>
    /// True if <paramref name="needle"/> occurs in <paramref name="haystack"/> bounded by
    /// non-alphanumeric characters (or string ends), so "Large" does not match inside "Larger".
    /// </summary>
    internal static bool ContainsWholeToken(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(needle)) return false;

        var idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            var leftOk = idx == 0 || !char.IsLetterOrDigit(haystack[idx - 1]);
            var end = idx + needle.Length;
            var rightOk = end == haystack.Length || !char.IsLetterOrDigit(haystack[end]);
            if (leftOk && rightOk) return true;
            idx++;
        }
        return false;
    }

    private static readonly ConcurrentDictionary<string, Regex> RegexCache = new();

    private static Regex GetOrCreateRegex(string pattern)
    {
        return RegexCache.GetOrAdd(pattern, p =>
        {
            var normalized = Normalize(p);
            var escaped = Regex.Escape(normalized);
            // Replace \+# and -\# with \# so the sign is optional/absorbed in the number regex
            var handledSigns = escaped
                .Replace("\\+\\#", "\\#")
                .Replace("\\-\\#", "\\#")
                .Replace("+\\#", "\\#")
                .Replace("-\\#", "\\#")
                .Replace("\\+#", "#")
                .Replace("\\-#", "#");
            var regexStr = "^" + handledSigns.Replace("\\#", "(-?\\+?\\d+(?:\\.\\d+)?)").Replace("#", "(-?\\+?\\d+(?:\\.\\d+)?)") + "$";
            return new Regex(regexStr, RegexOptions.IgnoreCase | RegexOptions.Compiled);
        });
    }

    /// <summary>
    /// Matches a PoE stat pattern (with #) against an actual mod string from an item.
    /// </summary>
    internal static bool MatchMod(string pattern, string normalizedMod)
    {
        var regex = GetOrCreateRegex(pattern);
        return regex.IsMatch(normalizedMod);
    }

    /// <summary>
    /// Normalizes whitespace in a string (replaces newlines, tabs, and multiple spaces with a single space).
    /// </summary>
    private static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        return string.Join(" ", input.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Build a trade query from a constraint set and a list of stat filters.
    /// </summary>
    private string BuildQuery(ItemConstraints? constraints, IEnumerable<StatFilter> filters)
    {
        var builder = TradeQueryBuilder.FromConstraints(constraints)
            .WithStatFilters(filters)
            .WithVersion(api.CurrentVersion);

        return TradeQuerySerializer.ToJson(builder.Build());
    }
}

/// <summary>The cheapest live trade listing found for a query, priced in divine.</summary>
/// <param name="DivinePrice">Cheapest convertible listing price, in divine.</param>
/// <param name="ListingCount">Number of matching listings the search returned (approximate; API-capped).</param>
/// <param name="SearchUrl">Clickable pathofexile.com trade URL for the search.</param>
public sealed record VerifiedListing(decimal DivinePrice, int ListingCount, string SearchUrl);
