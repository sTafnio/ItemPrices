using System.Text.Json;
using System.Text.Json.Serialization;
using ItemPrices.Core;
using ItemPrices.QueryBuilder;

namespace ItemPrices.Items;

/// <summary>
/// Loads item search configurations from JSON files under Data/PoE1 and Data/PoE2.
/// Adding or editing an item is a no-recompile drop-in file, with one schema for every item.
/// </summary>
public static class JsonItemRegistry
{
    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static ItemSearchConfig[] Load(GameVersion version)
    {
        var folder = version switch
        {
            GameVersion.Poe1 => "Data/PoE1",
            GameVersion.Poe2 => "Data/PoE2",
            _ => throw new ArgumentOutOfRangeException(nameof(version))
        };

        var dir = AppPaths.FindExistingDirectory(folder);
        if (dir is null)
        {
            Console.WriteLine($"[WARNING] Item data folder not found: {folder}");
            return [];
        }

        var configs = new List<ItemSearchConfig>();
        foreach (var file in Directory.EnumerateFiles(dir, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var dto = JsonSerializer.Deserialize<ItemConfigDto>(File.ReadAllText(file), ReadOptions);
                if (dto is null || string.IsNullOrWhiteSpace(dto.Name))
                {
                    Console.WriteLine($"[WARNING] Skipping invalid item file: {Path.GetFileName(file)}");
                    continue;
                }
                configs.Add(dto.ToConfig());
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[ERROR] Failed to load item file {Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return [.. configs];
    }
}

/// <summary>JSON shape for a single item's search configuration.</summary>
public sealed class ItemConfigDto
{
    public string Name { get; set; } = string.Empty;
    public GameVersion Version { get; set; } = GameVersion.Poe1;
    public ConstraintsDto? Constraints { get; set; }
    public int? ModsPerItem { get; set; }
    public PatternDto[] Patterns { get; set; } = [];

    public ItemSearchConfig ToConfig() => new()
    {
        Name = Name,
        Version = Version,
        ModsPerItem = ModsPerItem,
        Constraints = Constraints?.ToConstraints() ?? ItemConstraints.None,
        Patterns = Patterns.Select(p => new StatPattern
        {
            StatId = p.StatId,
            Text = p.Text,
            EnumerateOptions = p.EnumerateOptions,
            Min = p.Min,
            Max = p.Max
        }).ToArray()
    };
}

public sealed class ConstraintsDto
{
    public Rarity Rarity { get; set; } = Rarity.Any;
    public bool? Corrupted { get; set; }

    /// <summary>Exact unique name, for items whose mods are generic stats (see <see cref="ItemConstraints.Name"/>).</summary>
    public string? Name { get; set; }

    public string? Type { get; set; }

    public ItemConstraints ToConstraints() => new() { Rarity = Rarity, Corrupted = Corrupted, Name = Name, Type = Type };
}

public sealed class PatternDto
{
    public string? StatId { get; set; }
    public string Text { get; set; } = string.Empty;
    public bool EnumerateOptions { get; set; }
    public decimal? Min { get; set; }
    public decimal? Max { get; set; }
}
