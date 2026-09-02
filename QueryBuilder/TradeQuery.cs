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

    /// <summary>Optional exact unique name to match (query.name), e.g. "The Three Dragons".</summary>
    public string? Name { get; init; }

    /// <summary>Optional exact base type to match (query.type), e.g. "Golden Mask".</summary>
    public string? Type { get; init; }

    /// <summary>
    /// Field to sort by (e.g., "price").
    /// </summary>
    public string SortField { get; init; } = "price";

    /// <summary>
    /// Sort order: "asc" or "desc".
    /// </summary>
    public string SortOrder { get; init; } = "asc";

    /// <summary>
    /// Stat filter group type for the primary group built from <see cref="StatFilters"/>:
    /// "and", "count", "if", "not", "weighted". Default is "count" with min=1 for OR-style matching.
    /// </summary>
    public string StatGroupType { get; init; } = "count";

    /// <summary>
    /// Minimum matches required when using "count" group type.
    /// </summary>
    public int StatGroupMinCount { get; init; } = 1;

    /// <summary>
    /// Additional stat groups emitted alongside the primary one, e.g. a "not" group that excludes
    /// other mods when isolating a specific Foulborn variant. Empty for ordinary single-group queries.
    /// </summary>
    public ImmutableList<StatGroup> StatGroups { get; init; } = [];

    /// <summary>
    /// The game version this query is for.
    /// </summary>
    public Items.GameVersion Version { get; init; } = Items.GameVersion.Poe1;
}

/// <summary>
/// One stat-filter group in a trade query. Groups combine via the trade API's semantics:
/// "count" (at least <see cref="MinCount"/> present), "and" (all present), "not" (none present).
/// </summary>
public sealed record StatGroup
{
    public string Type { get; init; } = "count";

    /// <summary>Threshold for value-bearing group types ("count"/"weighted"); null (and ignored) otherwise.</summary>
    public int? MinCount { get; init; }

    public ImmutableList<StatFilter> Filters { get; init; } = [];

    /// <summary>A group the item must fully match (every filter present).</summary>
    public static StatGroup And(IEnumerable<StatFilter> filters) =>
        new() { Type = "and", Filters = filters.ToImmutableList() };

    /// <summary>A group the item must not match at all (no filter present).</summary>
    public static StatGroup Not(IEnumerable<StatFilter> filters) =>
        new() { Type = "not", Filters = filters.ToImmutableList() };
}
