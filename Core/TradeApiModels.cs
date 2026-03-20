namespace ItemPrices.Core;

/// <summary>
/// API response models for the PoE Trade API.
/// </summary>
public sealed record SearchResponse(
    string? Id,
    List<string>? Result,
    int Total
);

public sealed record FetchResponse(
    ResultItem[]? Result
);

public sealed record ResultItem(
    string Id,
    ItemData Item,
    ListingData Listing
);

public sealed record ItemData(
    string? Name,
    string? TypeLine,
    string[]? ExplicitMods,
    bool Verified
);

public sealed record ListingData(
    PriceData? Price,
    string? Whisper
);

public sealed record PriceData(
    string Currency,
    decimal Amount
);
