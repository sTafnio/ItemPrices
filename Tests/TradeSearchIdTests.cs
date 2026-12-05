using System.Text.Json;
using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Trade search IDs are the search's query object, gzipped and base64url-encoded (site change,
/// 2026-11-11). Combined search URLs are built locally from that, so the encoding must match the site's.
/// </summary>
public class TradeSearchIdTests
{
    private const string MinimalQuery = "{\"status\":{\"option\":\"any\"},\"stats\":[{\"type\":\"and\",\"filters\":[]}]}";

    [Theory]
    // Built by the site's own stateUrl() in the browser (gzip OS byte 10)...
    [InlineData("H4sIAAAAAAAACqtWKi5JLCktVrKqVsovKMnMz1OyUkrMq1Sq1QHLFCtZRVcrlVQWpILFU5R0lNIyc0pSi0ASsbWxtQADy6BQQQAAAA")]
    // ...and returned as "id" by POST /api/trade/search for the same query (OS byte 3).
    [InlineData("H4sIAAAAAAAAA6tWKi5JLCktVrKqVsovKMnMz1OyUkrMq1Sq1QHLACWiq5VKKgtSweIpSjpKaZk5JalFIInY2thaAAPLoFBBAAAA")]
    public void Decodes_ids_captured_from_the_live_site(string siteId)
    {
        Assert.Equal(MinimalQuery, TradeSearchId.Decode(siteId));
    }

    [Fact]
    public void Encodes_only_the_query_object_not_sort()
    {
        var request = TradeQuerySerializer.ToJson(TradeQueryBuilder
            .FromConstraints(ItemConstraints.UniqueUncorrupted)
            .WithStatFilter(StatFilter.Simple("explicit.stat_1190333629|38999"))
            .Build());

        var decoded = TradeSearchId.Decode(TradeSearchId.FromRequestJson(request));

        using var doc = JsonDocument.Parse(request);
        Assert.Equal(doc.RootElement.GetProperty("query").GetRawText(), decoded);
        Assert.DoesNotContain("sort", decoded);
    }

    [Fact]
    public void Bare_query_object_is_encoded_as_is()
    {
        Assert.Equal(MinimalQuery, TradeSearchId.Decode(TradeSearchId.FromRequestJson(MinimalQuery)));
    }

    [Fact]
    public void Ids_are_url_safe_without_padding_and_round_trip_non_ascii()
    {
        // 150 filters is the real chunk size; long enough that plain base64 would emit '+' and '/'.
        var filters = Enumerable.Range(0, 150).Select(i => StatFilter.Simple($"explicit.stat_1190333629|{i * 397}"));
        var request = TradeQuerySerializer.ToJson(TradeQueryBuilder
            .FromConstraints(ItemConstraints.UniqueAny)
            .WithName("Mjölner")
            .WithStatFilters(filters)
            .Build());

        var id = TradeSearchId.FromRequestJson(request);

        Assert.Matches("^[A-Za-z0-9_-]+$", id);
        using var doc = JsonDocument.Parse(TradeSearchId.Decode(id));
        Assert.Equal("Mjölner", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal(150, doc.RootElement.GetProperty("stats")[0].GetProperty("filters").GetArrayLength());
    }

    [Fact]
    public void Combined_urls_are_built_locally_one_per_chunk_without_searching()
    {
        var api = new NoSearchApi();
        var service = new SearchService(api, new TradeStatsService());
        var filters = Enumerable.Range(0, 5)
            .Select(i => new SearchFilter($"explicit.stat_{i}", null, $"mod {i}"))
            .ToList();

        var urls = service.BuildCombinedSearchUrls(filters, ItemConstraints.UniqueAny, maxFiltersPerSearch: 2);

        Assert.Equal(3, urls.Count);
        var chunkSizes = urls.Select(u =>
        {
            using var doc = JsonDocument.Parse(TradeSearchId.Decode(u["https://trade/".Length..]));
            return doc.RootElement.GetProperty("stats")[0].GetProperty("filters").GetArrayLength();
        });
        Assert.Equal([2, 2, 1], chunkSizes);
    }

    [Fact]
    public void Real_client_url_carries_the_encoded_query_under_the_league()
    {
        using var api = new PoEApiClient(new PoEApiConfig("sid", "cf", "UnitTest/1.0", "Standard", 150, "Runes of Aldur"));
        var id = TradeSearchId.FromRequestJson(MinimalQuery);

        Assert.Equal($"https://www.pathofexile.com/trade/search/Standard/{id}", api.GetSearchUrl(id));
        api.SetGameVersion(GameVersion.Poe2);
        Assert.Equal($"https://www.pathofexile.com/trade2/search/poe2/Runes%20of%20Aldur/{id}", api.GetSearchUrl(id));
    }

    /// <summary>Fails the test if anything tries to spend a search or fetch request.</summary>
    private sealed class NoSearchApi : IPoEApiClient
    {
        public GameVersion CurrentVersion => GameVersion.Poe1;
        public void SetGameVersion(GameVersion version) { }

        public Task<(string? SearchId, List<string> ItemIds)> SearchAsync(string queryJson, CancellationToken ct = default) =>
            throw new InvalidOperationException("Combined URLs must not spend a search request.");

        public Task<FetchResult> FetchItemsAsync(IEnumerable<string> ids, string searchId, CancellationToken ct = default) =>
            throw new InvalidOperationException("Combined URLs must not fetch.");

        public string GetSearchUrl(string id) => $"https://trade/{id}";

        public Task<bool> DownloadStatsFileAsync(GameVersion version, string outputPath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }
}
