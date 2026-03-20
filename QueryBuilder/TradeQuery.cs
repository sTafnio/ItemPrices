using System.Collections.Immutable;

namespace ItemPrices.QueryBuilder;

/// <summary>
/// Immutable representation of a PoE trade search query.
/// </summary>
public sealed record TradeQuery
{
    /// <summary>
    /// Online status filter: "online", "any", or "securable" (online + AFK).
    /// </summary>
    public string Status { get; init; } = "securable";

    /// <summary>
    /// Stat filters to search for. These are OR'd together in a "count" group with min=1.
    /// </summary>
    public ImmutableList<StatFilter> StatFilters { get; init; } = [];

    /// <summary>
    /// Item-level constraints (corrupted, sockets, rarity, etc.).
    /// </summary>
    public ItemConstraints Constraints { get; init; } = ItemConstraints.None;

    /// <summary>
    /// Field to sort by (e.g., "price").
    /// </summary>
    public string SortField { get; init; } = "price";

    /// <summary>
    /// Sort order: "asc" or "desc".
    /// </summary>
    public string SortOrder { get; init; } = "asc";

    /// <summary>
    /// Stat filter group type: "and", "count", "if", "not", "weighted".
    /// Default is "count" with min=1 for OR-style matching.
    /// </summary>
    public string StatGroupType { get; init; } = "count";

    /// <summary>
    /// Minimum matches required when using "count" group type.
    /// </summary>
    public int StatGroupMinCount { get; init; } = 1;

    /// <summary>
    /// The game version this query is for.
    /// </summary>
    public Items.GameVersion Version { get; init; } = Items.GameVersion.Poe1;
}
