using System.Collections.Immutable;

namespace ItemPrices.QueryBuilder;

/// <summary>
/// Fluent builder for constructing trade queries.
/// Simplified to focus on essential filters only.
/// </summary>
public sealed class TradeQueryBuilder
{
    private string _status = "securable";
    private ImmutableList<StatFilter> _statFilters = [];
    private ItemConstraints _constraints = ItemConstraints.None;
    private string _sortField = "price";
    private string _sortOrder = "asc";
    private string _statGroupType = "count";
    private int _statGroupMinCount = 1;
    private ImmutableList<StatGroup> _statGroups = [];
    private Items.GameVersion _version = Items.GameVersion.Poe1;
    private string? _name;
    private string? _type;

    public TradeQueryBuilder WithStatus(string status)
    {
        _status = status;
        return this;
    }

    public TradeQueryBuilder WithStatFilter(StatFilter filter)
    {
        _statFilters = _statFilters.Add(filter);
        return this;
    }

    public TradeQueryBuilder WithStatFilter(string statId, int? optionId = null, decimal? min = null, decimal? max = null)
    {
        _statFilters = _statFilters.Add(new StatFilter(statId, optionId, min, max));
        return this;
    }

    public TradeQueryBuilder WithStatFilters(IEnumerable<StatFilter> filters)
    {
        _statFilters = _statFilters.AddRange(filters);
        return this;
    }

    public TradeQueryBuilder WithConstraints(ItemConstraints constraints)
    {
        _constraints = constraints;
        return this;
    }

    public TradeQueryBuilder Corrupted(bool? value)
    {
        _constraints = _constraints with { Corrupted = value };
        return this;
    }

    public TradeQueryBuilder NotCorrupted() => Corrupted(false);
    public TradeQueryBuilder OnlyCorrupted() => Corrupted(true);

    public TradeQueryBuilder Mutated(bool? value)
    {
        _constraints = _constraints with { Mutated = value };
        return this;
    }

    public TradeQueryBuilder OnlyFoulborn() => Mutated(true);
    public TradeQueryBuilder NotFoulborn() => Mutated(false);

    public TradeQueryBuilder WithName(string? name)
    {
        _name = name;
        return this;
    }

    public TradeQueryBuilder WithType(string? type)
    {
        _type = type;
        return this;
    }

    public TradeQueryBuilder WithRarity(Rarity rarity)
    {
        _constraints = _constraints with { Rarity = rarity };
        return this;
    }

    public TradeQueryBuilder Unique() => WithRarity(Rarity.Unique);
    public TradeQueryBuilder NonUnique() => WithRarity(Rarity.NonUnique);

    public TradeQueryBuilder SortBy(string field, string order = "asc")
    {
        _sortField = field;
        _sortOrder = order;
        return this;
    }

    public TradeQueryBuilder WithStatGroupType(string type, int minCount = 1)
    {
        _statGroupType = type;
        _statGroupMinCount = minCount;
        return this;
    }

    public TradeQueryBuilder AddStatGroup(StatGroup group)
    {
        _statGroups = _statGroups.Add(group);
        return this;
    }

    /// <summary>
    /// Add a "not" group excluding the given stat IDs — the item must carry none of them. Used to
    /// isolate one Foulborn variant from siblings that share a mod. No-op when the set is empty.
    /// </summary>
    public TradeQueryBuilder ExcludeStats(IEnumerable<string> statIds)
    {
        var filters = statIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct()
            .Select(StatFilter.Simple)
            .ToList();

        return filters.Count > 0 ? AddStatGroup(StatGroup.Not(filters)) : this;
    }

    public TradeQueryBuilder WithVersion(Items.GameVersion version)
    {
        _version = version;
        return this;
    }

    public TradeQuery Build() => new()
    {
        Status = _status,
        StatFilters = _statFilters,
        Constraints = _constraints,
        Name = _name,
        Type = _type,
        SortField = _sortField,
        SortOrder = _sortOrder,
        StatGroupType = _statGroupType,
        StatGroupMinCount = _statGroupMinCount,
        StatGroups = _statGroups,
        Version = _version
    };

    public static TradeQueryBuilder ForUniques() => new TradeQueryBuilder().Unique();

    public static TradeQueryBuilder FromConstraints(ItemConstraints? constraints) =>
        constraints is null
            ? new TradeQueryBuilder()
            : new TradeQueryBuilder().WithConstraints(constraints);
}
