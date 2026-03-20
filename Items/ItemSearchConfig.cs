using ItemPrices.QueryBuilder;

namespace ItemPrices.Items;

public enum GameVersion { Poe1, Poe2 }

/// <summary>
/// A single stat pattern with optional min/max/option enumeration.
/// </summary>
public sealed record StatPattern
{
    /// <summary>Text pattern to resolve to a stat ID at runtime.</summary>
    public required string Text { get; init; }

    /// <summary>Minimum value for the stat filter.</summary>
    public decimal? Min { get; init; }

    /// <summary>Maximum value for the stat filter.</summary>
    public decimal? Max { get; init; }

    /// <summary>
    /// If true, this pattern resolves to a stat with multiple options,
    /// and each option will be priced separately.
    /// </summary>
    public bool EnumerateOptions { get; init; }
}

/// <summary>
/// Declarative configuration for item searches.
/// Define patterns and constraints directly - no factory methods needed.
/// </summary>
public sealed record ItemSearchConfig
{
    public required string Name { get; init; }
    public required StatPattern[] Patterns { get; init; }
    public ItemConstraints Constraints { get; init; } = ItemConstraints.None;
    public GameVersion Version { get; init; } = GameVersion.Poe1;
}

/// <summary>
/// A filter entry for the combined search query.
/// </summary>
public sealed record SearchFilter(string StatId, int? OptionId, string OptionName);
