using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;
using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Tests the Foulborn "double check" price verification: <see cref="SearchService.VerifyCheapestAsync"/>
/// picks the cheapest priced, convertible listing and reports it in divine, using a fake trade client.
/// </summary>
public class VerifyCheapestTests
{
    // chaos = 1, divine = 100 chaos: a 250-chaos listing is 2.5 div.
    private static CurrencyRates Rates() =>
        new(new Dictionary<string, decimal> { ["chaos"] = 1m, ["divine"] = 100m });

    private static ResultItem Item(string id, decimal? amount, string currency = "chaos") =>
        new(
            Id: id,
            Item: new ItemData(Name: "The Three Dragons", TypeLine: "Golden Mask", ExplicitMods: null, Verified: true),
            Listing: new ListingData(
                Price: amount is { } a ? new PriceData(currency, a) : null,
                Whisper: null));

    private static SearchService Service(FakeApi api) => new(api, new TradeStatsService());

    [Fact]
    public async Task Returns_cheapest_priced_listing_in_divine()
    {
        // First listing is offer-only (no price) and must be skipped; the second is 250c = 2.5 div.
        var api = new FakeApi("s1", ["a", "b"], FetchResult.FromItems([Item("a", null), Item("b", 250m)]));

        var result = await Service(api).VerifyCheapestAsync(new TradeQuery(), Rates());

        Assert.NotNull(result);
        Assert.Equal(2.5m, result!.DivinePrice);
        Assert.Equal(2, result.ListingCount);
        Assert.Equal("https://trade/s1", result.SearchUrl);
    }

    [Fact]
    public async Task Returns_null_when_search_finds_nothing()
    {
        var api = new FakeApi("s1", [], FetchResult.Empty);

        var result = await Service(api).VerifyCheapestAsync(new TradeQuery(), Rates());

        Assert.Null(result);
    }

    [Fact]
    public async Task Returns_null_when_no_listing_is_priced()
    {
        var api = new FakeApi("s1", ["a"], FetchResult.FromItems([Item("a", null)]));

        var result = await Service(api).VerifyCheapestAsync(new TradeQuery(), Rates());

        Assert.Null(result);
    }

    [Fact]
    public async Task Skips_unknown_currency_and_takes_next_convertible_listing()
    {
        // Cheapest listing is in a currency we have no rate for; fall through to the next one.
        var api = new FakeApi("s1", ["a", "b"],
            FetchResult.FromItems([Item("a", 5m, "mirror"), Item("b", 300m, "chaos")]));

        var result = await Service(api).VerifyCheapestAsync(new TradeQuery(), Rates());

        Assert.NotNull(result);
        Assert.Equal(3m, result!.DivinePrice);
    }

    private sealed class FakeApi(string? searchId, List<string> itemIds, FetchResult fetch) : IPoEApiClient
    {
        public GameVersion CurrentVersion => GameVersion.Poe1;
        public void SetGameVersion(GameVersion version) { }

        public Task<(string? SearchId, List<string> ItemIds)> SearchAsync(string queryJson, CancellationToken ct = default) =>
            Task.FromResult((searchId, itemIds));

        public Task<FetchResult> FetchItemsAsync(IEnumerable<string> ids, string searchId, CancellationToken ct = default) =>
            Task.FromResult(fetch);

        public string GetSearchUrl(string id) => $"https://trade/{id}";

        public Task<bool> DownloadStatsFileAsync(GameVersion version, string outputPath, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public void Dispose() { }
    }
}
