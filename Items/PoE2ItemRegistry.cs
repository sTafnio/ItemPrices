using ItemPrices.QueryBuilder;

namespace ItemPrices.Items;

/// <summary>
/// Registry of Path of Exile 2 item search configurations.
/// Uses text patterns (not stat IDs) - they're resolved at runtime from stats.json.
/// </summary>
public static class PoE2ItemRegistry
{
    public static ItemSearchConfig[] GetAll() =>
    [
        new ItemSearchConfig
        {
            Name = "Controlled Metamorphosis",
            Patterns = ControlledMetamorphosisPatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted,
            Version = GameVersion.Poe2
        },
    ];

    private static readonly string[] ControlledMetamorphosisPatterns =
    [
        "Only affects Passives in Very Small Ring",
        "Only affects Passives in Small Ring",
        "Only affects Passives in Medium-Small Ring",
        "Only affects Passives in Medium Ring",
        "Only affects Passives in Medium-Large Ring",
        "Only affects Passives in Large Ring",
        "Only affects Passives in Very Large Ring",
        "Only affects Passives in Massive Ring",
    ];
}
