using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using ItemPrices.Items;

namespace ItemPrices.Core;

public sealed class PoEApiClient : IPoEApiClient
{
    private readonly HttpClient _client;
    private readonly RateLimiter _rateLimiter;
    private readonly PoEApiConfig _config;
    public GameVersion CurrentVersion { get; private set; } = GameVersion.Poe1;

    public PoEApiClient(PoEApiConfig config)
    {
        _config = config;
        _rateLimiter = new RateLimiter();

        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectCallback = async (context, cancellationToken) =>
            {
                var entry = await Dns.GetHostEntryAsync(context.DnsEndPoint.Host, AddressFamily.InterNetwork, cancellationToken);
                var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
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

        _client = new HttpClient(handler)
        {
            BaseAddress = new Uri("https://www.pathofexile.com/"),
            Timeout = TimeSpan.FromMinutes(5)
        };

        _client.DefaultRequestHeaders.Add("Accept", "*/*");
        _client.DefaultRequestHeaders.Add("Accept-Language", "de,en-US;q=0.9,en;q=0.8");
        _client.DefaultRequestHeaders.Add("Connection", "keep-alive");
        _client.DefaultRequestHeaders.Add("DNT", "1");
        _client.DefaultRequestHeaders.Add("Sec-Fetch-Dest", "empty");
        _client.DefaultRequestHeaders.Add("Sec-Fetch-Mode", "cors");
        _client.DefaultRequestHeaders.Add("Sec-Fetch-Site", "same-origin");
        _client.DefaultRequestHeaders.Add("Sec-GPC", "1");
        _client.DefaultRequestHeaders.Add("X-Requested-With", "XMLHttpRequest");

        _client.DefaultRequestHeaders.Add("Cookie", $"POESESSID={config.SessionId}; cf_clearance={config.CfClearance}");
        _client.DefaultRequestHeaders.Add("User-Agent", config.UserAgent);
    }

    /// <summary>
    /// Set the game version for subsequent API calls.
    /// </summary>
    public void SetGameVersion(GameVersion version) => CurrentVersion = version;

    /// <summary>
    /// Get the API path prefix based on the current game version.
    /// </summary>
    private string ApiPath => CurrentVersion switch
    {
        GameVersion.Poe1 => "api/trade",
        GameVersion.Poe2 => "api/trade2",
        _ => "api/trade"
    };

    /// <summary>
    /// Get the trade URL prefix based on the current game version.
    /// </summary>
    private string TradeUrl => CurrentVersion switch
    {
        GameVersion.Poe1 => "trade/search",
        GameVersion.Poe2 => "trade2/search/poe2",
        _ => "trade/search"
    };

    /// <summary>
    /// Get the league path segment based on the current game version.
    /// PoE2 uses "poe2/{League}" in the API path.
    /// </summary>
    private string LeaguePath => CurrentVersion switch
    {
        GameVersion.Poe1 => _config.League,
        GameVersion.Poe2 => $"poe2/{_config.League}",
        _ => _config.League
    };

    public async Task<(string? SearchId, List<string> ItemIds)> SearchAsync(
        string queryJson,
        CancellationToken cancellationToken = default)
    {
        await _rateLimiter.WaitForSlotAsync("search", cancellationToken).ConfigureAwait(false);

        var request = new HttpRequestMessage(HttpMethod.Post, $"{ApiPath}/search/{LeaguePath}")
        {
            Content = new StringContent(queryJson, Encoding.UTF8, "application/json")
        };

        // POST specific headers from browser
        request.Headers.Add("Origin", "https://www.pathofexile.com");
        request.Headers.Add("Referer", $"https://www.pathofexile.com/{TradeUrl}/{_config.League}");
        request.Headers.Add("Priority", "u=0");
        request.Headers.Add("TE", "trailers");

        var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        _rateLimiter.UpdateFromHeaders(response.Headers);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"[ERROR] Search failed: {response.StatusCode} - {error}");
            return (null, []);
        }

        var result = await response.Content.ReadFromJsonAsync<SearchResponse>(cancellationToken).ConfigureAwait(false);
        return (result?.Id, result?.Result ?? []);
    }

    public async Task<FetchResponse?> FetchItemsAsync(
        IEnumerable<string> itemIds,
        string searchId,
        CancellationToken cancellationToken = default)
    {
        if (!itemIds.Any()) return null;

        await _rateLimiter.WaitForSlotAsync("fetch", cancellationToken).ConfigureAwait(false);

        var ids = string.Join(",", itemIds);
        var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiPath}/fetch/{ids}?query={searchId}");

        // GET specific headers from browser
        request.Headers.Add("Referer", $"https://www.pathofexile.com/{TradeUrl}/{_config.League}/{searchId}");

        var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        _rateLimiter.UpdateFromHeaders(response.Headers);

        if (!response.IsSuccessStatusCode)
        {
            var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"[ERROR] Fetch failed: {response.StatusCode} - {error}");
            return null;
        }

        return await response.Content.ReadFromJsonAsync<FetchResponse>(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Build the public trade search URL for a given search ID.
    /// </summary>
    public string GetSearchUrl(string searchId) =>
        $"https://www.pathofexile.com/{TradeUrl}/{_config.League}/{searchId}";

    public void Dispose() => _client.Dispose();
}

