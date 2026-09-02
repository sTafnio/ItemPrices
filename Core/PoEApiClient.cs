using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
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
            await HandleApiErrorAsync(response, "Search", cancellationToken).ConfigureAwait(false);
            return (null, []);
        }

        var result = await response.Content.ReadFromJsonAsync<SearchResponse>(cancellationToken).ConfigureAwait(false);
        return (result?.Id, result?.Result ?? []);
    }

    public async Task<FetchResult> FetchItemsAsync(
        IEnumerable<string> itemIds,
        string searchId,
        CancellationToken cancellationToken = default)
    {
        // Materialize once: the source is enumerated for both the empty-check and the join.
        var idList = itemIds as IReadOnlyList<string> ?? itemIds.ToList();
        if (idList.Count == 0) return FetchResult.Empty;

        await _rateLimiter.WaitForSlotAsync("fetch", cancellationToken).ConfigureAwait(false);

        var ids = string.Join(",", idList);
        var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiPath}/fetch/{ids}?query={searchId}");

        // GET specific headers from browser
        request.Headers.Add("Referer", $"https://www.pathofexile.com/{TradeUrl}/{_config.League}/{searchId}");

        var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        _rateLimiter.UpdateFromHeaders(response.Headers);

        if (!response.IsSuccessStatusCode)
        {
            await HandleApiErrorAsync(response, "Fetch", cancellationToken).ConfigureAwait(false);
            return FetchResult.Failed;
        }

        // Buffer the full body before deserializing: ItemModConverter walks tokens (Skip), which
        // throws "Cannot skip tokens on partial JSON" if a streamed read hands it a value cut off
        // at a network-chunk boundary. Fetch bodies are small, so buffering costs nothing.
        var raw = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        FetchResponse? body;
        try
        {
            body = JsonSerializer.Deserialize<FetchResponse>(raw, FetchJsonOptions);
        }
        catch (JsonException ex)
        {
            Console.WriteLine($"[ERROR] Fetch response did not parse: {ex.Message}");
            return FetchResult.Failed;
        }

        // A 200 whose body doesn't deserialize to a result array is a failure, not "no items".
        return body?.Result is null
            ? FetchResult.Failed
            : FetchResult.FromItems(body.Result);
    }

    private static readonly JsonSerializerOptions FetchJsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Build the public trade search URL for a given search ID.
    /// </summary>
    public string GetSearchUrl(string searchId) =>
        $"https://www.pathofexile.com/{TradeUrl}/{_config.League}/{searchId}";

    private static async Task HandleApiErrorAsync(HttpResponseMessage response, string actionName, CancellationToken cancellationToken)
    {
        var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"[ERROR] {actionName} failed: {response.StatusCode} - {error}");

        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
                Console.WriteLine("\n[TROUBLESHOOTING] HTTP 401 (Unauthorized) detected.");
                Console.WriteLine("Your 'POESESSID' cookie is invalid or expired. To fix this:");
                Console.WriteLine("  1. Log into your account on the official pathofexile.com website in a browser.");
                Console.WriteLine("  2. Open Developer Tools (F12) -> Application/Storage tab -> Cookies.");
                Console.WriteLine("  3. Find the cookie named 'POESESSID' and copy its Value.");
                Console.WriteLine("  4. Paste this value into the 'sessionId' field in 'appsettings.json'.\n");
                break;
            case HttpStatusCode.Forbidden:
                Console.WriteLine("\n[TROUBLESHOOTING] HTTP 403 (Forbidden) detected.");
                Console.WriteLine("The request was blocked by Cloudflare. To fix this:");
                Console.WriteLine("  1. Ensure that the 'userAgent' string in 'appsettings.json' matches your browser's exact User-Agent header.");
                Console.WriteLine("  2. Verify that your 'cf_clearance' cookie is copied accurately and has not expired.");
                Console.WriteLine("  3. If issues persist, refresh your browser tab on the official Path of Exile Trade site to renew the clearance cookie.\n");
                break;
            case HttpStatusCode.BadRequest:
                Console.WriteLine("\n[TROUBLESHOOTING] HTTP 400 (Bad Request) detected.");
                Console.WriteLine("This usually means the search query was rejected. Common causes:");
                Console.WriteLine("  - The league name specified in 'appsettings.json' is incorrect (case-sensitive) or has ended.");
                Console.WriteLine("  - The search query exceeded the maximum allowed number of stat filters (lower 'maxFiltersPerSearch' in 'appsettings.json' if so).");
                Console.WriteLine("  - The API structure has changed or some stat pattern mapped to an invalid state.\n");
                break;
            case HttpStatusCode.TooManyRequests:
                Console.WriteLine("\n[TROUBLESHOOTING] HTTP 429 (Too Many Requests) detected.");
                Console.WriteLine("You have triggered the rate limit too many times. The tool's built-in RateLimiter");
                Console.WriteLine("will attempt to recover, but you should pause operations to let your IP address cool down.\n");
                break;
        }
    }

    public async Task<bool> DownloadStatsFileAsync(
        GameVersion version,
        string outputPath,
        CancellationToken cancellationToken = default)
    {
        var url = version switch
        {
            GameVersion.Poe1 => "api/trade/data/stats",
            GameVersion.Poe2 => "api/trade2/data/stats",
            _ => throw new ArgumentOutOfRangeException(nameof(version))
        };

        Console.WriteLine($"[INFO] Requesting trade stats data for {version} from PoE website...");

        try
        {
            // Respect the API rate limit for this endpoint too, rather than firing unthrottled.
            await _rateLimiter.WaitForSlotAsync(null, cancellationToken).ConfigureAwait(false);
            var response = await _client.GetAsync(url, cancellationToken).ConfigureAwait(false);
            _rateLimiter.UpdateFromHeaders(response.Headers);
            if (!response.IsSuccessStatusCode)
            {
                await HandleApiErrorAsync(response, $"Download stats ({version})", cancellationToken).ConfigureAwait(false);
                return false;
            }

            var content = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (string.IsNullOrWhiteSpace(content) || (!content.TrimStart().StartsWith('[') && !content.TrimStart().StartsWith('{')))
            {
                Console.WriteLine($"[ERROR] Received invalid stats data from API (HTML or empty string). Verification failed.");
                return false;
            }

            await File.WriteAllTextAsync(outputPath, content, cancellationToken).ConfigureAwait(false);
            Console.WriteLine($"[SUCCESS] Saved {version} stats to {outputPath} ({content.Length:N0} bytes)");
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] Failed to download stats for {version}: {ex.Message}");
            return false;
        }
    }

    public void Dispose() => _client.Dispose();
}

