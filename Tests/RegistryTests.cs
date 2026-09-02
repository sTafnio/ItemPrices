using ItemPrices.Items;
using ItemPrices.QueryBuilder;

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
        Assert.Equal(280, dragonfang!.Patterns.Length);
        Assert.Contains(dragonfang.Patterns, p => p.Text.Contains("Fireball"));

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
    public void Poe2_items_are_tagged_with_the_poe2_version()
    {
        var configs = JsonItemRegistry.Load(GameVersion.Poe2);

        var controlled = configs.Single(c => c.Name == "Controlled Metamorphosis");
        Assert.Equal(GameVersion.Poe2, controlled.Version);
        Assert.Equal(8, controlled.Patterns.Length);
    }
}
