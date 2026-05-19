using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;

namespace ItemPrices.Services;

/// <summary>
/// Handles searching for expensive item variations and building combined queries.
/// </summary>
public sealed class SearchService(IPoEApiClient api, TradeStatsService statsService)
{
    /// <summary>
    /// Collect expensive variations for a config above the threshold.
    /// </summary>
    public async Task<List<SearchFilter>> CollectExpensiveVariationsAsync(
        ItemSearchConfig config,
        CurrencyRates rates,
        decimal threshold,
        CancellationToken cancellationToken = default)
    {
        // Check if any pattern needs option enumeration
        var hasEnumerateOptions = config.Patterns.Any(p => p.EnumerateOptions);

        if (hasEnumerateOptions)
        {
            return await CollectStatOptionVariationsAsync(config, rates, threshold, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            return await CollectMultiStatVariationsAsync(config, rates, threshold, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Create combined search(es) from filters and return search URLs.
    /// Uses provided constraints for the final combined query.
    /// </summary>
    public async Task<List<string>> CreateCombinedSearchesAsync(
        IReadOnlyList<SearchFilter> filters,
        ItemConstraints? constraints = null,
        int maxFiltersPerSearch = 150,
        CancellationToken cancellationToken = default)
    {
        var urls = new List<string>();

        foreach (var chunk in filters.Chunk(maxFiltersPerSearch))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var query = BuildCombinedQuery(chunk, constraints);
            var (searchId, _) = await api.SearchAsync(query, cancellationToken).ConfigureAwait(false);

            if (searchId is not null)
            {
                urls.Add(api.GetSearchUrl(searchId));
            }
        }

        return urls;
    }

    private async Task<List<SearchFilter>> CollectStatOptionVariationsAsync(
        ItemSearchConfig config,
        CurrencyRates rates,
        decimal threshold,
        CancellationToken cancellationToken)
    {
        // Get the pattern that needs option enumeration
        var pattern = config.Patterns.First(p => p.EnumerateOptions);
        var (statId, allOptions) = await statsService.LoadStatOptionsByTextAsync(pattern.Text).ConfigureAwait(false);

        if (statId is null)
        {
            Console.WriteLine($"  Could not find stat for pattern: {pattern.Text}");
            return [];
        }

        Console.WriteLine($"  Resolved to: {statId}");

        if (allOptions.Count == 0) return [];

        // Pre-normalize options for faster matching
        var normalizedOptions = allOptions.ToDictionary(
            kv => kv.Key,
            kv => new { Original = kv.Value, Normalized = Normalize(kv.Value) });

        var results = new Dictionary<int, (string Name, decimal Price)>();
        var attemptedInIteration = new HashSet<int>();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunk = allOptions.Keys
                .Where(k => !results.ContainsKey(k) && !attemptedInIteration.Contains(k))
                .Take(150)
                .ToList();

            if (chunk.Count == 0) break;

            var query = BuildStatOptionQuery(statId, chunk, config.Constraints);
            var (searchId, itemIds) = await api.SearchAsync(query, cancellationToken).ConfigureAwait(false);

            if (searchId is null)
            {
                // API error - mark as attempted to avoid infinite loop
                foreach (var id in chunk) attemptedInIteration.Add(id);
                continue;
            }

            if (itemIds.Count == 0)
            {
                // Search worked, but genuinely found nothing
                foreach (var id in chunk) attemptedInIteration.Add(id);
                continue;
            }

            var seenInBatch = new HashSet<int>();
            var hadFetchErrors = false;
            var itemsProcessed = 0;

            foreach (var batchIds in itemIds.Chunk(10))
            {
                // Stop after 40 items - if it's not in the top 40, it's either not there 
                // or we should search for it in a more specific query later
                if (itemsProcessed >= 40) break;

                var batch = await api.FetchItemsAsync(batchIds, searchId, cancellationToken).ConfigureAwait(false);
                if (batch?.Result is null)
                {
                    hadFetchErrors = true;
                    break; // Stop fetching this search if we hit an error
                }

                foreach (var item in batch.Result)
                {
                    var mods = item.Item.ExplicitMods?.Select(Normalize).ToList() ?? [];

                    // Match against chunk options
                    foreach (var optionId in chunk)
                    {
                        if (seenInBatch.Contains(optionId)) continue;

                        var opt = normalizedOptions[optionId];
                        if (mods.Any(m => m.Contains(opt.Normalized, StringComparison.OrdinalIgnoreCase)))
                        {
                            seenInBatch.Add(optionId);

                            if (item.Listing?.Price is null) break;

                            var amount = item.Listing.Price.Amount;
                            var currency = item.Listing.Price.Currency;
                            var priceInDiv = rates.ConvertToDivine(amount, currency);

                            if (priceInDiv is null)
                            {
                                Console.WriteLine($"  [SKIP] Unknown currency '{currency}' for {opt.Original}");
                                break;
                            }

                            // Only add if not already present or cheaper (though it should be cheapest due to sorting)
                            if (!results.TryGetValue(optionId, out var existing) || priceInDiv.Value < existing.Price)
                            {
                                results[optionId] = (opt.Original, priceInDiv.Value);
                                Console.WriteLine($"  [FOUND]  {priceInDiv:F2} div | {opt.Original} ({amount} {currency})");
                            }
                            break;
                        }
                    }
                }

                itemsProcessed += batchIds.Length;
                if (seenInBatch.Count >= chunk.Count) break; // All options in chunk found
            }

            // Mark what we SAW as attempted
            foreach (var id in seenInBatch)
            {
                attemptedInIteration.Add(id);
            }

            // Only mark whole chunk if no results and no errors (or we hit the fetch limit)
            if (seenInBatch.Count == 0 && !hadFetchErrors)
            {
                foreach (var id in chunk) attemptedInIteration.Add(id);
            }
            else
            {
                // If we didn't see some, they'll be picked up in the next iteration (new search)
                // because they are NOT in results and NOT in attemptedInIteration.
            }
        }

        var missing = allOptions.Where(opt => !results.ContainsKey(opt.Key)).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine($"  [INFO] No price info found for {missing.Count} variations:");
            foreach (var m in missing)
            {
                Console.WriteLine($"    - {m.Value}");
            }
        }

        return results
            .Where(kv => kv.Value.Price >= threshold)
            .Select(kv => new SearchFilter(statId, kv.Key, kv.Value.Name))
            .ToList();
    }

    private async Task<List<SearchFilter>> CollectMultiStatVariationsAsync(
        ItemSearchConfig config,
        CurrencyRates rates,
        decimal threshold,
        CancellationToken cancellationToken)
    {
        // 1. Resolve patterns to IDs, keeping the mapping
        var patternToId = new Dictionary<string, string>();
        var missingPatterns = new List<string>();

        foreach (var pattern in config.Patterns)
        {
            var id = await statsService.FindStatIdByTextAsync(pattern.Text).ConfigureAwait(false);
            if (id != null)
            {
                patternToId[pattern.Text] = id;
            }
            else
            {
                missingPatterns.Add(pattern.Text);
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

        if (patternToId.Count == 0) return [];

        var results = new Dictionary<string, (string Name, decimal Price)>();
        var attemptedInIteration = new HashSet<string>();

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var chunkPatterns = patternToId.Keys
                .Where(p => !results.ContainsKey(patternToId[p]) && !attemptedInIteration.Contains(patternToId[p]))
                .Take(150)
                .ToList();

            if (chunkPatterns.Count == 0) break;

            var chunkIds = chunkPatterns.Select(p => patternToId[p]).ToArray();
            var query = BuildMultiStatQuery(chunkIds, config.Constraints);
            var (searchId, itemIds) = await api.SearchAsync(query, cancellationToken).ConfigureAwait(false);

            if (searchId is null)
            {
                foreach (var p in chunkPatterns) attemptedInIteration.Add(patternToId[p]);
                continue;
            }

            if (itemIds.Count == 0)
            {
                foreach (var p in chunkPatterns) attemptedInIteration.Add(patternToId[p]);
                continue;
            }

            var seenInBatch = new HashSet<string>();
            var hadFetchErrors = false;
            var itemsProcessed = 0;

            foreach (var batchIds in itemIds.Chunk(10))
            {
                if (itemsProcessed >= 40) break;

                var batch = await api.FetchItemsAsync(batchIds, searchId, cancellationToken).ConfigureAwait(false);
                if (batch?.Result is null)
                {
                    hadFetchErrors = true;
                    break;
                }

                foreach (var item in batch.Result)
                {
                    if (item.Listing?.Price is null) continue;

                    var amount = item.Listing.Price.Amount;
                    var currency = item.Listing.Price.Currency;
                    var priceInDiv = rates.ConvertToDivine(amount, currency);
                    if (priceInDiv is null) continue;

                    var mods = item.Item.ExplicitMods?.Select(Normalize).ToList() ?? [];

                    // Identify which pattern this item actually has
                    foreach (var pattern in chunkPatterns)
                    {
                        var statId = patternToId[pattern];
                        if (seenInBatch.Contains(statId)) continue;

                        if (mods.Any(m => MatchMod(pattern, m))) // Pattern is sanitized inside MatchMod
                        {
                            seenInBatch.Add(statId);

                            if (!results.TryGetValue(statId, out var existing) || priceInDiv.Value < existing.Price)
                            {
                                results[statId] = (pattern, priceInDiv.Value);
                                Console.WriteLine($"  [FOUND]  {priceInDiv:F2} div | {pattern} ({amount} {currency})");
                            }
                            break;
                        }
                    }
                }

                itemsProcessed += batchIds.Length;
                if (seenInBatch.Count >= chunkPatterns.Count) break;
            }

            foreach (var id in seenInBatch)
            {
                attemptedInIteration.Add(id);
            }

            if (seenInBatch.Count == 0 && !hadFetchErrors)
            {
                foreach (var p in chunkPatterns) attemptedInIteration.Add(patternToId[p]);
            }
        }

        var missing = patternToId.Where(kv => !results.ContainsKey(kv.Value)).ToList();
        if (missing.Count > 0)
        {
            Console.WriteLine($"  [INFO] No price info found for {missing.Count} variations:");
            foreach (var m in missing)
            {
                Console.WriteLine($"    - {m.Key}");
            }
        }

        return results
            .Where(kv => kv.Value.Price >= threshold)
            .Select(kv => new SearchFilter(kv.Key, null, kv.Value.Name))
            .ToList();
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
    /// Build query for stat option search using the new query builder.
    /// </summary>
    private string BuildStatOptionQuery(string statId, IReadOnlyList<int> optionIds, ItemConstraints? constraints)
    {
        var filters = optionIds.Select(id => StatFilter.WithOption(statId, id));

        var builder = TradeQueryBuilder.FromConstraints(constraints)
            .WithStatFilters(filters)
            .WithVersion(api.CurrentVersion);

        return TradeQuerySerializer.ToJson(builder.Build());
    }

    /// <summary>
    /// Build query for multi-stat search using the new query builder.
    /// </summary>
    private string BuildMultiStatQuery(string[] statIds, ItemConstraints? constraints)
    {
        var filters = statIds.Select(StatFilter.Simple);

        var builder = TradeQueryBuilder.FromConstraints(constraints)
            .WithStatFilters(filters)
            .WithVersion(api.CurrentVersion);

        return TradeQuerySerializer.ToJson(builder.Build());
    }

    /// <summary>
    /// Build combined query from search filters.
    /// </summary>
    private string BuildCombinedQuery(IEnumerable<SearchFilter> filters, ItemConstraints? constraints)
    {
        var statFilters = filters.Select(f =>
            f.OptionId.HasValue
                ? StatFilter.WithOption(f.StatId, f.OptionId.Value)
                : StatFilter.Simple(f.StatId));

        var builder = TradeQueryBuilder.FromConstraints(constraints ?? ItemConstraints.UniqueUncorrupted)
            .WithStatFilters(statFilters)
            .WithVersion(api.CurrentVersion);

        return TradeQuerySerializer.ToJson(builder.Build());
    }
}
