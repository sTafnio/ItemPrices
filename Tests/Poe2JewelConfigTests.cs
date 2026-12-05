using System.Text.Json;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Shape of the second batch of PoE2 jewel configs (timeless-jewel types, socket counts,
/// keystone variants, effect buckets), and the PoE2 mod-text markup handling they rely on.
/// </summary>
public class Poe2JewelConfigTests
{
    private static ItemSearchConfig Item(string name) =>
        JsonItemRegistry.Load(GameVersion.Poe2).Single(c => c.Name == name);

    [Fact]
    public void Timeless_jewels_list_one_pattern_per_leader_line()
    {
        var heroic = Item("Heroic Tragedy");
        Assert.Equal(3, heroic.Patterns.Length);
        Assert.All(heroic.Patterns, p => Assert.StartsWith("explicit.stat_3418580811|", p.StatId));
        foreach (var leader in new[] { "Vorana", "Medved", "Olroth" })
        {
            Assert.Contains(heroic.Patterns, p => p.Text.Contains($"line of {leader}") && p.Text.Contains("Kalguur"));
        }

        var hate = Item("Undying Hate");
        Assert.Equal(5, hate.Patterns.Length);
        foreach (var leader in new[] { "Amanamu", "Kulemak", "Kurgal", "Tecrod", "Ulaman" })
        {
            Assert.Contains(hate.Patterns, p => p.Text.Contains($"tribute to {leader}") && p.Text.Contains("Abyssals"));
        }

        // Seeds are magnitudes and deliberately not pinned.
        Assert.All(heroic.Patterns.Concat(hate.Patterns), p => Assert.Null(p.Min));
    }

    [Fact]
    public void Voices_pins_two_three_and_four_sockets()
    {
        var voices = Item("Voices");

        Assert.Equal(3, voices.Patterns.Length);
        Assert.All(voices.Patterns, p => Assert.Equal("explicit.stat_3929993388", p.StatId));
        Assert.Equal([2m, 3m, 4m], voices.Patterns.Select(p => p.Min!.Value));
        Assert.All(voices.Patterns, p => Assert.Equal(p.Min, p.Max));
        Assert.Contains(voices.Patterns, p => p.Text == "Allocates 3 Sinister Jewel sockets");
    }

    [Fact]
    public void From_Nothing_lists_all_33_keystone_variants()
    {
        var fromNothing = Item("From Nothing");

        Assert.Equal(33, fromNothing.Patterns.Length);
        Assert.All(fromNothing.Patterns, p =>
        {
            Assert.StartsWith("explicit.stat_2422708892|", p.StatId);
            Assert.StartsWith("Passives in Radius of ", p.Text);
        });
        Assert.Contains(fromNothing.Patterns, p => p.Text.Contains("Resolute Technique"));
    }

    [Fact]
    public void Against_the_Darkness_lists_the_notable_and_small_pools()
    {
        var atd = Item("Against the Darkness");

        Assert.Equal(23, atd.Patterns.Length);
        Assert.Equal(12, atd.Patterns.Count(p => p.Text.StartsWith("Notable Passive Skills in Radius also grant ")));
        Assert.Equal(11, atd.Patterns.Count(p => p.Text.StartsWith("Small Passive Skills in Radius also grant ")));
        Assert.Equal(23, atd.Patterns.Select(p => p.StatId).Distinct().Count());
        Assert.Contains(atd.Patterns, p => p.Text.Contains("Damage as Extra Lightning Damage"));
        Assert.Contains(atd.Patterns, p => p.Text.EndsWith("also grant # to Spirit")); // stats text carries no sign
    }

    [Fact]
    public void The_Adorned_buckets_magic_and_rare_effect_per_requested_steps()
    {
        var adorned = Item("The Adorned");

        var magic = adorned.Patterns.Where(p => p.StatId == "explicit.stat_461663422").ToList();
        var rare = adorned.Patterns.Where(p => p.StatId == "explicit.stat_3128077011").ToList();
        Assert.Equal(12, adorned.Patterns.Length);

        Assert.Equal([100m, 110m, 120m, 130m, 140m, 150m], magic.Select(p => p.Min!.Value));
        Assert.Equal([109m, 119m, 129m, 139m, 149m], magic.Take(5).Select(p => p.Max!.Value));
        Assert.Null(magic[^1].Max); // top bucket is open-ended

        Assert.Equal([50m, 55m, 60m, 65m, 70m, 75m], rare.Select(p => p.Min!.Value));
        Assert.Equal([54m, 59m, 64m, 69m, 74m], rare.Take(5).Select(p => p.Max!.Value));
        Assert.Null(rare[^1].Max);

        Assert.Contains(magic, p => p.Text.StartsWith("140-149% increased Effect"));
        Assert.Contains(rare, p => p.Text.StartsWith("75%+ increased Effect"));
    }

    [Fact]
    public void Rite_of_Passage_lists_one_pattern_per_spirit()
    {
        var rite = Item("Rite of Passage");

        Assert.InRange(rite.Patterns.Length, 9, 10);
        Assert.Equal(rite.Patterns.Length, rite.Patterns.Select(p => p.StatId).Distinct().Count());
        Assert.All(rite.Patterns, p =>
        {
            Assert.StartsWith("explicit.stat_", p.StatId);
            Assert.DoesNotContain("|", p.StatId); // one distinct stat per spirit, not a piped family
            Assert.Null(p.Min); // the possession duration roll is deliberately not pinned
        });
        foreach (var spirit in new[] { "Bear", "Boar", "Cat", "Owl", "Ox", "Primate", "Serpent", "Stag", "Wolf" })
        {
            Assert.Contains(rite.Patterns, p => p.Text.Contains($"Spirit Of The {spirit} "));
        }
        Assert.Contains(rite.Patterns, p => p.StatId == "explicit.stat_3403424702"); // Bear, as seen on live listings
    }

    // --- Markup handling: PoE2 mod lines carry "[Key|Display]" / "[Keyword]" markup and newlines ---

    private const string StatsJson = """
    {
      "result": [
        {
          "id": "explicit",
          "label": "Explicit",
          "entries": [
            { "id": "explicit.stat_3929993388", "text": "Allocates # Sinister Jewel sockets", "type": "explicit" },
            { "id": "explicit.stat_461663422", "text": "#% increased Effect of Jewel Socket Passive Skills\ncontaining Corrupted Magic Jewels", "type": "explicit" },
            { "id": "explicit.stat_3128077011", "text": "#% increased Effect of Jewel Socket Passive Skills\ncontaining Corrupted Rare Jewels", "type": "explicit" }
          ]
        }
      ]
    }
    """;

    private const string FetchJson = """
    {
      "result": [
        {
          "id": "v",
          "listing": { "price": { "currency": "chaos", "amount": 300 } },
          "item": {
            "verified": true, "name": "Voices",
            "explicitMods": ["Allocates 3 [SinisterJewelSockets|Sinister] [Jewel] sockets"],
            "extended": { "hashes": { "explicit": [["explicit.stat_3929993388", [0]]] } }
          }
        },
        {
          "id": "a",
          "listing": { "price": { "currency": "chaos", "amount": 500 } },
          "item": {
            "verified": true, "name": "The Adorned",
            "explicitMods": [
              "102% increased Effect of [Jewel] Socket Passive Skills\ncontaining [Corrupted] [ItemRarity|Magic] [Jewel|Jewels]",
              "51% increased Effect of [Jewel] Socket Passive Skills\ncontaining [Corrupted] [ItemRarity|Rare] [Jewel|Jewels]"
            ],
            "extended": { "hashes": { "explicit": [["explicit.stat_461663422", [0]], ["explicit.stat_3128077011", [1]]] } }
          }
        }
      ]
    }
    """;

    [Fact]
    public async Task Pinned_values_are_read_through_poe2_markup_and_line_breaks()
    {
        var fetch = JsonSerializer.Deserialize<FetchResponse>(FetchJson, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var api = new FakeApi("s1", ["v", "a"], FetchResult.FromItems(fetch.Result!));
        var stats = new TradeStatsService();
        stats.SetGameVersion(GameVersion.Poe2);
        stats.LoadFromJson(GameVersion.Poe2, StatsJson);
        var service = new SearchService(api, stats);

        StatPattern Pin(string id, string text, decimal lo, decimal? hi) => new() { StatId = id, Text = text, Min = lo, Max = hi };
        var config = new ItemSearchConfig
        {
            Name = "Markup",
            Version = GameVersion.Poe2,
            Patterns =
            [
                Pin("explicit.stat_3929993388", "Voices 2", 2, 2),
                Pin("explicit.stat_3929993388", "Voices 3", 3, 3),
                Pin("explicit.stat_3929993388", "Voices 4", 4, 4),
                Pin("explicit.stat_461663422", "Magic 100-109", 100, 109),
                Pin("explicit.stat_461663422", "Magic 110-119", 110, 119),
                Pin("explicit.stat_3128077011", "Rare 50-54", 50, 54),
                Pin("explicit.stat_3128077011", "Rare 55-59", 55, 59),
            ]
        };

        var rates = new CurrencyRates(new Dictionary<string, decimal> { ["chaos"] = 1m, ["divine"] = 100m });
        var filters = await service.CollectExpensiveVariationsAsync(config, rates, threshold: 1m);

        // Voices matched the 3-socket pin (not 2 or 4); the Adorned matched exactly one bucket per line.
        Assert.Equal(3, filters.Count);
        Assert.Contains(filters, f => f.OptionName == "Voices 3");
        Assert.Contains(filters, f => f.OptionName == "Magic 100-109");
        Assert.Contains(filters, f => f.OptionName == "Rare 50-54");
    }

    private sealed class FakeApi(string? searchId, List<string> itemIds, FetchResult fetch) : IPoEApiClient
    {
        public GameVersion CurrentVersion => GameVersion.Poe2;
        public void SetGameVersion(GameVersion version) { }

        public Task<(string? SearchId, List<string> ItemIds)> SearchAsync(string queryJson, CancellationToken ct = default) =>
            Task.FromResult((searchId, itemIds));

        public Task<FetchResult> FetchItemsAsync(IEnumerable<string> ids, string searchId, CancellationToken ct = default) =>
            Task.FromResult(fetch);

        public string GetSearchUrl(string id) => $"https://trade/{id}";

        public Task<bool> DownloadStatsFileAsync(GameVersion version, string outputPath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }
}
