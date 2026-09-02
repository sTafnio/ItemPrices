using ItemPrices.Services;

namespace ItemPrices.Tests;

/// <summary>
/// Tests for the snipe-distinguishing core: attributing an item's mod to the correct option.
/// These guard against the substring-collision misattribution bug.
/// </summary>
public class OptionMatchingTests
{
    private static readonly string[] RingSizes = ["Small", "Medium", "Large", "Very Large", "Massive"];
    private static readonly string[] Notables = ["Sanctuary", "Sanctuary of Thought", "Arcane Sanctuary"];

    [Theory]
    [InlineData("Only affects Passives in Small Ring", "Small")]
    [InlineData("Only affects Passives in Medium Ring", "Medium")]
    [InlineData("Only affects Passives in Large Ring", "Large")]
    [InlineData("Only affects Passives in Very Large Ring", "Very Large")]
    [InlineData("Only affects Passives in Massive Ring", "Massive")]
    public void RingSize_resolves_to_the_exact_size_not_a_substring(string mod, string expected)
    {
        Assert.Equal(expected, SearchService.BestOptionLabel(mod, RingSizes));
    }

    [Theory]
    [InlineData("Allocates Sanctuary", "Sanctuary")]
    [InlineData("Allocates Sanctuary of Thought", "Sanctuary of Thought")]
    [InlineData("Allocates Arcane Sanctuary", "Arcane Sanctuary")]
    public void Notable_resolves_to_longest_whole_token_match(string mod, string expected)
    {
        Assert.Equal(expected, SearchService.BestOptionLabel(mod, Notables));
    }

    [Fact]
    public void No_matching_option_returns_null()
    {
        Assert.Null(SearchService.BestOptionLabel("Allocates Something Unrelated", Notables));
    }

    [Theory]
    [InlineData("Allocates Larger Vision", "Large", false)] // substring inside a word must not match
    [InlineData("Only affects Passives in Large Ring", "Large", true)]
    [InlineData("Only affects Passives in Very Large Ring", "Large", true)] // present, but loses to "Very Large"
    public void ContainsWholeToken_respects_word_boundaries(string haystack, string needle, bool expected)
    {
        Assert.Equal(expected, SearchService.ContainsWholeToken(haystack, needle));
    }

    [Fact]
    public void Empty_token_never_matches()
    {
        Assert.False(SearchService.ContainsWholeToken("anything at all", ""));
    }
}
