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

    private const string ConfigPath = "appsettings.json";

    public static async Task<PoEApiConfig> LoadAsync()
    {
        if (!File.Exists(ConfigPath))
        {
            throw new FileNotFoundException($"Configuration file '{ConfigPath}' not found.");
        }

        await using var stream = File.OpenRead(ConfigPath);
        var config = await JsonSerializer.DeserializeAsync<PoEApiConfig>(stream);

        return config ?? throw new InvalidOperationException("Failed to deserialize configuration.");
    }
}
