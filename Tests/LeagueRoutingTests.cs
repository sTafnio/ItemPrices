using ItemPrices.Core;
using ItemPrices.Items;

namespace ItemPrices.Tests;

/// <summary>
/// PoE1 and PoE2 leagues run concurrently under different names, and PoE2 names contain spaces:
/// the client must pick the right league per game version and percent-encode it in URLs.
/// </summary>
public class LeagueRoutingTests
{
    private static PoEApiConfig Config(string? leaguePoe2 = "Runes of Aldur") =>
        new("sid", "cf", "UnitTest/1.0", "Allflame", 150, leaguePoe2);

    [Fact]
    public void LeagueFor_picks_the_per_game_league()
    {
        Assert.Equal("Allflame", Config().LeagueFor(GameVersion.Poe1));
        Assert.Equal("Runes of Aldur", Config().LeagueFor(GameVersion.Poe2));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void LeagueFor_falls_back_to_league_when_poe2_league_is_unset(string? leaguePoe2)
    {
        Assert.Equal("Allflame", Config(leaguePoe2).LeagueFor(GameVersion.Poe2));
    }

    [Fact]
    public void Search_url_percent_encodes_the_poe2_league_and_uses_the_trade2_path()
    {
        using var api = new PoEApiClient(Config());

        api.SetGameVersion(GameVersion.Poe2);
        Assert.Equal("https://www.pathofexile.com/trade2/search/poe2/Runes%20of%20Aldur/abc", api.GetSearchUrl("abc"));

        api.SetGameVersion(GameVersion.Poe1);
        Assert.Equal("https://www.pathofexile.com/trade/search/Allflame/abc", api.GetSearchUrl("abc"));
    }
}
