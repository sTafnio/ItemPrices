using System.Text.Json.Nodes;
using ItemPrices.Core;
using ItemPrices.Items;

namespace ItemPrices.Tests;

/// <summary>
/// The settings menu: parsing what gets pasted, saving back to the live appsettings.json without
/// losing other keys, and applying a change to the running trade client.
/// </summary>
public class SettingsTests
{
    private const string Sid = "f8cc01af972eea0888388ee18af2ff87";

    [Theory]
    [InlineData(Sid)]
    [InlineData("  \"" + Sid + "\"  ")]
    [InlineData("POESESSID=" + Sid)]
    [InlineData("POESESSID=" + Sid + ";")]
    public void Session_id_pasted_as_value_or_pair(string input)
    {
        var cookies = SettingsInput.ParseCookies(SettingsInput.SessionCookie, input);

        Assert.Equal(Sid, cookies[SettingsInput.SessionCookie]);
        Assert.False(cookies.ContainsKey(SettingsInput.ClearanceCookie));
    }

    [Theory]
    [InlineData("cf_clearance=abc-DEF_1.2; cf_chl_rc_ni=1; POESESSID=" + Sid + "; POETOKEN=eyJ0.x.y")]
    [InlineData("cookie: cf_clearance=abc-DEF_1.2; POESESSID=" + Sid)]
    public void Whole_cookie_header_sets_both_and_ignores_the_rest(string header)
    {
        // Either menu entry takes the whole header and finds both cookies in it.
        var cookies = SettingsInput.ParseCookies(SettingsInput.ClearanceCookie, header);

        Assert.Equal(Sid, cookies[SettingsInput.SessionCookie]);
        Assert.Equal("abc-DEF_1.2", cookies[SettingsInput.ClearanceCookie]);
        Assert.Equal(2, cookies.Count);
    }

    [Fact]
    public void Bare_value_containing_equals_signs_is_not_split()
    {
        var cookies = SettingsInput.ParseCookies(SettingsInput.ClearanceCookie, "abc=def==");

        Assert.Equal("abc=def==", cookies[SettingsInput.ClearanceCookie]);
    }

    [Fact]
    public void Session_id_shape_check()
    {
        Assert.True(SettingsInput.LooksLikeSessionId(Sid));
        Assert.False(SettingsInput.LooksLikeSessionId(Sid[..20]));
    }

    [Theory]
    [InlineData("user-agent: Mozilla/5.0 (Windows NT 10.0) Chrome/157.0.0.0", "Mozilla/5.0 (Windows NT 10.0) Chrome/157.0.0.0")]
    [InlineData("\"Mozilla/5.0 X\"", "Mozilla/5.0 X")]
    [InlineData("   ", null)]
    public void User_agent_paste_is_cleaned(string input, string? expected)
    {
        Assert.Equal(expected, SettingsInput.CleanUserAgent(input));
    }

    [Theory]
    [InlineData("2", "Hardcore Mirage")]
    [InlineData("hardcore mirage", "Hardcore Mirage")] // league names are case-sensitive: take the listed spelling
    [InlineData("Next League", "Next League")]         // not listed yet: kept as typed
    [InlineData("", null)]
    [InlineData("0", null)]
    [InlineData("9", null)]
    public void League_pick_by_number_or_name(string input, string? expected)
    {
        string[] leagues = ["Mirage", "Hardcore Mirage", "Standard"];

        Assert.Equal(expected, SettingsInput.ResolveLeague(input, leagues));
    }

    [Fact]
    public void Secrets_are_masked_but_keep_length_and_ends()
    {
        Assert.Equal("f8cc...ff87 (32 chars)", SettingsInput.Mask(Sid));
        Assert.Equal("(not set)", SettingsInput.Mask(""));
        Assert.Equal("***** (5 chars)", SettingsInput.Mask("short"));
    }

    [Fact]
    public async Task Save_updates_settings_and_keeps_every_other_key()
    {
        var dir = Directory.CreateTempSubdirectory("itemprices-settings-").FullName;
        try
        {
            var path = Path.Combine(dir, "appsettings.json");
            await File.WriteAllTextAsync(path, """
                {
                  "_comment": "keep me",
                  "sessionId": "old",
                  "cfClearance": "old-cf",
                  "userAgent": "Old/1.0",
                  "league": "Allflame",
                  "leaguePoe2": "Runes of Aldur",
                  "maxFiltersPerSearch": 150,
                  "wireguardConfig": "vpn.conf",
                  "futureKey": { "nested": true }
                }
                """);

            var loaded = await PoEApiConfig.LoadFromAsync(path);
            Assert.Equal(path, loaded.FilePath);

            var changed = loaded with
            {
                League = "Mirage",
                LeaguePoe2 = "Forbidden Rites",
                SessionId = Sid,
                CfClearance = "new-cf",
                UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/157.0.0.0"
            };
            await changed.SaveAsync();

            var reloaded = await PoEApiConfig.LoadFromAsync(path);
            Assert.Equal(changed, reloaded);

            var raw = await File.ReadAllTextAsync(path);
            var json = JsonNode.Parse(raw)!.AsObject();
            Assert.Equal("keep me", (string?)json["_comment"]);
            Assert.Equal(150, (int?)json["maxFiltersPerSearch"]);
            Assert.Equal("vpn.conf", (string?)json["wireguardConfig"]);
            Assert.True((bool?)json["futureKey"]!["nested"]);
            Assert.Contains("(Windows NT 10.0; Win64; x64)", raw); // written readably, not \u-escaped
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Applied_config_switches_the_league_without_a_new_client()
    {
        var config = new PoEApiConfig("sid", "cf", "UnitTest/1.0", "Allflame", 150, "Runes of Aldur");
        using var api = new PoEApiClient(config);

        api.ApplyConfig(config with { League = "Mirage", LeaguePoe2 = "Forbidden Rites" });

        Assert.Equal("https://www.pathofexile.com/trade/search/Mirage/x", api.GetSearchUrl("x"));
        api.SetGameVersion(GameVersion.Poe2);
        Assert.Equal("https://www.pathofexile.com/trade2/search/poe2/Forbidden%20Rites/x", api.GetSearchUrl("x"));
    }
}
