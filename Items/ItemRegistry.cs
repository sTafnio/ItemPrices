namespace ItemPrices.Items;

/// <summary>
/// Unified registry facade for accessing item configurations from both PoE1 and PoE2.
/// </summary>
public static class ItemRegistry
{
    /// <summary>
    /// Get all item configurations for a specific game version.
    /// </summary>
    public static ItemSearchConfig[] GetAll(GameVersion version) => version switch
    {
        GameVersion.Poe1 => PoE1ItemRegistry.GetAll(),
        GameVersion.Poe2 => PoE2ItemRegistry.GetAll(),
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown game version")
    };

    /// <summary>
    /// Get all item configurations from all game versions.
    /// </summary>
    public static ItemSearchConfig[] GetAll() =>
        [.. PoE1ItemRegistry.GetAll(), .. PoE2ItemRegistry.GetAll()];
}
