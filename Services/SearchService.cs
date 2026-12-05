using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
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
            .Select(p => new SearchFilter(
                p.Candidate.Filter.StatId,
                p.Candidate.Filter.OptionId,
                p.Candidate.DisplayName,
                p.Candidate.Filter.Min,
                p.Candidate.Filter.Max))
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
    /// Build the combined trade search URL(s) for a filter set, one per chunk of at most
    /// <paramref name="maxFiltersPerSearch"/> filters. Built locally: a trade search ID is the
    /// encoded query itself (<see cref="TradeSearchId"/>), so no search request (and no rate-limit
    /// budget) is spent. The site runs the search when the URL is opened.
    /// </summary>
    public List<string> BuildCombinedSearchUrls(
        IReadOnlyList<SearchFilter> filters,
        ItemConstraints? constraints = null,
        int? maxFiltersPerSearch = null)
    {
        var chunkSize = maxFiltersPerSearch ?? _maxFilters;

        return filters.Chunk(chunkSize)
            .Select(chunk => BuildQuery(
                constraints ?? ItemConstraints.None,
                chunk.Select(f => new StatFilter(f.StatId, f.OptionId, f.Min, f.Max))))
            .Select(query => api.GetSearchUrl(TradeSearchId.FromRequestJson(query)))
            .ToList();
    }

    // --- Combination price check -------------------------------------------

    /// <summary>Listings read per combination: one fetch request's worth.</summary>
    private const int CombinationListingsToRead = 10;

    /// <summary>
    /// Price every combination of <see cref="ItemSearchConfig.ModsPerItem"/> of the config's patterns
    /// (Split Personality: 2 of 9 mods, 36 combinations). Each combination is one "and" search, so the
    /// site returns only listings that carry all of its mods, plus one fetch of the 10 cheapest. Results
    /// are yielded as they come in, so a cancelled run keeps what it priced. A run stops after
    /// <see cref="MaxConsecutiveFetchFailures"/> failed combinations in a row, since a dead league or an
    /// expired session fails every search alike.
    /// </summary>
    public async IAsyncEnumerable<CombinationPrice> PriceCombinationsAsync(
        ItemSearchConfig config,
        CurrencyRates rates,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var skipped = config.Patterns.Length - CombinationPatterns(config).Count;
        if (skipped > 0)
        {
            Console.WriteLine($"  [WARNING] {skipped} pattern(s) of {config.Name} have no statId and were left out of the combinations.");
        }

        var consecutiveFailures = 0;
        foreach (var combination in Combinations(CombinationPatterns(config), config.ModsPerItem ?? 1))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var price = await PriceCombinationAsync(config.Constraints, combination, rates, cancellationToken)
                .ConfigureAwait(false);
            yield return price;

            consecutiveFailures = price.Failed ? consecutiveFailures + 1 : 0;
            if (consecutiveFailures >= MaxConsecutiveFetchFailures)
            {
                Console.WriteLine($"\n  [ABORT] {MaxConsecutiveFetchFailures} combinations in a row failed; stopping.");
                yield break;
            }
        }
    }

    /// <summary>How many searches <see cref="PriceCombinationsAsync"/> runs for a config.</summary>
    public static long CombinationCount(ItemSearchConfig config) =>
        Binomial(CombinationPatterns(config).Count, config.ModsPerItem ?? 1);

    /// <summary>The patterns that take part in combinations: those with a stat ID to search by.</summary>
    private static List<StatPattern> CombinationPatterns(ItemSearchConfig config) =>
        config.Patterns.Where(p => !string.IsNullOrWhiteSpace(p.StatId)).ToList();

    private async Task<CombinationPrice> PriceCombinationAsync(
        ItemConstraints constraints,
        IReadOnlyList<StatPattern> combination,
        CurrencyRates rates,
        CancellationToken cancellationToken)
    {
        var mods = combination.Select(p => p.Text).ToList();
        var json = BuildCombinationQuery(constraints, combination, api.CurrentVersion);

        var (searchId, itemIds) = await api.SearchAsync(json, cancellationToken).ConfigureAwait(false);
        // The search ID is the encoded query, so a failed search still gets a working link.
        var url = api.GetSearchUrl(searchId ?? TradeSearchId.FromRequestJson(json));

        if (searchId is null) return new CombinationPrice(mods, null, null, 0, url, Failed: true);
        if (itemIds.Count == 0) return new CombinationPrice(mods, null, null, 0, url);

        var fetch = await api.FetchItemsAsync(itemIds.Take(CombinationListingsToRead), searchId, cancellationToken)
            .ConfigureAwait(false);
        if (fetch.Status == FetchStatus.Failed)
        {
            return new CombinationPrice(mods, null, null, itemIds.Count, url, Failed: true);
        }

        // Listings arrive cheapest first. Offer-only and unknown-currency listings have no divine price.
        var prices = fetch.Items
            .Select(i => i.Listing?.Price is { } p ? rates.ConvertToDivine(p.Amount, p.Currency) : null)
            .OfType<decimal>()
            .Order()
            .ToList();

        return new CombinationPrice(mods, prices.Count > 0 ? prices[0] : null, Median(prices), itemIds.Count, url);
    }

    /// <summary>
    /// The search for one combination: the config's constraints (name, base, rarity) and an "and" group
    /// requiring every mod of it.
    /// </summary>
    internal static string BuildCombinationQuery(
        ItemConstraints constraints,
        IEnumerable<StatPattern> combination,
        GameVersion version) =>
        TradeQuerySerializer.ToJson(TradeQueryBuilder.FromConstraints(constraints)
            .WithStatFilters(combination.Select(p => new StatFilter(p.StatId!, null, p.Min, p.Max)))
            .WithStatGroupType("and")
            .WithVersion(version)
            .Build());

    /// <summary>Every <paramref name="size"/>-element combination of <paramref name="items"/>, in index order.</summary>
    internal static IEnumerable<T[]> Combinations<T>(IReadOnlyList<T> items, int size)
    {
        if (size <= 0 || size > items.Count) yield break;

        var index = Enumerable.Range(0, size).ToArray();
        while (true)
        {
            yield return index.Select(i => items[i]).ToArray();

            // Advance the rightmost index that still has room, and reset the ones after it.
            var pos = size - 1;
            while (pos >= 0 && index[pos] == items.Count - size + pos) pos--;
            if (pos < 0) yield break;

            index[pos]++;
            for (var j = pos + 1; j < size; j++) index[j] = index[j - 1] + 1;
        }
    }

    internal static long Binomial(int n, int k)
    {
        if (k < 0 || k > n) return 0;
        long result = 1;
        // Exact at every step: the running product of i consecutive integers is divisible by i!.
        for (var i = 1; i <= k; i++) result = result * (n - k + i) / i;
        return result;
    }

    /// <summary>Median of an ascending list; null when it's empty.</summary>
    internal static decimal? Median(IReadOnlyList<decimal> sorted) =>
        sorted.Count == 0 ? null
        : sorted.Count % 2 == 1 ? sorted[sorted.Count / 2]
        : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2;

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
        var stalePatterns = new List<string>();

        // Only validate baked IDs when a stats file is actually loaded; with no stats data every ID
        // would look unknown and nothing would be searched.
        var statsAvailable = await statsService.StatsAvailableAsync().ConfigureAwait(false);

        foreach (var pattern in config.Patterns)
        {
            var id = pattern.StatId;

            if (id is not null && statsAvailable && !await statsService.HasStatAsync(id).ConfigureAwait(false))
            {
                // The baked ID is absent from the current stats file: GGG renumbered or split the stat,
                // or the stats file is stale. Re-resolve by exact text only, since the partial matcher
                // could silently bind to an unrelated stat. A dead ID in a query can sink the whole chunk.
                var reResolved = await statsService.FindStatIdByExactTextAsync(pattern.Text).ConfigureAwait(false);
                if (reResolved is null)
                {
                    stalePatterns.Add($"{pattern.Text}  [{id}]");
                    continue;
                }

                Console.WriteLine($"  [INFO] Stat ID {id} is not in the stats file; re-resolved '{pattern.Text}' to {reResolved}.");
                id = reResolved;
            }

            // Legacy configs without a baked ID resolve from text.
            id ??= await statsService.FindStatIdByTextAsync(pattern.Text).ConfigureAwait(false);
            if (id is null)
            {
                missingPatterns.Add(pattern.Text);
                continue;
            }

            var filter = new StatFilter(id, null, pattern.Min, pattern.Max);
            var key = CandidateKey(filter);

            // Dedup if multiple patterns resolve to the same stat id (and pinned value range).
            if (!seenKeys.Add(key)) continue;

            // Match against the canonical stat text (what the item actually renders), not the
            // possibly-abbreviated config text. Falls back to config text if the stat has none.
            var canonical = await statsService.GetStatTextAsync(id).ConfigureAwait(false);

            candidates.Add(new Candidate(
                Key: key,
                DisplayName: pattern.Text,
                Filter: filter,
                MatchToken: canonical ?? pattern.Text));
        }

        if (stalePatterns.Count > 0)
        {
            Console.WriteLine($"  [WARNING] {stalePatterns.Count}/{config.Patterns.Length} patterns carry stat IDs missing from the current stats file");
            Console.WriteLine("            (stale stats file, or GGG renumbered/split the stat). They were skipped; re-download stats (menu 4) and re-check:");
            foreach (var p in stalePatterns.Take(MaxListedProblems))
            {
                Console.WriteLine($"    - {p}");
            }
            if (stalePatterns.Count > MaxListedProblems)
            {
                Console.WriteLine($"    ... and {stalePatterns.Count - MaxListedProblems} more");
            }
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

    /// <summary>Cap on individually listed problem patterns (Megalomaniac-sized configs have hundreds).</summary>
    private const int MaxListedProblems = 25;

    /// <summary>
    /// Identity of a candidate: the stat ID, plus the pinned value range when there is one, so
    /// "+2" and "+3" of the same stat are distinct candidates with distinct prices.
    /// </summary>
    private static string CandidateKey(StatFilter f) =>
        HasRange(f) ? $"{f.StatId}[{Fmt(f.Min)}..{Fmt(f.Max)}]" : f.StatId;

    private static string Fmt(decimal? v) => v?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static bool HasRange(StatFilter f) => f.Min.HasValue || f.Max.HasValue;

    /// <summary>
    /// Collapse filters sharing a stat ID (and option) into one whose range is the union of theirs.
    /// An OR-group only needs one filter per stat, and this keeps "+2" and "+3" candidates of the
    /// same stat from emitting duplicate IDs in a query.
    /// </summary>
    internal static List<StatFilter> MergeFilters(IEnumerable<StatFilter> filters)
    {
        var merged = new Dictionary<(string StatId, int? OptionId), StatFilter>();
        var order = new List<(string StatId, int? OptionId)>();

        foreach (var f in filters)
        {
            var key = (f.StatId, f.OptionId);
            if (!merged.TryGetValue(key, out var existing))
            {
                merged[key] = f;
                order.Add(key);
                continue;
            }

            // A side that is unbounded on either filter stays unbounded in the union.
            merged[key] = existing with
            {
                Min = existing.Min is { } a && f.Min is { } b ? Math.Min(a, b) : null,
                Max = existing.Max is { } c && f.Max is { } d ? Math.Max(c, d) : null
            };
        }

        return order.Select(k => merged[k]).ToList();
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
    /// Multi-stat matching: prefer the API's own stat IDs (<c>extended.hashes</c>), which are
    /// authoritative and immune to mod-text wording differences. Falls back to canonical-text
    /// matching if a response carried no hash data. A candidate with a pinned value range
    /// additionally needs the rolled number, which only the rendered mod text carries.
    /// Returns every candidate the item has.
    /// </summary>
    private static IReadOnlyList<Candidate> MatchByStat(ResultItem item, IReadOnlyList<Candidate> available)
    {
        var matches = new List<Candidate>();
        List<string>? mods = null;

        var statIds = item.Item.StatIds();
        if (statIds.Count > 0)
        {
            var present = statIds as HashSet<string> ?? new HashSet<string>(statIds, StringComparer.Ordinal);
            foreach (var c in available)
            {
                if (!present.Contains(c.Filter.StatId)) continue;

                if (!HasRange(c.Filter))
                {
                    matches.Add(c);
                    continue;
                }

                mods ??= NormalizedModTexts(item);
                if (mods.Any(m => ValueSatisfies(c, m))) matches.Add(c);
            }
            return matches;
        }

        // Fallback: no hash data on this item, so match by canonical mod text (and value range, if any).
        mods = NormalizedModTexts(item);
        if (mods.Count == 0) return [];

        foreach (var c in available)
        {
            if (mods.Any(m => HasRange(c.Filter) ? ValueSatisfies(c, m) : MatchMod(c.MatchToken, m))) matches.Add(c);
        }
        return matches;
    }

    /// <summary>
    /// True if <paramref name="normalizedMod"/> renders the candidate's stat with a value inside the
    /// candidate's pinned range. A template without a numeric placeholder (literal fallback text)
    /// already spells out the value, so a plain match counts.
    /// </summary>
    private static bool ValueSatisfies(Candidate c, string normalizedMod)
    {
        var (matched, value) = MatchModValue(c.MatchToken, normalizedMod);
        if (!matched) return false;
        if (value is null) return true;
        return (c.Filter.Min is null || value >= c.Filter.Min) && (c.Filter.Max is null || value <= c.Filter.Max);
    }

    /// <summary>
    /// Matches a PoE stat pattern (with #) against a mod string and extracts its first number,
    /// e.g. "+# to Level of all Fireball Skills" vs "+3 to Level of all Fireball Skills" gives 3.
    /// Value is null when the pattern has no numeric placeholder.
    /// </summary>
    internal static (bool Matched, decimal? Value) MatchModValue(string pattern, string normalizedMod)
    {
        var m = GetOrCreateRegex(pattern).Match(normalizedMod);
        if (!m.Success) return (false, null);

        for (var g = 1; g < m.Groups.Count; g++)
        {
            if (decimal.TryParse(m.Groups[g].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var v))
            {
                return (true, v);
            }
        }
        return (true, null);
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
    /// Normalized rendered mod texts of an item's explicit, implicit and enchant mods;
    /// empty when the response carried none.
    /// </summary>
    private static List<string> NormalizedModTexts(ResultItem item) =>
        item.Item.AllModTexts().Select(Normalize).ToList();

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

    private static readonly Regex MarkupPair = new(@"\[([^\]|]*)\|([^\]]*)\]", RegexOptions.Compiled);
    private static readonly Regex MarkupSingle = new(@"\[([^\]]*)\]", RegexOptions.Compiled);

    /// <summary>
    /// PoE2 mod text carries inline markup around keywords ("[Jewel]", "[ItemRarity|Magic]");
    /// the stats file text does not. Keep only the display text so patterns and values still match.
    /// </summary>
    private static string StripMarkup(string s) =>
        s.Contains('[') ? MarkupSingle.Replace(MarkupPair.Replace(s, "$2"), "$1") : s;

    /// <summary>
    /// Normalizes a mod or pattern string: strips PoE2 inline markup and collapses newlines, tabs
    /// and runs of spaces to single spaces.
    /// </summary>
    private static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        return string.Join(" ", StripMarkup(input).Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Build a trade query from a constraint set and a list of stat filters.
    /// </summary>
    private string BuildQuery(ItemConstraints? constraints, IEnumerable<StatFilter> filters)
    {
        var builder = TradeQueryBuilder.FromConstraints(constraints)
            .WithStatFilters(MergeFilters(filters))
            .WithVersion(api.CurrentVersion);

        return TradeQuerySerializer.ToJson(builder.Build());
    }
}

/// <summary>The cheapest live trade listing found for a query, priced in divine.</summary>
/// <param name="DivinePrice">Cheapest convertible listing price, in divine.</param>
/// <param name="ListingCount">Number of matching listings the search returned (approximate; API-capped).</param>
/// <param name="SearchUrl">Clickable pathofexile.com trade URL for the search.</param>
public sealed record VerifiedListing(decimal DivinePrice, int ListingCount, string SearchUrl);

/// <summary>Live trade prices of one mod combination, from <see cref="SearchService.PriceCombinationsAsync"/>.</summary>
/// <param name="Mods">The combination's mod labels, in config order.</param>
/// <param name="Cheapest">Cheapest priced listing, in divine; null when nothing priced is listed.</param>
/// <param name="Median">Median of the priced listings among the 10 cheapest, in divine. One bait listing doesn't move it.</param>
/// <param name="Listings">Matching listings. The trade API returns at most 100 IDs, so 100 means "100 or more".</param>
/// <param name="SearchUrl">Trade URL for this combination's search.</param>
/// <param name="Failed">The search or fetch failed, so the price is unknown (as opposed to nothing listed).</param>
public sealed record CombinationPrice(
    IReadOnlyList<string> Mods,
    decimal? Cheapest,
    decimal? Median,
    int Listings,
    string SearchUrl,
    bool Failed = false);
