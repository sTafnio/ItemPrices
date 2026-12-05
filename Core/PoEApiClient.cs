using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ItemPrices.Items;

namespace ItemPrices.Core;

/// <summary>What <see cref="PoEApiClient.CheckLoginAsync"/> found.</summary>
public enum LoginState
{
    LoggedIn,
    /// <summary>The site answered but treats the cookies as anonymous: POESESSID expired or logged out.</summary>
    Anonymous,
    /// <summary>No answer to judge by (Cloudflare block, network error, ...).</summary>
    Unknown
}

public sealed class PoEApiClient : IPoEApiClient
{
    private readonly HttpClient _client;
    private readonly RateLimiter _rateLimiter;
    private PoEApiConfig _config;
    private readonly bool _tunneled;
    public GameVersion CurrentVersion { get; private set; } = GameVersion.Poe1;

    /// <param name="proxy">The WireGuard tunnel's SOCKS5 proxy, or null to connect directly.</param>
    public PoEApiClient(PoEApiConfig config, IWebProxy? proxy = null)
    {
        _config = config;
        _rateLimiter = new RateLimiter();
        _tunneled = proxy is not null;

        var handler = new SocketsHttpHandler
        {
            // With a proxy, ConnectCallback only connects to it (loopback); the target's DNS resolves
            // at the far end of the tunnel.
            Proxy = proxy,
            UseProxy = true,
            AutomaticDecompression = System.Net.DecompressionMethods.All,
            ConnectCallback = Ipv4Connect.CallbackAsync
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

        SetIdentityHeaders(config);
    }

    /// <summary>
    /// Switch to new settings from the settings menu (league, cookies, user agent) without a restart.
    /// Call it between requests only: HttpClient's default headers must not change while one is in flight.
    /// </summary>
    public void ApplyConfig(PoEApiConfig config)
    {
        _config = config;
        SetIdentityHeaders(config);
    }

    private void SetIdentityHeaders(PoEApiConfig config)
    {
        var headers = _client.DefaultRequestHeaders;
        headers.Remove("Cookie");
        headers.Remove("User-Agent");
        // Without validation: a pasted value .NET's header parser dislikes must not crash the app.
        // The server decides whether it's valid.
        headers.TryAddWithoutValidation("Cookie", $"POESESSID={config.SessionId}; cf_clearance={config.CfClearance}");
        headers.TryAddWithoutValidation("User-Agent", config.UserAgent);
    }

    /// <summary>
    /// Whether the trade site sees the configured cookies as a logged-in account. It costs one search
    /// request: a minimal search in Standard (permanent, so this works between leagues). The server
    /// applies Account rate-limit rules only to logged-in requests; anonymous ones get Ip rules only.
    /// Verified 2026-11-11: a logged-in search returns "Account,Ip". The session is per site account,
    /// so this answers for PoE2 too.
    /// </summary>
    public async Task<(LoginState State, string Detail)> CheckLoginAsync(CancellationToken cancellationToken = default)
    {
        const string query = """{"query":{"status":{"option":"any"},"stats":[{"type":"and","filters":[]}]},"sort":{"price":"asc"}}""";

        try
        {
            await _rateLimiter.WaitForSlotAsync("search", cancellationToken).ConfigureAwait(false);
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/trade/search/Standard")
            {
                Content = new StringContent(query, Encoding.UTF8, "application/json")
            };
            request.Headers.Add("Origin", "https://www.pathofexile.com");
            request.Headers.Add("Referer", "https://www.pathofexile.com/trade/search/Standard");

            using var response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            _rateLimiter.UpdateFromHeaders(response.Headers);

            if (!response.IsSuccessStatusCode)
            {
                var why = response.StatusCode == HttpStatusCode.Forbidden
                    ? "blocked by Cloudflare: cf_clearance and User-Agent must come from the same browser"
                    : $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
                return (LoginState.Unknown, why);
            }

            var rules = response.Headers.TryGetValues("X-Rate-Limit-Rules", out var values) ? string.Join(",", values) : "";
            return rules.Contains("Account", StringComparison.OrdinalIgnoreCase)
                ? (LoginState.LoggedIn, rules)
                : (LoginState.Anonymous, rules.Length > 0 ? rules : "no rate-limit rules");
        }
        catch (HttpRequestException ex)
        {
            return (LoginState.Unknown, ex.Message);
        }
    }

    /// <summary>
    /// Active leagues for a game, as the trade site lists them, in the site's order (temporary leagues
    /// first). PoE1 is limited to the PC realm. Null if the request failed (the error is printed).
    /// </summary>
    public async Task<List<string>?> GetLeaguesAsync(GameVersion version, CancellationToken cancellationToken = default)
    {
        var (path, realm) = version == GameVersion.Poe2
            ? ("api/trade2/data/leagues", "poe2")
            : ("api/trade/data/leagues", "pc");

        try
        {
            await _rateLimiter.WaitForSlotAsync(null, cancellationToken).ConfigureAwait(false);
            using var response = await _client.GetAsync(path, cancellationToken).ConfigureAwait(false);
            _rateLimiter.UpdateFromHeaders(response.Headers);
            if (!response.IsSuccessStatusCode)
            {
                await HandleApiErrorAsync(response, "League list", cancellationToken).ConfigureAwait(false);
                return null;
            }

            var body = await response.Content.ReadFromJsonAsync<LeaguesResponse>(cancellationToken).ConfigureAwait(false);
            return body?.Result?
                .Where(l => l.Realm == realm && !string.IsNullOrWhiteSpace(l.Id))
                .Select(l => l.Id!)
                .Distinct()
                .ToList();
        }
        catch (Exception ex) when ((ex is HttpRequestException or TaskCanceledException or JsonException) && !cancellationToken.IsCancellationRequested)
        {
            Console.WriteLine($"[ERROR] League list failed: {ex.Message}");
            return null;
        }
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
    /// League for the current game version. PoE1 and PoE2 leagues run concurrently under
    /// different names, so the config carries one per game.
    /// </summary>
    private string League => _config.LeagueFor(CurrentVersion);

    /// <summary>
    /// League name as a URL path segment. PoE2 league names contain spaces ("Runes of Aldur"),
    /// which must be percent-encoded in request paths, in the Referer, and in the trade URLs we
    /// print for the user (a raw space breaks the link at the first word).
    /// </summary>
    private string EscapedLeague => Uri.EscapeDataString(League);

    /// <summary>
    /// Get the league path segment based on the current game version.
    /// PoE2 uses "poe2/{League}" in the API path.
    /// </summary>
    private string LeaguePath => CurrentVersion switch
    {
        GameVersion.Poe2 => $"poe2/{EscapedLeague}",
        _ => EscapedLeague
    };

    /// <summary>
    /// Realm marker the official PoE2 trade site appends to fetch requests (PoE1 sends none on PC).
    /// </summary>
    private string RealmQuery => CurrentVersion == GameVersion.Poe2 ? "&realm=poe2" : string.Empty;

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
        request.Headers.Add("Referer", $"https://www.pathofexile.com/{TradeUrl}/{EscapedLeague}");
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
        var request = new HttpRequestMessage(HttpMethod.Get, $"{ApiPath}/fetch/{ids}?query={searchId}{RealmQuery}");

        // GET specific headers from browser
        request.Headers.Add("Referer", $"https://www.pathofexile.com/{TradeUrl}/{EscapedLeague}/{searchId}");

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
    /// Build the public trade search URL for a given search ID: either the <c>id</c> a search
    /// returned, or one encoded locally with <see cref="TradeSearchId"/> (they're the same thing).
    /// </summary>
    public string GetSearchUrl(string searchId) =>
        $"https://www.pathofexile.com/{TradeUrl}/{EscapedLeague}/{searchId}";

    private async Task HandleApiErrorAsync(HttpResponseMessage response, string actionName, CancellationToken cancellationToken)
    {
        var error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        Console.WriteLine($"[ERROR] {actionName} failed: {response.StatusCode} - {error}");

        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
                Console.WriteLine("\n[TROUBLESHOOTING] HTTP 401 (Unauthorized) detected.");
                Console.WriteLine("Your 'POESESSID' cookie is invalid or expired. To fix this:");
                Console.WriteLine("  1. Log into the account this tool uses on pathofexile.com in a browser.");
                Console.WriteLine("  2. Open Developer Tools (F12) -> Application/Storage tab -> Cookies.");
                Console.WriteLine("  3. Find the cookie named 'POESESSID' and copy its Value.");
                Console.WriteLine("  4. Main menu 5 (Settings) -> 3, and paste it. Settings checks the login right away.\n");
                break;
            case HttpStatusCode.Forbidden:
                Console.WriteLine("\n[TROUBLESHOOTING] HTTP 403 (Forbidden) detected.");
                Console.WriteLine("The request was blocked by Cloudflare. To fix this:");
                Console.WriteLine("  1. Ensure that the 'userAgent' string in 'appsettings.json' matches your browser's exact User-Agent header.");
                Console.WriteLine("  2. Verify that your 'cf_clearance' cookie is copied accurately and has not expired.");
                Console.WriteLine("  3. If issues persist, refresh your browser tab on the official Path of Exile Trade site to renew the clearance cookie.");
                if (_tunneled)
                {
                    Console.WriteLine("  4. The WireGuard tunnel is on. Cloudflare usually ties cf_clearance to the IP that earned it, so take");
                    Console.WriteLine("     it from a browser that exits through the same VPN server (the exit IP is shown at the main menu).");
                }
                Console.WriteLine();
                break;
            case HttpStatusCode.BadRequest when error.Contains("Logging in will increase this limit", StringComparison.OrdinalIgnoreCase):
                // Only anonymous requests get this message: the session cookie isn't recognized. Lowering
                // maxFiltersPerSearch would hide the real problem (150 is right when logged in).
                Console.WriteLine("\n[TROUBLESHOOTING] The trade site treated this request as NOT logged in, and anonymous");
                Console.WriteLine("searches get a lower filter limit. The POESESSID in appsettings.json has expired or been logged out.");
                Console.WriteLine("Fix: log into the account this tool uses, then main menu 5 (Settings) -> 3 and paste its");
                Console.WriteLine("POESESSID. Settings checks the login right away. Don't lower 'maxFiltersPerSearch'.\n");
                break;
            case HttpStatusCode.BadRequest when error.Contains("Invalid query", StringComparison.OrdinalIgnoreCase):
                Console.WriteLine($"\n[TROUBLESHOOTING] 'Invalid query' on every search usually means the league '{League}' has ended.");
                Console.WriteLine("Pick a current one in main menu 5 (Settings).\n");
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

