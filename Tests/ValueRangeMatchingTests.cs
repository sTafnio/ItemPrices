using System.Text.Json;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Value-pinned candidates: one stat priced separately per rolled number (Prism of Belief's
/// "+2" vs "+3 to Level of all X Skills"), plus the stale-stat-ID re-resolution that guards
/// baked IDs against a renumbered stats file.
/// </summary>
public class ValueRangeMatchingTests
{
    [Theory]
    [InlineData("+# to Level of all Fireball Skills", "+3 to Level of all Fireball Skills", true, 3)]
    [InlineData("+# to Level of all Fireball Skills", "+2 to Level of all Fireball Skills", true, 2)]
    [InlineData("+# to Level of all Fireball Skills", "+3 to Level of all Arc Skills", false, null)]
    [InlineData("Adds # to # Fire Damage", "Adds 10 to 20 Fire Damage", true, 10)]
    [InlineData("#% increased Effect", "-15% increased Effect", true, -15)]
    public void MatchModValue_extracts_the_first_number(string pattern, string mod, bool matched, int? value)
    {
        var (m, v) = SearchService.MatchModValue(pattern, mod);

        Assert.Equal(matched, m);
        Assert.Equal(value, v is null ? null : (int?)v);
    }

    [Fact]
    public void MatchModValue_without_placeholder_matches_literally_with_no_value()
    {
        var (m, v) = SearchService.MatchModValue("+3 to Level of all Fireball Skills", "+3 to Level of all Fireball Skills");

        Assert.True(m);
        Assert.Null(v);
    }

    [Fact]
    public void MergeFilters_unions_ranges_of_the_same_stat_and_keeps_first_seen_order()
    {
        var merged = SearchService.MergeFilters(
        [
            new StatFilter("explicit.stat_a", null, 3, 3),
            StatFilter.Simple("explicit.stat_b"),
            new StatFilter("explicit.stat_a", null, 2, 2),
            new StatFilter("explicit.stat_c", null, 5, null),
            new StatFilter("explicit.stat_c", null, null, 9),
        ]);

        Assert.Equal(3, merged.Count);
        Assert.Equal(new StatFilter("explicit.stat_a", null, 2, 3), merged[0]);
        Assert.Equal(StatFilter.Simple("explicit.stat_b"), merged[1]);
        // A side unbounded on either filter stays unbounded in the union.
        Assert.Equal(new StatFilter("explicit.stat_c", null, null, null), merged[2]);
    }

    [Fact]
    public void Stat_filter_with_range_serializes_min_and_max()
    {
        var query = new TradeQueryBuilder()
            .WithStatFilter(new StatFilter("explicit.stat_x", null, 3, 3))
            .Build();

        var json = TradeQuerySerializer.ToJson(query);

        Assert.Contains("\"value\":{\"min\":3,\"max\":3}", json);
    }

    // --- End-to-end: Prism of Belief style config against a fake trade client ---------------

    private const string StatsJson = """
    {
      "result": [
        {
          "id": "explicit",
          "label": "Explicit",
          "entries": [
            { "id": "explicit.stat_448592698|1", "text": "+# to Level of all Fireball Skills", "type": "explicit" },
            { "id": "explicit.stat_448592698|2", "text": "+# to Level of all Arc Skills", "type": "explicit" }
          ]
        }
      ]
    }
    """;

    // Cheapest-first, as the trade API sorts: a +2 Fireball (0.5 div), a +3 Arc (2 div), a +3 Fireball (5 div).
    private const string FetchJson = """
    {
      "result": [
        {
          "id": "a",
          "listing": { "price": { "currency": "chaos", "amount": 50 } },
          "item": {
            "verified": true, "name": "Prism of Belief",
            "explicitMods": ["+2 to Level of all Fireball Skills"],
            "extended": { "hashes": { "explicit": [["explicit.stat_448592698|1", [0]]] } }
          }
        },
        {
          "id": "b",
          "listing": { "price": { "currency": "chaos", "amount": 200 } },
          "item": {
            "verified": true, "name": "Prism of Belief",
            "explicitMods": ["+3 to Level of all Arc Skills"],
            "extended": { "hashes": { "explicit": [["explicit.stat_448592698|2", [0]]] } }
          }
        },
        {
          "id": "c",
          "listing": { "price": { "currency": "chaos", "amount": 500 } },
          "item": {
            "verified": true, "name": "Prism of Belief",
            "explicitMods": ["+3 to Level of all Fireball Skills"],
            "extended": { "hashes": { "explicit": [["explicit.stat_448592698|1", [0]]] } }
          }
        }
      ]
    }
    """;

    private static CurrencyRates Rates() =>
        new(new Dictionary<string, decimal> { ["chaos"] = 1m, ["divine"] = 100m });

    private static TradeStatsService SeededStats()
    {
        var stats = new TradeStatsService();
        stats.SetGameVersion(GameVersion.Poe2);
        stats.LoadFromJson(GameVersion.Poe2, StatsJson);
        return stats;
    }

    private static StatPattern Pinned(string statId, string text, int level) =>
        new() { StatId = statId, Text = text, Min = level, Max = level };

    [Fact]
    public async Task Same_stat_is_priced_per_pinned_level_and_only_qualifying_levels_become_filters()
    {
        var fetch = JsonSerializer.Deserialize<FetchResponse>(FetchJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var api = new FakeApi("s1", ["a", "b", "c"], FetchResult.FromItems(fetch.Result!));
        var service = new SearchService(api, SeededStats());

        var config = new ItemSearchConfig
        {
            Name = "Prism of Belief",
            Version = GameVersion.Poe2,
            Constraints = ItemConstraints.UniqueAny,
            Patterns =
            [
                Pinned("explicit.stat_448592698|1", "+2 to Level of all Fireball Skills", 2),
                Pinned("explicit.stat_448592698|1", "+3 to Level of all Fireball Skills", 3),
                Pinned("explicit.stat_448592698|2", "+2 to Level of all Arc Skills", 2),
                Pinned("explicit.stat_448592698|2", "+3 to Level of all Arc Skills", 3),
            ]
        };

        var filters = await service.CollectExpensiveVariationsAsync(config, Rates(), threshold: 1m);

        // +3 Fireball (5 div) and +3 Arc (2 div) qualify; +2 Fireball (0.5 div) does not; +2 Arc was never listed.
        Assert.Equal(2, filters.Count);
        var fireball3 = Assert.Single(filters, f => f.OptionName == "+3 to Level of all Fireball Skills");
        Assert.Equal((decimal?)3m, fireball3.Min);
        Assert.Equal((decimal?)3m, fireball3.Max);
        Assert.Contains(filters, f => f.OptionName == "+3 to Level of all Arc Skills");
        Assert.DoesNotContain(filters, f => f.OptionName.StartsWith("+2"));

        // Discovery query 1 merged both Fireball levels into one filter spanning 2..3; the follow-up
        // query for the still-unpriced "+2 Arc" pins exactly that level.
        Assert.Equal(2, api.Queries.Count);
        Assert.Equal(1, CountOf(api.Queries[0], "\"id\":\"explicit.stat_448592698|1\""));
        Assert.Contains("\"value\":{\"min\":2,\"max\":3}", api.Queries[0]);
        Assert.DoesNotContain("explicit.stat_448592698|1", api.Queries[1]);
        Assert.Contains("\"id\":\"explicit.stat_448592698|2\",\"disabled\":false,\"value\":{\"min\":2,\"max\":2}", api.Queries[1]);
    }

    [Fact]
    public async Task Baked_id_missing_from_stats_is_re_resolved_by_exact_text_or_skipped()
    {
        var api = new FakeApi("s1", [], FetchResult.Empty);
        var service = new SearchService(api, SeededStats());

        var config = new ItemSearchConfig
        {
            Name = "Renumbered",
            Version = GameVersion.Poe2,
            Patterns =
            [
                // Dead ID, but the text still exists verbatim in the stats file: re-resolved to |2.
                new StatPattern { StatId = "explicit.stat_dead|9", Text = "+# to Level of all Arc Skills" },
                // Dead ID and unknown text: skipped, never sent to the API.
                new StatPattern { StatId = "explicit.stat_dead|8", Text = "Something GGG removed" },
                // Healthy baked ID: used as-is.
                new StatPattern { StatId = "explicit.stat_448592698|1", Text = "+# to Level of all Fireball Skills" },
            ]
        };

        await service.CollectExpensiveVariationsAsync(config, Rates(), threshold: 1m);

        var query = Assert.Single(api.Queries);
        Assert.Contains("explicit.stat_448592698|2", query);
        Assert.Contains("explicit.stat_448592698|1", query);
        Assert.DoesNotContain("stat_dead", query);
    }

    [Fact]
    public async Task UnknownStatIds_reports_only_ids_absent_from_that_versions_stats()
    {
        var stats = SeededStats();

        var unknown = await stats.UnknownStatIdsAsync(GameVersion.Poe2,
            ["explicit.stat_448592698|1", "explicit.stat_nope", "explicit.stat_448592698|2"]);

        Assert.Equal(["explicit.stat_nope"], unknown);
    }

    private static int CountOf(string haystack, string needle)
    {
        var count = 0;
        for (var i = haystack.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = haystack.IndexOf(needle, i + 1, StringComparison.Ordinal))
        {
            count++;
        }
        return count;
    }

    private sealed class FakeApi(string? searchId, List<string> itemIds, FetchResult fetch) : IPoEApiClient
    {
        public List<string> Queries { get; } = [];

        public GameVersion CurrentVersion => GameVersion.Poe2;
        public void SetGameVersion(GameVersion version) { }

        public Task<(string? SearchId, List<string> ItemIds)> SearchAsync(string queryJson, CancellationToken ct = default)
        {
            Queries.Add(queryJson);
            return Task.FromResult((searchId, itemIds));
        }

        public Task<FetchResult> FetchItemsAsync(IEnumerable<string> ids, string searchId, CancellationToken ct = default) =>
            Task.FromResult(fetch);

        public string GetSearchUrl(string id) => $"https://trade/{id}";

        public Task<bool> DownloadStatsFileAsync(GameVersion version, string outputPath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }
}
