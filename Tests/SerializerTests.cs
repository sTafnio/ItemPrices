using ItemPrices.Core;
using ItemPrices.Items;
using ItemPrices.QueryBuilder;

namespace ItemPrices.Tests;

/// <summary>
/// Tests that the query serializer emits constraints for both game versions (PoE2 regression)
/// and that the fetch-result discriminator behaves correctly.
/// </summary>
public class SerializerTests
{
    [Theory]
    [InlineData(GameVersion.Poe1)]
    [InlineData(GameVersion.Poe2)]
    public void Constraints_serialize_for_both_versions(GameVersion version)
    {
        var query = TradeQueryBuilder
            .FromConstraints(ItemConstraints.UniqueUncorrupted)
            .WithStatFilter(StatFilter.Simple("explicit.stat_test"))
            .WithVersion(version)
            .Build();

        var json = TradeQuerySerializer.ToJson(query);

        Assert.Contains("type_filters", json);
        Assert.Contains("\"unique\"", json);
        Assert.Contains("misc_filters", json);
        Assert.Contains("corrupted", json);
    }

    [Fact]
    public void Stat_filter_with_option_serializes_option_value()
    {
        var query = TradeQueryBuilder
            .FromConstraints(ItemConstraints.UniqueAny)
            .WithStatFilter(StatFilter.WithOption("explicit.stat_x", 42))
            .Build();

        var json = TradeQuerySerializer.ToJson(query);

        Assert.Contains("\"option\":42", json);
        // OR-style matching: a count group with min 1.
        Assert.Contains("\"type\":\"count\"", json);
    }

    [Fact]
    public void Foulborn_query_serializes_name_type_and_mutated()
    {
        var query = new TradeQueryBuilder()
            .WithName("The Three Dragons")
            .WithType("Golden Mask")
            .OnlyFoulborn()
            .WithStatFilter(StatFilter.Simple("explicit.stat_2973498992"))
            .Build();

        var json = TradeQuerySerializer.ToJson(query);

        Assert.Contains("\"name\":\"The Three Dragons\"", json);
        Assert.Contains("\"type\":\"Golden Mask\"", json);
        Assert.Contains("misc_filters", json);
        Assert.Contains("\"mutated\":{\"option\":\"true\"}", json);
        Assert.Contains("explicit.stat_2973498992", json);
    }

    [Fact]
    public void Isolation_query_emits_required_and_group_plus_not_group()
    {
        var query = new TradeQueryBuilder()
            .WithName("The Three Dragons")
            .WithType("Golden Mask")
            .OnlyFoulborn()
            .WithStatFilters([StatFilter.Simple("explicit.stat_freeze"), StatFilter.Simple("explicit.stat_ignite")])
            .WithStatGroupType("and")
            .ExcludeStats(["explicit.stat_poison", "explicit.stat_shock"])
            .Build();

        var json = TradeQuerySerializer.ToJson(query);

        // Two stat groups: an "and" (required present) and a "not" (excluded).
        Assert.Contains("\"type\":\"and\"", json);
        Assert.Contains("\"type\":\"not\"", json);
        Assert.Contains("explicit.stat_freeze", json);
        Assert.Contains("explicit.stat_ignite", json);
        Assert.Contains("explicit.stat_poison", json);
        Assert.Contains("explicit.stat_shock", json);
        // Non-count groups must not carry a value threshold.
        Assert.DoesNotContain("\"value\"", json);
    }

    [Fact]
    public void ExcludeStats_with_no_ids_adds_no_group()
    {
        var query = new TradeQueryBuilder()
            .WithStatFilter(StatFilter.Simple("explicit.stat_freeze"))
            .ExcludeStats([])
            .Build();

        var json = TradeQuerySerializer.ToJson(query);

        Assert.DoesNotContain("\"not\"", json);
    }

    [Fact]
    public void FetchResult_from_empty_items_is_Empty_not_Success()
    {
        Assert.Equal(FetchStatus.Empty, FetchResult.FromItems([]).Status);
        Assert.Equal(FetchStatus.Failed, FetchResult.Failed.Status);
    }
}
