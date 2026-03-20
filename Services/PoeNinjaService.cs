using ItemPrices.Core;
using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using ItemPrices.Items;

namespace ItemPrices.Services;

public interface IPoeNinjaService
{
    Task<CurrencyRates> GetCurrencyRatesAsync(string league, GameVersion version = GameVersion.Poe1);
}

public sealed class PoeNinjaService(PoEApiConfig config) : IPoeNinjaService
{
    private readonly HttpClient _client = CreateClient(config);

    private static HttpClient CreateClient(PoEApiConfig config)
    {
        // Force IPv4 to avoid VPN/IPv6 routing issues (Error 10049)
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectCallback = async (context, cancellationToken) =>
            {
                // Force DNS resolution to IPv4
                var entry = await Dns.GetHostEntryAsync(context.DnsEndPoint.Host, System.Net.Sockets.AddressFamily.InterNetwork, cancellationToken);
                var socket = new Socket(System.Net.Sockets.AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
                socket.NoDelay = true;

                try
                {
                    await socket.ConnectAsync(entry.AddressList, context.DnsEndPoint.Port, cancellationToken);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            }
        };

        var client = new HttpClient(handler);
        client.DefaultRequestHeaders.Add("User-Agent", config.UserAgent);
        client.DefaultRequestHeaders.Add("Accept", "application/json");
        return client;
    }

    public async Task<CurrencyRates> GetCurrencyRatesAsync(string league, GameVersion version = GameVersion.Poe1)
    {
        var rates = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        string? url = null;

        try
        {
            url = version switch
            {
                GameVersion.Poe1 => $"https://poe.ninja/poe1/api/economy/exchange/current/overview?league={league}&type=Currency",
                GameVersion.Poe2 => $"https://poe.ninja/poe2/api/economy/exchange/current/overview?league={league}&type=Currency",
                _ => throw new ArgumentOutOfRangeException(nameof(version))
            };

            var response = await _client.GetFromJsonAsync<PoeNinjaResponse>(url);

            if (response?.Lines is not null)
            {
                foreach (var line in response.Lines)
                {
                    if (!string.IsNullOrEmpty(line.Id) && line.PrimaryValue > 0)
                    {
                        rates[line.Id] = line.PrimaryValue;
                    }
                }
            }

            // Ensure Chaos is always 1
            rates.TryAdd("chaos", 1.0m);
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] PoeNinja failed to fetch from: {url}");
            Console.WriteLine($"[ERROR] Exception: {ex.Message}");
            if (ex.InnerException != null)
            {
                Console.WriteLine($"[ERROR] Inner Exception: {ex.InnerException.Message}");
            }
        }

        return new CurrencyRates(rates);
    }
}

/// <summary>
/// Strongly-typed wrapper for currency rates with conversion helpers.
/// </summary>
public sealed class CurrencyRates
{
    private readonly IReadOnlyDictionary<string, decimal> _rates;

    public CurrencyRates(IDictionary<string, decimal> rates)
    {
        _rates = new Dictionary<string, decimal>(rates, StringComparer.OrdinalIgnoreCase);
    }

    public int Count => _rates.Count;

    public bool TryGetValue(string currency, out decimal value) =>
        _rates.TryGetValue(currency, out value);

    public decimal? ConvertToDivine(decimal amount, string fromCurrency)
    {
        if (!_rates.TryGetValue(fromCurrency, out var currencyInChaos))
            return null;

        if (!_rates.TryGetValue("divine", out var divineInChaos) || divineInChaos <= 0)
            return null;

        return amount * currencyInChaos / divineInChaos;
    }

    public decimal GetDivineRate() =>
        _rates.TryGetValue("divine", out var rate) ? rate : 0m;
}

// poe.ninja API response models
internal sealed record PoeNinjaResponse(
    [property: JsonPropertyName("lines")] List<CurrencyLine>? Lines
);

internal sealed record CurrencyLine(
    [property: JsonPropertyName("id")] string? Id,
    [property: JsonPropertyName("primaryValue")] decimal PrimaryValue
);
