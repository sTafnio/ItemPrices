using ItemPrices.Items;
using ItemPrices.QueryBuilder;

namespace ItemPrices.Tests;

/// <summary>
/// Shape of the PoE2 item configs generated from stats-poe2.json. PoE2 has no option-enumerated
/// stats: every variation is a standalone (usually piped) stat ID matched via extended.hashes.
/// </summary>
public class Poe2RegistryTests
{
    private static ItemSearchConfig[] All() => JsonItemRegistry.Load(GameVersion.Poe2);

    private static ItemSearchConfig Item(string name) => All().Single(c => c.Name == name);

    [Fact]
    public void Every_poe2_pattern_is_a_unique_rarity_search_keyed_by_a_stat_id()
    {
        var configs = All();

        Assert.Equal(12, configs.Length);
        Assert.All(configs, c =>
        {
            Assert.Equal(GameVersion.Poe2, c.Version);
            Assert.Equal(Rarity.Unique, c.Constraints.Rarity);
            Assert.All(c.Patterns, p =>
            {
                Assert.False(string.IsNullOrEmpty(p.StatId));
                Assert.False(p.EnumerateOptions);
            });
        });
    }

    [Fact]
    public void Megalomaniac_lists_every_allocatable_notable()
    {
        var megalomaniac = Item("Megalomaniac");

        Assert.Equal(875, megalomaniac.Patterns.Length);
        Assert.All(megalomaniac.Patterns, p =>
        {
            Assert.StartsWith("enchant.stat_2954116742|", p.StatId);
            Assert.StartsWith("Allocates ", p.Text);
        });
    }

    [Fact]
    public void Prism_of_Belief_pins_plus2_and_plus3_per_skill_and_ignores_plus1()
    {
        var prism = Item("Prism of Belief");

        Assert.Equal(488, prism.Patterns.Length);
        // Always corrupted, so the config must not exclude corrupted listings.
        Assert.Null(prism.Constraints.Corrupted);

        Assert.All(prism.Patterns, p =>
        {
            Assert.StartsWith("explicit.stat_448592698|", p.StatId);
            Assert.NotNull(p.Min);
            Assert.Equal(p.Min, p.Max);
            Assert.True(p.Min is 2 or 3, $"unexpected level {p.Min} for {p.Text}");
            Assert.StartsWith($"+{p.Min} to Level of all ", p.Text);
        });

        // Exactly one +2 and one +3 candidate per skill stat.
        Assert.All(prism.Patterns.GroupBy(p => p.StatId), g =>
            Assert.Equal([2m, 3m], g.Select(p => p.Min!.Value).OrderBy(v => v)));
    }

    [Fact]
    public void Flesh_Crucible_lists_all_33_keystones()
    {
        var crucible = Item("Flesh Crucible");

        Assert.Equal(33, crucible.Patterns.Length);
        Assert.Null(crucible.Constraints.Corrupted); // always corrupted
        Assert.All(crucible.Patterns, p => Assert.StartsWith("explicit.stat_3831171903|", p.StatId));
        Assert.Contains(crucible.Patterns, p => p.Text == "Resolute Technique");
        Assert.Contains(crucible.Patterns, p => p.Text == "Chaos Inoculation");
    }

    [Fact]
    public void Split_Personality_lists_the_six_class_starting_points()
    {
        var split = Item("Split Personality");

        Assert.Equal(6, split.Patterns.Length);
        Assert.All(split.Patterns, p => Assert.Contains("starting point", p.Text));
        Assert.Equal(6, split.Patterns.Select(p => p.StatId).Distinct().Count());

        // One start per jewel (unchanged in Forbidden Rites, verified live 2026-11-15): it is in the
        // combination price check as six single-mod searches, and stays in the combined snipe search.
        Assert.Equal(1, split.ModsPerItem);
        Assert.False(split.PricedByCombination);
    }
}
