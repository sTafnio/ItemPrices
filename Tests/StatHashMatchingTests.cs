using System.Text.Json;
using ItemPrices.Core;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Tests for id-based (extended.hashes) item matching and the canonical-text fallback that fixed
/// the Balance of Terror "missing variations" bug (wrong mod text + co-occurring mods per item).
/// </summary>
public class StatHashMatchingTests
{
    // A realistic /fetch response: one Balance of Terror item that carries BOTH Flammability mods.
    // Mods arrive as objects — "description" is the rendered text; the hash/magnitude fields
    // are present on the wire but unmodeled, so they must deserialize without error.
    private const string FetchJson = """
    {
      "result": [
        {
          "id": "abc",
          "listing": { "price": { "currency": "chaos", "amount": 10 } },
          "item": {
            "verified": true,
            "explicitMods": [
              {
                "description": "You are Unaffected by Ignite if you've cast Flammability in the past 10 seconds",
                "hash": "stat.explicit.stat_40907696",
                "mods": [{ "magnitudes": [{ "min": "1", "max": "1" }] }]
              },
              {
                "description": "Inflict Fire Exposure on Hit if you've cast Flammability in the past 10 seconds",
                "hash": "stat.explicit.stat_3259812992",
                "mods": [{ "magnitudes": [{ "min": "1", "max": "1" }] }]
              }
            ],
            "extended": {
              "hashes": {
                "explicit": [
                  ["explicit.stat_40907696", [0]],
                  ["explicit.stat_3259812992", [0]]
                ]
              }
            }
          }
        }
      ]
    }
    """;

    private static readonly JsonSerializerOptions WebOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public void StatIds_extracts_all_hashes_from_the_extended_block()
    {
        var resp = JsonSerializer.Deserialize<FetchResponse>(FetchJson, WebOptions);
        var item = resp!.Result![0].Item;

        var ids = item.StatIds();

        Assert.Equal(2, ids.Count);
        Assert.Contains("explicit.stat_40907696", ids);   // the "You are Unaffected..." mod
        Assert.Contains("explicit.stat_3259812992", ids);  // the "Inflict Fire Exposure..." mod
    }

    // The Allflame-league /fetch format: explicitMods are plain strings again (as pre-Mirage),
    // and the Forbidden Flame/Flesh + Impossible Escape stats are standalone piped IDs
    // ("base|discriminator") rather than one stat with options.
    private const string StringModFetchJson = """
    {
      "result": [
        {
          "id": "def",
          "listing": { "price": { "currency": "divine", "amount": 5 } },
          "item": {
            "verified": true,
            "name": "Forbidden Flesh",
            "explicitMods": [
              "Allocates Assassin if you have the matching modifier on Forbidden Flame"
            ],
            "extended": {
              "hashes": {
                "explicit": [
                  ["explicit.stat_2460506030|43122", [0]]
                ]
              }
            }
          }
        }
      ]
    }
    """;

    [Fact]
    public void Plain_string_mods_deserialize_and_piped_hashes_extract()
    {
        var resp = JsonSerializer.Deserialize<FetchResponse>(StringModFetchJson, WebOptions);
        var item = resp!.Result![0].Item;

        Assert.Equal(
            "Allocates Assassin if you have the matching modifier on Forbidden Flame",
            item.ExplicitMods![0].Description);
        Assert.Equal(["explicit.stat_2460506030|43122"], item.StatIds());
    }

    [Fact]
    public void StatIds_is_empty_when_no_extended_block()
    {
        var item = new ItemData("X", "Jewel", [new ItemMod("some mod")], true, Extended: null);
        Assert.Empty(item.StatIds());
    }

    [Fact]
    public void Canonical_text_fallback_matches_a_mod_the_config_text_would_miss()
    {
        // The config pattern omits the "You are " prefix; matching the config text fails...
        const string configText = "Unaffected by Ignite if you've cast Flammability in the past 10 seconds";
        const string realMod = "You are Unaffected by Ignite if you've cast Flammability in the past 10 seconds";
        Assert.False(SearchService.MatchMod(configText, realMod));

        // ...but matching the canonical stat text (what the item renders) succeeds.
        Assert.True(SearchService.MatchMod(realMod, realMod));
    }

    [Fact]
    public void Co_occurring_mods_on_one_item_all_match()
    {
        string[] mods =
        [
            "You are Unaffected by Ignite if you've cast Flammability in the past 10 seconds",
            "Inflict Fire Exposure on Hit if you've cast Flammability in the past 10 seconds"
        ];
        string[] patterns =
        [
            "You are Unaffected by Ignite if you've cast Flammability in the past 10 seconds",
            "Inflict Fire Exposure on Hit if you've cast Flammability in the past 10 seconds",
            "Immune to Curses if you've cast Despair in the past 10 seconds"
        ];

        var matched = SearchService.MatchingPatternIndices(mods, patterns);

        Assert.Equal([0, 1], matched); // both Flammability mods, not just the first; Despair absent
    }
}
