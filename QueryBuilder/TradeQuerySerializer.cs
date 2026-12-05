using System.Text.Json;

namespace ItemPrices.QueryBuilder;

/// <summary>
/// Serializes TradeQuery to JSON format expected by the PoE Trade API.
/// This is the single source of truth for JSON structure.
/// </summary>
public static class TradeQuerySerializer
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Convert a TradeQuery to JSON string for the PoE Trade API.
    /// </summary>
    public static string ToJson(TradeQuery query)
    {
        var queryObj = new Dictionary<string, object>
        {
            ["status"] = new { option = query.Status }
        };

        // Exact unique name / base type (Foulborn searches, and configs whose mods are generic stats).
        if (!string.IsNullOrWhiteSpace(query.Constraints.Name))
        {
            queryObj["name"] = query.Constraints.Name;
        }
        if (!string.IsNullOrWhiteSpace(query.Constraints.Type))
        {
            queryObj["type"] = query.Constraints.Type;
        }

        // Build stat groups: the primary group from the flat StatFilters list, plus any additional
        // groups (e.g. a "not" group excluding other mods to isolate a specific variant).
        var statGroups = new List<Dictionary<string, object>>();

        if (query.StatFilters.Count > 0)
        {
            statGroups.Add(BuildStatGroup(query.StatGroupType, query.StatGroupMinCount, query.StatFilters));
        }

        foreach (var group in query.StatGroups)
        {
            if (group.Filters.Count == 0) continue; // an empty group would match everything/nothing — drop it
            statGroups.Add(BuildStatGroup(group.Type, group.MinCount, group.Filters));
        }

        if (statGroups.Count > 0)
        {
            queryObj["stats"] = statGroups;
        }

        // Build filters section. type_filters.rarity and misc_filters.corrupted use the same
        // structure on both the trade and trade2 (PoE2) endpoints, so emit them for both versions.
        // Without this, rarity/corruption constraints were silently dropped for PoE2, polluting
        // prices with corrupted/non-unique listings.
        var filtersSection = new Dictionary<string, object>();

        // Type filters (rarity only)
        var typeFilters = BuildTypeFilters(query.Constraints);
        if (typeFilters.Count > 0)
        {
            filtersSection["type_filters"] = new Dictionary<string, object>
            {
                ["filters"] = typeFilters,
                ["disabled"] = false
            };
        }

        // Misc filters (corrupted only)
        var miscFilters = BuildMiscFilters(query.Constraints);
        if (miscFilters.Count > 0)
        {
            filtersSection["misc_filters"] = new Dictionary<string, object>
            {
                ["filters"] = miscFilters,
                ["disabled"] = false
            };
        }

        if (filtersSection.Count > 0)
        {
            queryObj["filters"] = filtersSection;
        }

        var root = new Dictionary<string, object>
        {
            ["query"] = queryObj,
            ["sort"] = new Dictionary<string, string>
            {
                [query.SortField] = query.SortOrder
            }
        };

        return JsonSerializer.Serialize(root, JsonOptions);
    }

    private static Dictionary<string, object> BuildStatGroup(string type, int? minCount, IEnumerable<StatFilter> filters)
    {
        var group = new Dictionary<string, object>
        {
            ["type"] = type,
            ["filters"] = filters.Select(BuildStatFilter).ToList(),
            ["disabled"] = false
        };

        // Only count/weighted groups carry a value threshold; and/not/if must not have one.
        if (minCount is { } min && type is "count" or "weight" or "weighted")
        {
            group["value"] = new { min };
        }

        return group;
    }

    private static Dictionary<string, object> BuildStatFilter(StatFilter filter)
    {
        var result = new Dictionary<string, object>
        {
            ["id"] = filter.StatId,
            ["disabled"] = false
        };

        var valueObj = new Dictionary<string, object>();

        if (filter.OptionId.HasValue)
        {
            valueObj["option"] = filter.OptionId.Value;
        }

        if (filter.Min.HasValue)
        {
            valueObj["min"] = filter.Min.Value;
        }

        if (filter.Max.HasValue)
        {
            valueObj["max"] = filter.Max.Value;
        }

        if (valueObj.Count > 0)
        {
            result["value"] = valueObj;
        }

        return result;
    }

    private static Dictionary<string, object> BuildTypeFilters(ItemConstraints constraints)
    {
        var filters = new Dictionary<string, object>();

        if (constraints.Rarity != Rarity.Any)
        {
            var rarityOption = constraints.Rarity switch
            {
                Rarity.Unique => "unique",
                Rarity.Rare => "rare",
                Rarity.Magic => "magic",
                Rarity.Normal => "normal",
                Rarity.NonUnique => "nonunique",
                _ => null
            };

            if (rarityOption is not null)
            {
                filters["rarity"] = new { option = rarityOption };
            }
        }

        return filters;
    }

    private static Dictionary<string, object> BuildMiscFilters(ItemConstraints constraints)
    {
        var filters = new Dictionary<string, object>();

        if (constraints.Corrupted.HasValue)
        {
            filters["corrupted"] = new { option = constraints.Corrupted.Value.ToString().ToLowerInvariant() };
        }

        if (constraints.Mutated.HasValue)
        {
            filters["mutated"] = new { option = constraints.Mutated.Value.ToString().ToLowerInvariant() };
        }

        return filters;
    }
}
