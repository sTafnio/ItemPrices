using System.Text.Json;
using System.Text.Json.Serialization;

namespace ItemPrices.Core;

public sealed record PoEApiConfig(
    [property: JsonPropertyName("sessionId")] string SessionId,
    [property: JsonPropertyName("cfClearance")] string CfClearance,
    [property: JsonPropertyName("userAgent")] string UserAgent,
    [property: JsonPropertyName("league")] string League,
    [property: JsonPropertyName("maxFiltersPerSearch")] int? MaxFiltersPerSearch = null
)
{
    public int ActualMaxFiltersPerSearch => MaxFiltersPerSearch ?? 150;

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

        await using var stream = File.OpenRead(path);
        var config = await JsonSerializer.DeserializeAsync<PoEApiConfig>(stream);

        return config ?? throw new InvalidOperationException("Failed to deserialize configuration.");
    }
}
