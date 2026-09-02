using System.Text.Json;
using ItemPrices.Core;
using ItemPrices.Items;

namespace ItemPrices.Services;

/// <summary>
/// Service for loading stat data from stats-poe1.json and stats-poe2.json.
/// Uses dictionary-indexed caches for O(1) lookups, with separate caches per game version.
/// </summary>
public sealed class TradeStatsService : IDisposable
{
    private readonly Dictionary<GameVersion, StatsCache> _caches = [];
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private GameVersion _currentVersion = GameVersion.Poe1;
    private bool _disposed;

    /// <summary>
    /// Set the current game version for stat lookups.
    /// </summary>
    public void SetGameVersion(GameVersion version) => _currentVersion = version;

    /// <summary>
    /// Find a stat ID by matching its text pattern.
    /// </summary>
    public async Task<string?> FindStatIdByTextAsync(string textPattern)
    {
        var cache = await GetCacheAsync(_currentVersion);

        var normalizedInput = Normalize(textPattern);

        // Direct lookup for exact matches
        if (cache.PatternToId.TryGetValue(normalizedInput, out var id))
        {
            return id;
        }

        // Deterministic fallback for partial matches: of all stats whose canonical text contains
        // the input, prefer the shortest (most specific), tie-broken by ordinal text. FirstOrDefault
        // over a Dictionary has implementation-defined order and could bind to the wrong stat run-to-run.
        var matches = cache.PatternToId
            .Where(kv => kv.Key.Contains(normalizedInput, StringComparison.OrdinalIgnoreCase))
            .OrderBy(kv => kv.Key.Length)
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .ToList();

        if (matches.Count == 0) return null;

        if (matches.Count > 1)
        {
            Console.WriteLine($"  [WARN] Ambiguous stat resolution for '{textPattern}': {matches.Count} candidates, using '{matches[0].Key}'.");
        }

        return matches[0].Value;
    }

    /// <summary>
    /// Find multiple stat IDs by matching text patterns.
    /// </summary>
    public async Task<List<string>> FindStatIdsByTextAsync(string[] textPatterns)
    {
        var results = new List<string>();

        foreach (var pattern in textPatterns)
        {
            var statId = await FindStatIdByTextAsync(pattern);
            if (statId is not null)
            {
                results.Add(statId);
            }
        }

        return results;
    }

    /// <summary>
    /// Get the canonical (normalized) mod text for a stat ID, e.g. "You are Unaffected by Ignite ...".
    /// This is what items actually render, so it's the reliable thing to match against — config
    /// pattern text may be abbreviated and only good enough to resolve the ID.
    /// </summary>
    public async Task<string?> GetStatTextAsync(string statId)
    {
        var cache = await GetCacheAsync(_currentVersion);
        return cache.IdToText.TryGetValue(statId, out var text) ? text : null;
    }

    /// <summary>
    /// Load options for a specific stat ID.
    /// </summary>
    public async Task<IReadOnlyDictionary<int, string>> LoadStatOptionsAsync(string statId)
    {
        var cache = await GetCacheAsync(_currentVersion);
        return cache.IdToOptions.TryGetValue(statId, out var options)
            ? options
            : new Dictionary<int, string>();
    }

    /// <summary>
    /// Load options for a stat found by text pattern.
    /// </summary>
    public async Task<(string? StatId, IReadOnlyDictionary<int, string> Options)> LoadStatOptionsByTextAsync(string textPattern)
    {
        var statId = await FindStatIdByTextAsync(textPattern);
        if (statId is null) return (null, new Dictionary<int, string>());

        var options = await LoadStatOptionsAsync(statId);
        return (statId, options);
    }

    /// <summary>
    /// Ensure the current game version's stats are loaded.
    /// </summary>
    public async Task EnsureInitializedAsync()
    {
        await GetCacheAsync(_currentVersion);
    }

    /// <summary>
    /// Ensure both game versions' stats are loaded.
    /// </summary>
    public async Task EnsureAllInitializedAsync()
    {
        await GetCacheAsync(GameVersion.Poe1);
        await GetCacheAsync(GameVersion.Poe2);
    }

    private async Task<StatsCache> GetCacheAsync(GameVersion version)
    {
        if (_caches.TryGetValue(version, out var existing))
        {
            return existing;
        }

        await _initLock.WaitAsync();
        try
        {
            // Double-check after acquiring lock
            if (_caches.TryGetValue(version, out existing))
            {
                return existing;
            }

            var cache = await LoadCacheAsync(version);
            _caches[version] = cache;
            return cache;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static async Task<StatsCache> LoadCacheAsync(GameVersion version)
    {
        var fileName = version switch
        {
            GameVersion.Poe1 => "stats-poe1.json",
            GameVersion.Poe2 => "stats-poe2.json",
            _ => throw new ArgumentOutOfRangeException(nameof(version))
        };

        var path = AppPaths.FindExisting(fileName);
        if (path is null)
        {
            Console.WriteLine($"[WARNING] {fileName} not found.");
            return EmptyCache();
        }

        try
        {
            await using var stream = File.OpenRead(path);
            var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
            var data = await JsonSerializer.DeserializeAsync<TradeStatsResponse>(stream, options);

            if (data?.Result is null)
            {
                return EmptyCache();
            }

            var patternMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var optionMap = new Dictionary<string, IReadOnlyDictionary<int, string>>();
            var idToText = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var group in data.Result)
            {
                foreach (var entry in group.Entries)
                {
                    if (!string.IsNullOrEmpty(entry.Text))
                    {
                        var normalized = Normalize(entry.Text);
                        patternMap.TryAdd(normalized, entry.Id);
                        idToText.TryAdd(entry.Id, normalized);
                    }

                    if (entry.Option?.Options?.Count > 0)
                    {
                        optionMap[entry.Id] = entry.Option.Options
                            .ToDictionary(o => o.Id, o => Normalize(o.Text));
                    }
                }
            }

            Console.WriteLine($"[INFO] Loaded {patternMap.Count} stats from {fileName}");
            return new StatsCache(patternMap, optionMap, idToText);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] Failed to load {fileName}: {ex.Message}");
            return EmptyCache();
        }
    }

    private static string Normalize(string input)
    {
        if (string.IsNullOrWhiteSpace(input)) return string.Empty;
        return string.Join(" ", input.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// Immutable cache of stats for a single game version.
    /// </summary>
    private sealed record StatsCache(
        IReadOnlyDictionary<string, string> PatternToId,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> IdToOptions,
        IReadOnlyDictionary<string, string> IdToText
    );

    private static StatsCache EmptyCache() => new(
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, IReadOnlyDictionary<int, string>>(),
        new Dictionary<string, string>(StringComparer.Ordinal)
    );

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _initLock.Dispose();
    }
}
