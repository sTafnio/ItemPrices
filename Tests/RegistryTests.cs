using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Integration tests for the data-driven item registry (JSON files under Data/).
/// </summary>
public class RegistryTests
{
    [Fact]
    public void Poe1_items_load_with_expected_pattern_counts()
    {
        var configs = JsonItemRegistry.Load(GameVersion.Poe1);

        var dragonfang = configs.SingleOrDefault(c => c.Name == "Replica Dragonfang");
        Assert.NotNull(dragonfang);
        Assert.Equal(287, dragonfang!.Patterns.Length);
        Assert.Contains(dragonfang.Patterns, p => p.Text.Contains("Fireball"));

        // Real Dragonfangs carry indexable_skill_N (verified on live listings 2026-11-11). Raise Zombie and
        // Raise Spectre also exist as look-alike stats (stat_2739830820 / stat_3235814433) with the same
        // text, which match no Dragonfang, so a pattern on one of those silently never finds anything.
        Assert.All(dragonfang.Patterns, p => Assert.StartsWith("explicit.indexable_skill_", p.StatId));

        var megalomaniac = configs.SingleOrDefault(c => c.Name == "Megalomaniac");
        Assert.NotNull(megalomaniac);
        Assert.Equal(287, megalomaniac!.Patterns.Length);
    }

    [Fact]
    public void Enumerated_and_constrained_items_round_trip_through_json()
    {
        var configs = JsonItemRegistry.Load(GameVersion.Poe1);

        // Impossible Escape's keystones are standalone piped stats since Allflame
        // (previously one option-enumerated stat), one pattern per keystone.
        var impossible = configs.Single(c => c.Name == "Impossible Escape");
        Assert.Equal(48, impossible.Patterns.Length);
        Assert.All(impossible.Patterns, p =>
        {
            Assert.StartsWith("explicit.stat_2422708892|", p.StatId);
            Assert.False(p.EnumerateOptions);
        });

        // Watcher's Eye is unique + uncorrupted.
        var watchers = configs.Single(c => c.Name == "Watcher's Eye");
        Assert.Equal(Rarity.Unique, watchers.Constraints.Rarity);
        Assert.False(watchers.Constraints.Corrupted);
    }

    [Fact]
    public void Patterns_carry_stable_stat_ids_so_text_reworks_dont_break_resolution()
    {
        var configs = JsonItemRegistry.Load(GameVersion.Poe1);

        var bot = configs.Single(c => c.Name == "Balance of Terror");
        Assert.All(bot.Patterns, p => Assert.False(string.IsNullOrEmpty(p.StatId)));
        // The "You are Unaffected by Ignite..." mod keeps this ID regardless of future wording.
        Assert.Contains(bot.Patterns, p => p.StatId == "explicit.stat_40907696");

        // Formerly option-enumerated items now carry one piped stat ID per variant.
        var thread = configs.Single(c => c.Name == "Thread of Hope");
        Assert.Equal(5, thread.Patterns.Length);
        Assert.Equal("explicit.stat_3642528642|1", thread.Patterns[0].StatId);
        Assert.False(thread.Patterns[0].EnumerateOptions);
    }

    [Fact]
    public void Split_Personality_rolls_two_of_nine_generic_mods_and_is_searched_by_name()
    {
        var split = JsonItemRegistry.Load(GameVersion.Poe1).Single(c => c.Name == "Split Personality");

        // Two of nine mods per jewel (verified on 100 live Covens listings 2026-11-15): 36 combinations.
        Assert.Equal(2, split.ModsPerItem);
        Assert.True(split.PricedByCombination);
        Assert.Equal(9, split.Patterns.Length);
        Assert.Equal(9, split.Patterns.Select(p => p.StatId).Distinct().Count());
        Assert.Equal(36, SearchService.CombinationCount(split));

        // "+5 to maximum Life" etc. are on countless items, so the query needs the unique's name.
        Assert.Equal("Split Personality", split.Constraints.Name);
        Assert.Equal("Crimson Jewel", split.Constraints.Type);
        Assert.Equal(Rarity.Unique, split.Constraints.Rarity);
        Assert.Contains(split.Patterns, p => p.StatId == "explicit.stat_328541901" && p.Text == "+5 to Intelligence");
    }

    [Fact]
    public void Poe2_items_are_tagged_with_the_poe2_version()
    {
        var configs = JsonItemRegistry.Load(GameVersion.Poe2);

        var controlled = configs.Single(c => c.Name == "Controlled Metamorphosis");
        Assert.Equal(GameVersion.Poe2, controlled.Version);
        Assert.Equal(8, controlled.Patterns.Length);
    }
}
