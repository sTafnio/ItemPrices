using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Tests parsing of poe.ninja's item-overview response into Foulborn variants
/// (using a captured slice of the real Mirage UniqueArmour response).
/// </summary>
public class FoulbornNinjaTests
{
    // Real lines from poe.ninja/poe1/api/economy/stash/current/item/overview?league=Mirage&type=UniqueArmour,
    // plus synthetic base/linked/corrupted/no-tradeInfo lines exercising the overview's line selection.
    private const string Sample = """
    {
      "lines": [
        {
          "name": "Foulborn The Three Dragons",
          "baseType": "Golden Mask",
          "variant": "Chaos Freeze",
          "explicitModifiers": [{"text":"+(26-30)% to all Elemental Resistances","optional":false}],
          "mutatedModifiers": [{"text":"Your Chaos Damage can Freeze","optional":false}],
          "tradeInfo": [{"mod":"explicit.stat_2973498992","min":0,"max":0}],
          "divineValue": 1924,
          "chaosValue": 1270000,
          "listingCount": 62
        },
        {
          "name": "Foulborn The Three Dragons",
          "baseType": "Golden Mask",
          "variant": "Chaos Freeze, Chaos Ignite",
          "mutatedModifiers": [{"text":"Your Chaos Damage can Freeze","optional":false},{"text":"Your Chaos Damage can Ignite","optional":false}],
          "tradeInfo": [{"mod":"explicit.stat_2973498992"},{"mod":"explicit.stat_1111111111"}],
          "divineValue": 1.51,
          "chaosValue": 997,
          "listingCount": 3
        },
        {
          "name": "Foulborn The Three Dragons",
          "baseType": "Golden Mask",
          "variant": "Chaos Poison",
          "mutatedModifiers": [{"text":"Your Chaos Damage can Poison","optional":false}],
          "chaosValue": 42,
          "listingCount": 1
        },
        {
          "name": "The Three Dragons",
          "baseType": "Golden Mask",
          "explicitModifiers": [{"text":"+(26-30)% to all Elemental Resistances","optional":false}],
          "chaosValue": 16.5,
          "listingCount": 140
        },
        {
          "name": "The Three Dragons",
          "baseType": "Golden Mask",
          "links": 6,
          "divineValue": 99,
          "chaosValue": 65000,
          "listingCount": 4
        },
        {
          "name": "The Three Dragons",
          "baseType": "Golden Mask",
          "corrupted": true,
          "chaosValue": 5,
          "listingCount": 9
        },
        {
          "name": "Demigod's Dominance",
          "baseType": "Golden Mantle",
          "explicitModifiers": [{"text":"+1 to Level of Socketed Gems","optional":false}],
          "divineValue": 5,
          "listingCount": 10
        }
      ]
    }
    """;

    [Fact]
    public void Parses_only_foulborn_lines_with_trade_ids()
    {
        var variants = PoeNinjaService.ParseFoulbornVariants(Sample);

        // The non-foulborn Demigod's line is excluded.
        Assert.Equal(2, variants.Count);
        Assert.All(variants, v => Assert.StartsWith("Foulborn", v.Name));
    }

    [Fact]
    public void Extracts_trade_stat_ids_price_and_strips_name_prefix()
    {
        var single = PoeNinjaService.ParseFoulbornVariants(Sample)
            .Single(v => v.Variant == "Chaos Freeze");

        Assert.Equal("The Three Dragons", single.BaseName);   // "Foulborn " stripped for the trade name field
        Assert.Equal("Golden Mask", single.BaseType);
        Assert.Equal(1924m, single.DivineValue);
        Assert.Equal(["explicit.stat_2973498992"], single.TradeStatIds);
        Assert.Single(single.MutatedMods);                    // single mutation = the valuable kind
    }

    [Fact]
    public void Trade_id_count_distinguishes_single_from_multi_mutation()
    {
        var variants = PoeNinjaService.ParseFoulbornVariants(Sample);
        var single = variants.Single(v => v.Variant == "Chaos Freeze");
        var dbl = variants.Single(v => v.Variant == "Chaos Freeze, Chaos Ignite");

        Assert.Single(single.TradeStatIds);       // 1 mutation, valuable (1924 div)
        Assert.Equal(2, dbl.TradeStatIds.Count);   // 2 mutations, near-worthless (1.51 div)
    }

    [Fact]
    public void Overview_base_price_is_the_unlinked_uncorrupted_line()
    {
        var group = Assert.Single(PoeNinjaService.BuildFoulbornOverview(Sample));

        Assert.Equal("The Three Dragons", group.BaseName);
        Assert.Equal("Golden Mask", group.BaseType);
        Assert.Equal(16.5m, group.BaseChaosValue);   // not the 6-link (65000 c) or corrupted (5 c) line
        Assert.Null(group.BaseDivineValue);          // ninja omits divineValue on cheap lines
        Assert.Equal(140, group.BaseListingCount);
    }

    [Fact]
    public void Overview_includes_unsearchable_variants_and_lists_single_mutations_first()
    {
        var group = PoeNinjaService.BuildFoulbornOverview(Sample).Single();

        // "Chaos Poison" has no tradeInfo, so the snipe parser drops it — the overview must not.
        Assert.Equal(3, group.Variants.Count);
        // Labels are the real mutated mod text, not poe.ninja's short variant nickname.
        Assert.Equal(
            [
                "Your Chaos Damage can Freeze",
                "Your Chaos Damage can Poison",
                "Your Chaos Damage can Freeze, Your Chaos Damage can Ignite",
            ],
            group.Variants.Select(v => v.Label).ToList());
        Assert.Equal([1, 1, 2], group.Variants.Select(v => v.MutationCount).ToList());

        // Chaos value is the canonical price; divine may be absent.
        var poison = group.Variants.Single(v => v.Label == "Your Chaos Damage can Poison");
        Assert.Equal(42m, poison.ChaosValue);
        Assert.Null(poison.DivineValue);
    }

    [Fact]
    public void Overview_threads_trade_stat_ids_onto_variants()
    {
        var group = PoeNinjaService.BuildFoulbornOverview(Sample).Single();

        var freeze = group.Variants.Single(v => v.Label == "Your Chaos Damage can Freeze");
        Assert.Equal(["explicit.stat_2973498992"], freeze.TradeStatIds);

        // "Chaos Poison" has no tradeInfo in the response, so it can't be precisely searched.
        var poison = group.Variants.Single(v => v.Label == "Your Chaos Damage can Poison");
        Assert.Empty(poison.TradeStatIds);
    }

    [Fact]
    public void OtherMutationStatIds_excludes_siblings_but_not_self()
    {
        var group = PoeNinjaService.BuildFoulbornOverview(Sample).Single();
        var freeze = group.Variants.Single(v => v.Label == "Your Chaos Damage can Freeze");

        // The two-mutation "Freeze, Ignite" sibling contributes the ignite mod; the single Freeze's
        // own mod is not in its own exclusion set.
        Assert.Equal(["explicit.stat_1111111111"], group.OtherMutationStatIds(freeze));
    }

    [Fact]
    public void Isolation_query_requires_own_mods_and_excludes_siblings()
    {
        var group = PoeNinjaService.BuildFoulbornOverview(Sample).Single();
        var freeze = group.Variants.Single(v => v.Label == "Your Chaos Damage can Freeze");

        var query = SearchService.BuildVariantIsolationQuery(group, freeze, GameVersion.Poe1);
        var json = TradeQuerySerializer.ToJson(query);

        Assert.Contains("\"name\":\"The Three Dragons\"", json);
        Assert.Contains("\"mutated\":{\"option\":\"true\"}", json);
        Assert.Contains("\"corrupted\":{\"option\":\"false\"}", json);   // uncorrupted only
        Assert.Contains("\"type\":\"and\"", json);
        Assert.Contains("explicit.stat_2973498992", json);   // required: this variant's own mod
        Assert.Contains("\"type\":\"not\"", json);
        Assert.Contains("explicit.stat_1111111111", json);   // excluded: the sibling's extra mod
    }

    [Fact]
    public void Base_query_is_unique_uncorrupted_and_not_foulborn()
    {
        var group = PoeNinjaService.BuildFoulbornOverview(Sample).Single();

        var json = TradeQuerySerializer.ToJson(SearchService.BuildBaseQuery(group, GameVersion.Poe1));

        Assert.Contains("\"name\":\"The Three Dragons\"", json);
        Assert.Contains("\"unique\"", json);
        Assert.Contains("\"mutated\":{\"option\":\"false\"}", json);     // clean base, not foulborn
        Assert.Contains("\"corrupted\":{\"option\":\"false\"}", json);   // uncorrupted only
    }
}
