using ItemPrices.Items;

namespace ItemPrices.Core;

/// <summary>
/// Interface for the PoE Trade API client.
/// </summary>
public interface IPoEApiClient : IDisposable
{
    GameVersion CurrentVersion { get; }

    void SetGameVersion(GameVersion version);

    Task<(string? SearchId, List<string> ItemIds)> SearchAsync(
        string queryJson,
        CancellationToken cancellationToken = default);

    Task<FetchResult> FetchItemsAsync(
        IEnumerable<string> itemIds,
        string searchId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Trade site URL for a search ID. Search IDs are the encoded query (<see cref="TradeSearchId"/>),
    /// so this works for a server-returned ID and for one built locally without a search request.
    /// </summary>
    string GetSearchUrl(string searchId);

    Task<bool> DownloadStatsFileAsync(
        GameVersion version,
        string outputPath,
        CancellationToken cancellationToken = default);
}
