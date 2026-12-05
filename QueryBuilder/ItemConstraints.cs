namespace ItemPrices.QueryBuilder;

/// <summary>
/// Rarity filter options for item searches.
/// </summary>
public enum Rarity
{
    Any,
    Normal,
    Magic,
    Rare,
    Unique,
    NonUnique
}

/// <summary>
/// Item-level constraints for filtering trade searches.
/// Simplified to only essential filters.
/// </summary>
public sealed record ItemConstraints
{
    /// <summary>Filter by rarity.</summary>
    public Rarity Rarity { get; init; } = Rarity.Any;

    /// <summary>Filter by corrupted state. null = any, true = corrupted only, false = uncorrupted only.</summary>
    public bool? Corrupted { get; init; }

    /// <summary>Filter by Foulborn/mutated state (misc_filters.mutated). null = any, true = foulborn only, false = clean only.</summary>
    public bool? Mutated { get; init; }

    /// <summary>
    /// Exact unique name (query.name), e.g. "Split Personality". Needed when an item's mods are generic
    /// stats other items roll too (Split Personality's "+5 to maximum Life"), so stat filters alone
    /// don't identify it. Part of the record's equality, so combined URLs never mix named and unnamed configs.
    /// </summary>
    public string? Name { get; init; }

    /// <summary>Exact base type (query.type), e.g. "Crimson Jewel".</summary>
    public string? Type { get; init; }

    // --- Static Factory Methods ---
    public static ItemConstraints None => new();

    public static ItemConstraints UniqueUncorrupted => new()
    {
        Rarity = Rarity.Unique,
        Corrupted = false
    };

    public static ItemConstraints UniqueAny => new()
    {
        Rarity = Rarity.Unique
    };
}
