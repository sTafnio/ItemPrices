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

        // Build stat filters
        if (query.StatFilters.Count > 0)
        {
            var filters = query.StatFilters.Select(BuildStatFilter).ToList();

            queryObj["stats"] = new[]
            {
                new Dictionary<string, object>
                {
                    ["type"] = query.StatGroupType,
                    ["value"] = new { min = query.StatGroupMinCount },
                    ["filters"] = filters,
                    ["disabled"] = false
                }
            };
        }

        // Build filters section (PoE1 only for now, PoE2 rejects the entire section for some items)
        if (query.Version == Items.GameVersion.Poe1)
        {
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

        return filters;
    }
}
