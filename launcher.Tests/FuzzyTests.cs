namespace GlazeLauncher.Tests;

/// <summary>Match tiers and highlight positions of <see cref="Fuzzy"/> (Search.cs).</summary>
public class FuzzyTests
{
    [Theory]
    [InlineData("notepad", "Notepad", MatchQuality.Exact)]
    [InlineData("note", "Notepad", MatchQuality.Strong)]                  // prefix
    [InlineData("code", "Visual Studio Code", MatchQuality.Strong)]       // a whole word
    [InlineData("stud", "Visual Studio Code", MatchQuality.WordStart)]
    [InlineData("studio", "VisualStudio", MatchQuality.Strong)]           // camelCase word
    [InlineData("vsc", "Visual Studio Code", MatchQuality.Initials)]
    [InlineData("sual", "Visual Studio", MatchQuality.Substring)]
    [InlineData("vlsd", "Visual Studio", MatchQuality.Subsequence)]
    [InlineData("xyz", "Notepad", MatchQuality.None)]
    [InlineData("notepad++", "Notepad", MatchQuality.None)]               // longer than the text
    [InlineData("", "Notepad", MatchQuality.None)]
    public void Each_kind_of_match_gets_its_tier(string query, string text, object expected)
    {
        Assert.Equal((MatchQuality)expected, Fuzzy.Match(query, text).Quality);
    }

    [Fact]
    public void Tiers_rank_exact_strong_word_start_initials_substring_subsequence()
    {
        MatchQuality[] order = [MatchQuality.Exact, MatchQuality.Strong, MatchQuality.WordStart, MatchQuality.Initials,
            MatchQuality.Substring, MatchQuality.Subsequence, MatchQuality.None];
        Assert.Equal(order, order.OrderByDescending(q => q));
    }

    [Fact]
    public void A_better_tier_wins_over_a_higher_score()
    {
        Assert.True(new TextMatch(MatchQuality.Strong, 1).CompareTo(new TextMatch(MatchQuality.WordStart, 900)) > 0);
        Assert.True(new TextMatch(MatchQuality.Strong, 990).CompareTo(new TextMatch(MatchQuality.Strong, 900)) > 0);
    }

    [Fact]
    public void Shorter_text_wins_within_a_tier()
    {
        Assert.True(Fuzzy.Match("edge", "Edge Dev").Score > Fuzzy.Match("edge", "Edge Developer Tools").Score);
    }

    [Fact]
    public void An_earlier_word_wins_within_a_tier()
    {
        Assert.True(Fuzzy.Match("code", "Code Studio").Score > Fuzzy.Match("code", "Visual Studio Code").Score);
    }

    [Fact]
    public void Letters_scattered_over_a_long_path_still_match_loosely()
    {
        // Unlike the older launcher, which rejected these: here they are a Subsequence, the lowest tier.
        Assert.Equal(MatchQuality.Subsequence, Fuzzy.Match("copilot", @"C:\Code\Program\Initial\Long\Output").Quality);
    }

    [Fact]
    public void Expects_a_lower_case_query()
    {
        Assert.False(Fuzzy.Match("Note", "Notepad").Found);
    }

    [Theory]
    [InlineData("vsc", "Visual Studio Code", new[] { 0, 7, 14 })]
    [InlineData("pad", "Notepad", new[] { 4, 5, 6 })]
    [InlineData("vlsd", "Visual Studio", new[] { 0, 5, 7, 10 })]
    [InlineData("note", "Notepad", new[] { 0, 1, 2, 3 })]
    public void Positions_mark_the_matched_characters(string query, string text, int[] expected)
    {
        Assert.Equal(expected, Fuzzy.FindPositions(query, text));
    }

    [Fact]
    public void No_positions_without_a_match()
    {
        Assert.Null(Fuzzy.FindPositions("xyz", "Notepad"));
        Assert.Null(Fuzzy.FindPositions("", "Notepad"));
    }
}
