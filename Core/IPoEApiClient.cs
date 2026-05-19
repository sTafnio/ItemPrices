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

    Task<FetchResponse?> FetchItemsAsync(
        IEnumerable<string> itemIds,
        string searchId,
        CancellationToken cancellationToken = default);

    string GetSearchUrl(string searchId);

    Task<bool> DownloadStatsFileAsync(
        GameVersion version,
        string outputPath,
        CancellationToken cancellationToken = default);
}
