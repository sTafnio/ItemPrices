using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ItemPrices.Items;

namespace ItemPrices.Core;

public sealed record PoEApiConfig(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("cfClearance")] string CfClearance,
    [property: JsonPropertyName("userAgent")] string UserAgent,
    [property: JsonPropertyName("league")] string League,
    [property: JsonPropertyName("maxFiltersPerSearch")] int? MaxFiltersPerSearch = null,
    [property: JsonPropertyName("leaguePoe2")] string? LeaguePoe2 = null,
    [property: JsonPropertyName("wireguardConfig")] string? WireGuardConfig = null,
    [property: JsonPropertyName("wireproxyPath")] string? WireproxyPath = null
)
{
    public int ActualMaxFiltersPerSearch => MaxFiltersPerSearch ?? 150;

    /// <summary>
    /// Folder the config was loaded from. A WireGuard <c>.conf</c> placed here turns the tunnel on
    /// (<see cref="WireGuardTunnel"/>); relative <c>wireguardConfig</c>/<c>wireproxyPath</c> resolve against it.
    /// </summary>
    [JsonIgnore]
    public string? ConfigDirectory { get; init; }

    /// <summary>
    /// League for a game version. PoE1 and PoE2 leagues run concurrently under different names:
    /// <c>league</c> is the PoE1 league, <c>leaguePoe2</c> the PoE2 one. When <c>leaguePoe2</c> is
    /// unset, PoE2 falls back to <c>league</c> so older configs keep working (with a warning at the menu).
    /// </summary>
    public string LeagueFor(GameVersion version) =>
        version == GameVersion.Poe2 && !string.IsNullOrWhiteSpace(LeaguePoe2) ? LeaguePoe2 : League;

    /// <summary>The appsettings.json this config was loaded from; the settings menu saves back to it.</summary>
    [JsonIgnore]
    public string? FilePath { get; init; }

    private const string ConfigFileName = "appsettings.json";

    public static async Task<PoEApiConfig> LoadAsync()
    {
        var path = AppPaths.FindExisting(ConfigFileName);
        if (path is null)
        {
            throw new FileNotFoundException(
                $"Configuration file '{ConfigFileName}' not found. " +
                "Copy 'appsettings.example.json' to 'appsettings.json' and fill in your session values.");
        }

        return await LoadFromAsync(path);
    }

    public static async Task<PoEApiConfig> LoadFromAsync(string path)
    {
        var fullPath = Path.GetFullPath(path);
        await using var stream = File.OpenRead(fullPath);
        var config = await JsonSerializer.DeserializeAsync<PoEApiConfig>(stream);

        return config is null
            ? throw new InvalidOperationException("Failed to deserialize configuration.")
            : config with { FilePath = fullPath, ConfigDirectory = Path.GetDirectoryName(fullPath) };
    }

    private static readonly JsonSerializerOptions SaveOptions = new()
    {
        WriteIndented = true,
        // Keep the file readable: no +-style escapes in user agents.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Write the settings-menu fields (leagues, cookies, user agent) back to <see cref="FilePath"/>.
    /// Every other key in the file is left as it is, including comments-as-keys and keys this version
    /// doesn't know. The write goes to a temp file first and then replaces the original, so a crash
    /// mid-write can't truncate the file holding the session cookies.
    /// </summary>
    public async Task SaveAsync()
    {
        var path = FilePath ?? throw new InvalidOperationException("This config wasn't loaded from a file, so there's nowhere to save it.");

        var root = JsonNode.Parse(await File.ReadAllTextAsync(path)) as JsonObject ?? [];
        root["sessionId"] = SessionId;
        root["cfClearance"] = CfClearance;
        root["userAgent"] = UserAgent;
        root["league"] = League;
        if (LeaguePoe2 is not null) root["leaguePoe2"] = LeaguePoe2;

        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, root.ToJsonString(SaveOptions) + Environment.NewLine);
        File.Move(temp, path, overwrite: true);
    }
}
