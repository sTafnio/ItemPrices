namespace ItemPrices.QueryBuilder;

/// <summary>
/// Represents a single stat filter in a trade query.
/// </summary>
public sealed record StatFilter(
    /// <summary>The stat ID from PoE trade stats (e.g., "explicit.stat_123").</summary>
    string StatId,

    /// <summary>Option ID for stats with options (e.g., Forbidden Jewel allocates).</summary>
    int? OptionId = null,

    /// <summary>Minimum value for numeric stats.</summary>
    decimal? Min = null,

    /// <summary>Maximum value for numeric stats.</summary>
    decimal? Max = null
)
{
    /// <summary>
    /// Create a filter for a stat with an option selection.
    /// </summary>
    public static StatFilter WithOption(string statId, int optionId) =>
        new(statId, optionId);

    /// <summary>
    /// Create a filter for a simple stat match (no value/option).
    /// </summary>
    public static StatFilter Simple(string statId) =>
        new(statId);

    /// <summary>
    /// Create a filter for a stat with a minimum value.
    /// </summary>
    public static StatFilter WithMin(string statId, decimal min) =>
        new(statId, Min: min);

    /// <summary>
    /// Create a filter for a stat with a value range.
    /// </summary>
    public static StatFilter WithRange(string statId, decimal min, decimal max) =>
        new(statId, Min: min, Max: max);
}
