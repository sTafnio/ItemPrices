using System.Text.Json;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// The combination price check: items like Split Personality roll N of a fixed mod pool, and the
/// price lives in the combination, so every combination gets its own "and" search.
/// </summary>
public class CombinationPriceTests
{
    // chaos = 1, divine = 100 chaos: a 250-chaos listing is 2.5 div.
    private static CurrencyRates Rates() =>
        new(new Dictionary<string, decimal> { ["chaos"] = 1m, ["divine"] = 100m });

    private static ItemSearchConfig Config(int modsPerItem, params string[] statIds) => new()
    {
        Name = "Split Personality",
        ModsPerItem = modsPerItem,
        Constraints = new ItemConstraints { Rarity = Rarity.Unique, Name = "Split Personality", Type = "Crimson Jewel" },
        Patterns = statIds.Select(id => new StatPattern { StatId = id, Text = id }).ToArray()
    };

    [Fact]
    public void Two_of_nine_mods_gives_36_distinct_pairs()
    {
        var mods = Enumerable.Range(0, 9).ToList();

        var pairs = SearchService.Combinations(mods, 2).ToList();

        Assert.Equal(36, pairs.Count);
        Assert.Equal(36, SearchService.Binomial(9, 2));
        Assert.All(pairs, p => Assert.True(p[0] < p[1], "each pair once, never a mod with itself"));
        Assert.Equal(36, pairs.Select(p => (p[0], p[1])).Distinct().Count());
    }

    [Fact]
    public void Combinations_of_one_are_the_items_and_oversized_ones_are_empty()
    {
        string[] starts = ["Mercenary", "Ranger", "Shadow", "Sorceress", "Templar", "Warrior"];

        Assert.Equal(starts, SearchService.Combinations(starts, 1).Select(c => Assert.Single(c)));
        Assert.Empty(SearchService.Combinations(starts, 7));
        Assert.Empty(SearchService.Combinations(starts, 0));
        Assert.Equal(20, SearchService.Combinations(starts, 3).Count());
        Assert.Equal(20, SearchService.Binomial(6, 3));
    }

    [Fact]
    public void Median_of_odd_even_and_empty_lists()
    {
        Assert.Equal(2m, SearchService.Median([1m, 2m, 9m]));
        Assert.Equal(2.5m, SearchService.Median([1m, 2m, 3m, 100m]));
        Assert.Null(SearchService.Median([]));
    }

    [Fact]
    public void Combination_query_requires_every_mod_on_the_named_unique()
    {
        var config = Config(2, "explicit.stat_328541901", "explicit.stat_3299347043");

        var json = SearchService.BuildCombinationQuery(config.Constraints, config.Patterns, GameVersion.Poe1);
        using var doc = JsonDocument.Parse(json);
        var query = doc.RootElement.GetProperty("query");

        // The mods are generic stats ("+5 to maximum Life"), so only the name pins the item down.
        Assert.Equal("Split Personality", query.GetProperty("name").GetString());
        Assert.Equal("Crimson Jewel", query.GetProperty("type").GetString());
        Assert.Equal("unique", query.GetProperty("filters").GetProperty("type_filters")
            .GetProperty("filters").GetProperty("rarity").GetProperty("option").GetString());

        var group = Assert.Single(query.GetProperty("stats").EnumerateArray());
        Assert.Equal("and", group.GetProperty("type").GetString());
        Assert.False(group.TryGetProperty("value", out _), "an and-group carries no count threshold");
        Assert.Equal(
            ["explicit.stat_328541901", "explicit.stat_3299347043"],
            group.GetProperty("filters").EnumerateArray().Select(f => f.GetProperty("id").GetString()));
    }

    [Fact]
    public async Task Prices_each_combination_and_tells_none_listed_from_failed()
    {
        var api = new ScriptedApi
        {
            // A+B: three listings; the offer-only one has no price and doesn't count.
            ["A+B"] = (["1", "2", "3"], [Listing(10m), Listing(null), Listing(30m)]),
            // A+C: the search works but nothing is listed.
            ["A+C"] = ([], []),
            // B+C: the search itself fails (null ID), e.g. a 429.
        };

        var results = await Collect(new SearchService(api, new TradeStatsService()), Config(2, "A", "B", "C"));

        Assert.Equal(3, results.Count);

        var ab = results[0];
        Assert.Equal(["A", "B"], ab.Mods);
        Assert.Equal(0.1m, ab.Cheapest);
        Assert.Equal(0.2m, ab.Median);
        Assert.Equal(3, ab.Listings);
        Assert.False(ab.Failed);

        var ac = results[1];
        Assert.Null(ac.Cheapest);
        Assert.Equal(0, ac.Listings);
        Assert.False(ac.Failed);

        var bc = results[2];
        Assert.True(bc.Failed);
        Assert.Null(bc.Cheapest);
        // The search ID is the encoded query, so even a failed search links to the right search.
        Assert.Equal(["B", "C"], StatIds(TradeSearchId.Decode(bc.SearchUrl["https://trade/".Length..])));

        Assert.Equal(["A+B", "A+C", "B+C"], api.Searched);
    }

    [Fact]
    public async Task Stops_after_five_failed_combinations_in_a_row()
    {
        // Nothing scripted: every search fails, as with a dead league or expired session.
        var api = new ScriptedApi();

        var results = await Collect(new SearchService(api, new TradeStatsService()), Config(1, "A", "B", "C", "D", "E", "F", "G"));

        Assert.Equal(5, results.Count);
        Assert.All(results, r => Assert.True(r.Failed));
    }

    [Fact]
    public void From_divine_inverts_convert_to_divine()
    {
        var rates = Rates();

        Assert.Equal(250m, rates.FromDivine(2.5m, "chaos"));
        Assert.Equal(2.5m, rates.ConvertToDivine(250m, "chaos"));
        Assert.Null(rates.FromDivine(1m, "mirror"));
    }

    private static async Task<List<CombinationPrice>> Collect(SearchService service, ItemSearchConfig config)
    {
        var results = new List<CombinationPrice>();
        await foreach (var r in service.PriceCombinationsAsync(config, Rates())) results.Add(r);
        return results;
    }

    private static ResultItem Listing(decimal? chaos) =>
        new(
            Id: Guid.NewGuid().ToString(),
            Item: new ItemData(Name: "Split Personality", TypeLine: "Crimson Jewel", ExplicitMods: null, Verified: true),
            Listing: new ListingData(Price: chaos is { } c ? new PriceData("chaos", c) : null, Whisper: null));

    /// <summary>Stat IDs in a request body's or bare query's first stat group.</summary>
    private static List<string> StatIds(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var query = doc.RootElement.TryGetProperty("query", out var q) ? q : doc.RootElement;
        return query.GetProperty("stats")[0].GetProperty("filters").EnumerateArray()
            .Select(f => f.GetProperty("id").GetString()!)
            .ToList();
    }

    /// <summary>
    /// Answers each search by its stat IDs joined with "+". An unscripted combination fails like a
    /// rejected search (null ID). The search ID is the combination key, so fetch knows what to return.
    /// </summary>
    private sealed class ScriptedApi : IPoEApiClient
    {
        private readonly Dictionary<string, (List<string> Ids, ResultItem[] Items)> _script = new();

        public (List<string> Ids, ResultItem[] Items) this[string key]
        {
            set => _script[key] = value;
        }

        public List<string> Searched { get; } = [];

        public GameVersion CurrentVersion => GameVersion.Poe1;
        public void SetGameVersion(GameVersion version) { }

        public Task<(string? SearchId, List<string> ItemIds)> SearchAsync(string queryJson, CancellationToken ct = default)
        {
            var key = string.Join("+", StatIds(queryJson));
            Searched.Add(key);
            return Task.FromResult(_script.TryGetValue(key, out var hit) ? (key, hit.Ids) : ((string?)null, new List<string>()));
        }

        public Task<FetchResult> FetchItemsAsync(IEnumerable<string> ids, string searchId, CancellationToken ct = default) =>
            Task.FromResult(FetchResult.FromItems(_script[searchId].Items));

        public string GetSearchUrl(string id) => $"https://trade/{id}";

        public Task<bool> DownloadStatsFileAsync(GameVersion version, string outputPath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }
}
