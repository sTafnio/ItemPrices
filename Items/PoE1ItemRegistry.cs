using System.Text.Json;
using ItemPrices.QueryBuilder;

namespace ItemPrices.Items;

/// <summary>
/// Registry of Path of Exile 1 item search configurations.
/// Uses text patterns (not stat IDs) - they're resolved at runtime from stats.json.
/// </summary>
public static class PoE1ItemRegistry
{
    public static ItemSearchConfig[] GetAll() =>
    [
        new ItemSearchConfig
        {
            Name = "Forbidden Flesh",
            Patterns = [
                new StatPattern
                {
                    Text = "Allocates # if you have matching modifier on Forbidden Flame",
                    EnumerateOptions = true
                }
            ],
            Constraints = ItemConstraints.UniqueAny
        },
        new ItemSearchConfig
        {
            Name = "Forbidden Flame",
            Patterns = [
                new StatPattern
                {
                    Text = "Allocates # if you have matching modifier on Forbidden Flesh",
                    EnumerateOptions = true
                }
            ],
            Constraints = ItemConstraints.UniqueAny
        },
        new ItemSearchConfig
        {
            Name = "Impossible Escape",
            Patterns = [
                new StatPattern
                {
                    Text = "Passive Skills in Radius of # can be Allocated\nwithout being connected to your tree\nPassage",
                    EnumerateOptions = true
                }
            ],
            Constraints = ItemConstraints.UniqueAny
        },
        new ItemSearchConfig
        {
            Name = "Thread of Hope",
            Patterns = [
                new StatPattern
                {
                    Text = "Only affects Passives in # Ring",
                    EnumerateOptions = true
                }
            ],
            Constraints = ItemConstraints.UniqueAny
        },
        new ItemSearchConfig
        {
            Name = "Sublime Vision",
            Patterns = SublimeVisionPatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
        new ItemSearchConfig
        {
            Name = "Light of Meaning",
            Patterns = LightOfMeaningPatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueAny
        },
        new ItemSearchConfig
        {
            Name = "Watcher's Eye",
            Patterns = WatchersEyePatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
        new ItemSearchConfig
        {
            Name = "Bound By Destiny",
            Patterns = BoundByDestinyPatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
        new ItemSearchConfig
        {
            Name = "The Dark Monarch",
            Patterns = TheDarkMonarchPatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
        new ItemSearchConfig
        {
            Name = "Replica Dragonfang",
            Patterns = LoadPatternsFromFile("Data/PoE1/ReplicaDragonfang.json").Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
        new ItemSearchConfig
        {
            Name = "Megalomaniac",
            Patterns = LoadPatternsFromFile("Data/PoE1/Megalomaniac.json").Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueAny
        },
        new ItemSearchConfig
        {
            Name = "Balance of Terror",
            Patterns = BalanceOfTerrorPatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
        new ItemSearchConfig
        {
            Name = "Unseen Hue",
            Patterns = UnseenHuePatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
        new ItemSearchConfig
        {
            Name = "Shrine Belt",
            Patterns = ShrineBeltPatterns.Select(p => new StatPattern { Text = p }).ToArray(),
            Constraints = ItemConstraints.UniqueUncorrupted
        },
    ];

    private static string[] LoadPatternsFromFile(string relativePath)
    {
        var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, relativePath);
        if (!File.Exists(path))
        {
            Console.WriteLine($"[WARNING] External pattern file not found: {path}");
            return [];
        }

        try
        {
            var content = File.ReadAllText(path);
            return JsonSerializer.Deserialize<string[]>(content) ?? [];
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[ERROR] Failed to load patterns from {relativePath}: {ex.Message}");
            return [];
        }
    }

    private static readonly string[] SublimeVisionPatterns =
    [
        "Aura Skills other than Hatred are Disabled",
        "Aura Skills other than Clarity are Disabled",
        "Aura Skills other than Anger are Disabled",
        "Aura Skills other than Wrath are Disabled",
        "Aura Skills other than Determination are Disabled",
        "Aura Skills other than Vitality are Disabled",
        "Aura Skills other than Zealotry are Disabled",
        "Aura Skills other than Purity of Lightning are Disabled",
        "Aura Skills other than Malevolence are Disabled",
        "Aura Skills other than Precision are Disabled",
        "Aura Skills other than Purity of Elements are Disabled",
        "Aura Skills other than Pride are Disabled",
        "Aura Skills other than Purity of Fire are Disabled",
        "Aura Skills other than Grace are Disabled",
        "Aura Skills other than Purity of Ice are Disabled",
        "Aura Skills other than Haste are Disabled",
        "Aura Skills other than Discipline are Disabled",
    ];

    private static readonly string[] LightOfMeaningPatterns =
    [
        "Passive Skills in Radius also grant +# to maximum Life",
        "Passive Skills in Radius also grant +# to maximum Mana",
        "Passive Skills in Radius also grant #% increased Global Critical Strike Chance",
        "Passive Skills in Radius also grant +# to all Attributes",
        "Passive Skills in Radius also grant +#% to Chaos Resistance",
        "Passive Skills in Radius also grant #% increased Physical Damage",
        "Passive Skills in Radius also grant #% increased Fire Damage",
        "Passive Skills in Radius also grant #% increased Cold Damage",
        "Passive Skills in Radius also grant #% increased Lightning Damage",
        "Passive Skills in Radius also grant #% increased Chaos Damage",
        "Passive Skills in Radius also grant #% increased Armour",
        "Passive Skills in Radius also grant #% increased Evasion Rating",
        "Passive Skills in Radius also grant #% increased Energy Shield",
    ];

    private static readonly string[] WatchersEyePatterns =
    [
        "#% additional Physical Damage Reduction while affected by Determination",
        "+#% Chance to Block Attack Damage while affected by Determination",
        "Unaffected by Vulnerability while affected by Determination",
        "You take #% reduced Extra Damage from Critical Strikes while affected by Determination",
        "#% reduced Reflected Physical Damage taken while affected by Determination",
        "+# to Armour while affected by Determination",
        "+#% chance to Evade Attack Hits while affected by Grace",
        "+#% chance to Suppress Spell Damage while affected by Grace",
        "Unaffected by Enfeeble while affected by Grace",
        "#% increased Movement Speed while affected by Grace",
        "#% chance to Blind Enemies which Hit you while affected by Grace",
        "Regenerate #% of Energy Shield per Second while affected by Discipline",
        "+#% Chance to Block Spell Damage while affected by Discipline",
        "#% faster start of Energy Shield Recharge while affected by Discipline",
        "Gain # Energy Shield per Enemy Hit while affected by Discipline",
        "#% increased Energy Shield Recovery Rate while affected by Discipline",
        "Damage Penetrates #% Lightning Resistance while affected by Wrath",
        "#% of Lightning Damage is Leeched as Energy Shield while affected by Wrath",
        "Gain #% of Physical Damage as Extra Lightning Damage while affected by Wrath",
        "#% of Physical Damage Converted to Lightning Damage while affected by Wrath",
        "#% increased Lightning Damage while affected by Wrath",
        "#% increased Critical Strike Chance while affected by Wrath",
        "Damage Penetrates #% Fire Resistance while affected by Anger",
        "#% of Fire Damage Leeched as Life while affected by Anger",
        "Gain #% of Physical Damage as Extra Fire Damage while affected by Anger",
        "#% of Physical Damage Converted to Fire Damage while affected by Anger",
        "#% increased Fire Damage while affected by Anger",
        "+#% to Critical Strike Multiplier while affected by Anger",
        "Damage Penetrates #% Cold Resistance while affected by Hatred",
        "+#% to Critical Strike Chance while affected by Hatred",
        "Adds # to # Cold Damage while affected by Hatred",
        "#% of Physical Damage Converted to Cold Damage while affected by Hatred",
        "#% increased Cold Damage while affected by Hatred",
        "#% of Damage leeched as Life while affected by Vitality",
        "Regenerate #% of Life per second while affected by Vitality",
        "#% increased Life Recovery Rate while affected by Vitality",
        "Gain # Life per Enemy Hit while affected by Vitality",
        "#% increased Life Recovery from Flasks while affected by Vitality",
        "Non-Channelling Skills have +# to Total Mana Cost while affected by Clarity",
        "#% of Damage taken from Mana before Life while affected by Clarity",
        "#% chance to Recover 10% of Mana when you use a Skill while affected by Clarity",
        "Gain #% of Maximum Mana as Extra Maximum Energy Shield while affected by Clarity",
        "#% increased Mana Recovery Rate while affected by Clarity",
        "#% of Damage taken while affected by Clarity Recouped as Mana",
        "You gain Onslaught for # seconds on Kill while affected by Haste",
        "You have Phasing while affected by Haste",
        "Unaffected by Temporal Chains while affected by Haste",
        "Debuffs on you expire #% faster while affected by Haste",
        "#% increased Cooldown Recovery Rate of Movement Skills used while affected by Haste",
        "Immune to Ignite while affected by Purity of Fire",
        "Unaffected by Burning Ground while affected by Purity of Fire",
        "Unaffected by Flammability while affected by Purity of Fire",
        "#% of Cold and Lightning Damage taken as Fire Damage while affected by Purity of Fire",
        "Immune to Freeze while affected by Purity of Ice",
        "Unaffected by Chilled Ground while affected by Purity of Ice",
        "Unaffected by Frostbite while affected by Purity of Ice",
        "#% of Fire and Lightning Damage taken as Cold Damage while affected by Purity of Ice",
        "Immune to Shock while affected by Purity of Lightning",
        "Unaffected by Shocked Ground while affected by Purity of Lightning",
        "Unaffected by Conductivity while affected by Purity of Lightning",
        "#% of Fire and Cold Damage taken as Lightning Damage while\naffected by Purity of Lightning",
        "Unaffected by Elemental Weakness while affected by Purity of Elements",
        "#% reduced Reflected Elemental Damage taken while affected by Purity of Elements",
        "+#% to Chaos Resistance while affected by Purity of Elements",
        "+#% to all maximum Elemental Resistances while affected by Purity of Elements",
        "+#% to Critical Strike Multiplier while affected by Precision",
        "#% increased Attack Damage while affected by Precision",
        "Gain a Flask Charge when you deal a Critical Strike while affected by Precision",
        "#% increased Attack Speed while affected by Precision",
        "Cannot be Blinded while affected by Precision",
        "#% chance to deal Double Damage while using Pride",
        "Your Hits Intimidate Enemies for 4 seconds while you are using Pride",
        "#% increased Physical Damage while using Pride",
        "#% chance to Impale Enemies on Hit with Attacks while using Pride",
        "Impales you inflict last # additional Hits while using Pride",
        "#% increased Recovery rate of Life and Energy Shield while affected by Malevolence",
        "Unaffected by Poison while affected by Malevolence",
        "Unaffected by Bleeding while affected by Malevolence",
        "Damaging Ailments you inflict deal Damage #% faster while affected by Malevolence",
        "+#% to Damage over Time Multiplier while affected by Malevolence",
        "Critical Strikes Penetrate #% of Enemy Elemental Resistances while affected by Zealotry",
        "#% increased Cast Speed while affected by Zealotry",
        "Effects of Consecrated Ground you create while affected by Zealotry Linger for # seconds",
        "Consecrated Ground you create while affected by Zealotry causes enemies to take #% increased Damage",
        "Gain Arcane Surge for 4 seconds when you create Consecrated Ground while affected by Zealotry",
        "#% increased Maximum total Energy Shield Recovery per second from Leech while affected by Zealotry",
        "#% increased Critical Strike Chance against Enemies on Consecrated Ground while affected by Zealotry",
    ];

    private static readonly string[] BoundByDestinyPatterns =
    [
        "#% increased maximum Mana if 2 Shaper Items are Equipped",
        "#% increased Cooldown Recovery Rate if 2 Shaper Items are Equipped",
        "#% of Elemental Damage Leeched as Energy Shield if 2 Shaper Items are Equipped",
        "#% increased maximum Life if 2 Elder Items are Equipped",
        "Nearby Enemies are Unnerved if 2 Elder Items are Equipped",
        "#% of Physical Damage Leeched as Energy Shield if 2 Elder Items are Equipped",
        "Unaffected by Ignite if 2 Warlord Items are Equipped",
        "Nearby Enemies are Intimidated if 2 Warlord Items are Equipped",
        "#% increased Strength if 2 Warlord Items are Equipped",
        "Unaffected by Chill if 2 Redeemer Items are Equipped",
        "Nearby Enemies are Blinded if 2 Redeemer Items are Equipped",
        "#% increased Dexterity if 2 Redeemer Items are Equipped",
        "Unaffected by Shock if 2 Crusader Items are Equipped",
        "Consecrated Ground around you while stationary if 2 Crusader Items are Equipped",
        "#% increased Intelligence if 2 Crusader Items are Equipped",
        "Unaffected by Poison if 2 Hunter Items are Equipped",
        "Every 4 seconds, Regenerate #% of Life over one second if 2 Hunter Items are Equipped",
        "Projectiles Pierce # additional Targets if 2 Hunter Items are Equipped",

        "+#% to Spell Critical Strike Chance if 4 Shaper Items are Equipped",
        "+#% to maximum Chance to Block Spell Damage if 4 Shaper Items are Equipped",
        "Cannot take Reflected Elemental Damage if 4 Shaper Items are Equipped",
        "Attacks have +#% to Critical Strike Chance if 4 Elder Items are Equipped",
        "+#% to maximum Chance to Block Attack Damage if 4 Elder Items are Equipped",
        "Cannot take Reflected Physical Damage if 4 Elder Items are Equipped",
        "+#% to maximum Fire Resistance if 4 Warlord Items are Equipped",
        "#% of Physical Damage taken as Fire Damage if 4 Warlord Items are Equipped",
        "Gain # Endurance Charge every second if you've been Hit Recently and\n4 Warlord Items are Equipped",
        "+#% to maximum Cold Resistance if 4 Redeemer Items are Equipped",
        "#% of Physical Damage taken as Cold Damage if 4 Redeemer Items are Equipped",
        "#% chance to gain a Frenzy Charge on Hit if 4 Redeemer Items are Equipped",
        "+#% to maximum Lightning Resistance if 4 Crusader Items are Equipped",
        "#% of Physical Damage taken as Lightning Damage if 4 Crusader Items are Equipped",
        "#% chance to gain a Power Charge on Hit if 4 Crusader Items are Equipped",
        "+#% to maximum Chaos Resistance if 4 Hunter Items are Equipped",
        "#% of Elemental Damage taken as Chaos Damage if 4 Hunter Items are Equipped",
        "#% increased Movement Speed if 4 Hunter Items are Equipped",

        "+# to Level of all non-Exceptional Support Gems if 6 Shaper Items are Equipped",
        "Gain #% of Physical Damage as Extra Damage of each Element if\n6 Shaper Items are Equipped",
        "+#% to all maximum Elemental Resistances if 6 Shaper Items are Equipped",
        "+# to Level of all Physical Skill Gems if 6 Elder Items are Equipped",
        "#% increased Attributes if 6 Elder Items are Equipped",
        "Cannot be Stunned if 6 Elder Items are Equipped",
        "+# to Level of all Fire Skill Gems if 6 Warlord Items are Equipped",
        "+# to Maximum Endurance Charges if 6 Warlord Items are Equipped",
        "Melee Hits Fortify if 6 Warlord Items are Equipped",
        "+# to Level of all Cold Skill Gems if 6 Redeemer Items are Equipped",
        "+# to Maximum Frenzy Charges if 6 Redeemer Items are Equipped",
        "Cannot be Frozen if 6 Redeemer Items are Equipped",
        "+# to Level of all Lightning Skill Gems if 6 Crusader Items are Equipped",
        "+# to Maximum Power Charges if 6 Crusader Items are Equipped",
        "#% of Physical Damage Prevented Recently is Regenerated as Energy Shield Per Second if 6 Crusader Items are Equipped",
        "+# to Level of all Chaos Skill Gems if 6 Hunter Items are Equipped",
        "You can apply # additional Curses if 6 Hunter Items are Equipped",
        "Skills fire an additional Projectile if 6 Hunter Items are Equipped",
    ];

    private static readonly string[] TheDarkMonarchPatterns =
    [
        "Maximum number of Animated Weapons is Doubled\nCannot have Minions other than Animated Weapons",
        "Maximum number of Summoned Golems is Doubled\nCannot have Minions other than Summoned Golems",
        "Maximum number of Summoned Raging Spirits is Doubled\nCannot have Minions other than Summoned Raging Spirits",
        "Maximum number of Raised Spectres is Doubled\nCannot have Minions other than Raised Spectres",
        "Maximum number of Raised Spiders is Doubled\nCannot have Minions other than Raised Spiders",
        "Maximum number of Raised Zombies is Doubled\nCannot have Minions other than Raised Zombies",
        "Maximum number of Summoned Reapers is Doubled\nCannot have Minions other than Summoned Reapers",
        "Maximum number of Sentinels of Absolution is Doubled\nCannot have Minions other than Sentinels of Absolution",
        "Maximum number of Sentinels of Dominance is Doubled\nCannot have Minions other than Sentinels of Dominance",
        "Maximum number of Sentinels of Purity is Doubled\nCannot have Minions other than Sentinels of Purity",
        "Maximum number of Summoned Holy Relics is Doubled\nCannot have Minions other than Summoned Holy Relics",
        "Maximum number of Summoned Phantasms is Doubled\nCannot have Minions other than Summoned Phantasms",
        "Maximum number of Summoned Skeletons is Doubled\nCannot have Minions other than Summoned Skeletons",
        "Maximum number of Summoned Spectral Wolves is Doubled\nCannot have Minions other than Summoned Spectral Wolves",
        "Maximum number of Living Lightning is Doubled\nCannot have Minions other than Living Lightning",
    ];

    private static readonly string[] BalanceOfTerrorPatterns =
    [
        "Unaffected by Ignite if you've cast Flammability in the past 10 seconds",
        "Inflict Fire Exposure on Hit if you've cast Flammability in the past 10 seconds",
        "Unaffected by Freeze if you've cast Frostbite in the past 10 seconds",
        "Cold Exposure on Hit if you've cast Frostbite in the past 10 seconds",
        "Unaffected by Shock if you've cast Conductivity in the past 10 seconds",
        "Inflict Lightning Exposure on Hit if you've cast Conductivity in the past 10 seconds",
        "Immune to Exposure if you've cast Elemental Weakness in the past 10 seconds",
        "Gain #% of Physical Damage as a Random Element if you've cast Elemental Weakness in the past 10 seconds",
        "Unaffected by Bleeding if you've cast Vulnerability in the past 10 seconds",
        "#% chance to deal Double Damage if you've cast Vulnerability in the past 10 seconds",
        "Immune to Curses if you've cast Despair in the past 10 seconds",
        "Inflict Withered for 2 seconds on Hit if you've cast Despair in the past 10 seconds",
        "Take no Extra Damage from Critical Strikes if you've cast Enfeeble in the past 10 seconds",
        "+#% to Critical Strike Multiplier if you've cast Enfeeble in the past 10 seconds",
        "Action Speed cannot be modified to below Base Value if you've cast Temporal Chains in the past 10 seconds",
        "#% increased Cooldown Recovery Rate if you've cast Temporal Chains in the past 10 seconds",
        "Immune to Reflected Damage if you've cast Punishment in the past 10 seconds",
        "Intimidate Enemies on Hit if you've cast Punishment in the past 10 seconds",
    ];

    private static readonly string[] UnseenHuePatterns =
    [
        "Hits with Prismatic Skills always Scorch",
        "Hits with Prismatic Skills always inflict Brittle",
        "Hits with Prismatic Skills always Sap",
    ];

    private static readonly string[] ShrineBeltPatterns =
    [
        "You have Massive Shrine Buff while affected by no Flasks",
        "You have Acceleration Shrine Buff while affected by no Flasks",
        "You have Replenishing Shrine Buff while affected by no Flasks",
        "You have Greater Skeletal Shrine Buff while affected by no Flasks",
        "You have Gloom Shrine Buff while affected by no Flasks",
        "You have Brutal Shrine Buff while affected by no Flasks",
        "You have Impenetrable Shrine Buff while affected by no Flasks",
        "You have Resistance Shrine Buff while affected by no Flasks",
        "You have Greater Freezing Shrine Buff while affected by no Flasks",
        "You have Echoing Shrine Buff while affected by no Flasks",
        "You have Diamond Shrine Buff while affected by no Flasks",
        "You have Greater Shocking Shrine Buff while affected by no Flasks",
        "You have Resonating Shrine Buff while affected by no Flasks",
    ];
}
