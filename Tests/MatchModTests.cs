using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Tests for the multi-stat pattern matcher (anchored '#'-template regex).
/// </summary>
public class MatchModTests
{
    [Theory]
    [InlineData("+# to Level of all Fireball Gems", "+3 to Level of all Fireball Gems", true)]
    [InlineData("+# to Level of all Fireball Gems", "+21 to Level of all Fireball Gems", true)]
    [InlineData("+# to Level of all Fireball Gems", "+3 to Level of all Fire Nova Gems", false)]
    [InlineData("Passive Skills in Radius also grant +# to maximum Life", "Passive Skills in Radius also grant -5 to maximum Life", true)]
    [InlineData("Adds # to # Fire Damage to Spells", "Adds 10 to 20 Fire Damage to Spells", true)]
    [InlineData("Adds # to # Fire Damage to Spells", "Adds 10 to 20 Cold Damage to Spells", false)]
    public void MatchMod_matches_numeric_templates(string pattern, string mod, bool expected)
    {
        Assert.Equal(expected, SearchService.MatchMod(pattern, mod));
    }

    [Theory]
    [InlineData("+# to Level of all Fireball Gems", "+3 to Level of all Fireball Gems and other text")]
    [InlineData("+# to Level of all Fireball Gems", "Some extra +3 to Level of all Fireball Gems")]
    public void MatchMod_is_anchored_and_rejects_partial_lines(string pattern, string mod)
    {
        Assert.False(SearchService.MatchMod(pattern, mod));
    }

    [Fact]
    public void MatchMod_handles_decimal_values()
    {
        Assert.True(SearchService.MatchMod("#% increased Cast Speed while affected by Zealotry", "3.5% increased Cast Speed while affected by Zealotry"));
    }
}
