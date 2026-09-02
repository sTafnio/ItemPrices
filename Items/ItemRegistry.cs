namespace ItemPrices.Items;

/// <summary>
/// Unified registry facade for accessing item configurations from both PoE1 and PoE2.
/// </summary>
public static class ItemRegistry
{
    /// <summary>
    /// Get all item configurations for a specific game version (loaded from Data/{version}/*.json).
    /// </summary>
    public static ItemSearchConfig[] GetAll(GameVersion version) => version switch
    {
        GameVersion.Poe1 or GameVersion.Poe2 => JsonItemRegistry.Load(version),
        _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Unknown game version")
    };

    /// <summary>
    /// Get all item configurations from all game versions.
    /// </summary>
    public static ItemSearchConfig[] GetAll() =>
        [.. JsonItemRegistry.Load(GameVersion.Poe1), .. JsonItemRegistry.Load(GameVersion.Poe2)];
}
