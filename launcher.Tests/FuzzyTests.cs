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
    public void Tiers_rank_exact_strong_word_start_words_initials_substring_any_order_subsequence()
    {
        MatchQuality[] order = [MatchQuality.Exact, MatchQuality.Strong, MatchQuality.WordStart, MatchQuality.Words, MatchQuality.Initials,
            MatchQuality.Substring, MatchQuality.AnyOrder, MatchQuality.Subsequence, MatchQuality.None];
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
    public void Case_does_not_matter_on_either_side()
    {
        Assert.Equal(MatchQuality.Strong, Fuzzy.Match("note", "NOTEPAD").Quality);
        Assert.Equal(MatchQuality.Words, Fuzzy.Match("tfs base", "TFS CONTOSO.BASE").Quality);
    }

    private const string Repos = "TFS Contoso.Base - Repos";

    [Theory]
    [InlineData("tfs base", MatchQuality.Words)]       // each word at a word start, in order
    [InlineData("tfs repos", MatchQuality.Words)]
    [InlineData("contoso base", MatchQuality.Words)]     // "." separates words
    [InlineData("tf ba re", MatchQuality.Words)]       // word prefixes
    [InlineData("tfs contoso", MatchQuality.Strong)]     // the whole phrase (a prefix) is still better
    [InlineData("base tfs", MatchQuality.None)]        // reversed: only with *
    [InlineData("tfs ase", MatchQuality.Subsequence)]  // not at a word start: letter by letter only
    public void Words_in_order_match_at_word_starts(string query, object expected)
    {
        Assert.Equal((MatchQuality)expected, Fuzzy.Match(query, Repos).Quality);
    }

    [Fact]
    public void Words_also_split_at_camel_case()
    {
        Assert.Equal(MatchQuality.Words, Fuzzy.Match("visual code", "VisualStudioCode").Quality);
        Assert.Equal(MatchQuality.Words, Fuzzy.Match("tfs base", "TFSBase").Quality);   // longer than the text: no phrase match
    }

    [Theory]
    [InlineData("base tfs", MatchQuality.AnyOrder)]
    [InlineData("repos contoso tfs", MatchQuality.AnyOrder)]
    [InlineData("ase tfs", MatchQuality.AnyOrder)]     // anywhere, not only at a word start
    [InlineData("tfs base", MatchQuality.Words)]       // in order stays the better tier
    [InlineData("bse tfs", MatchQuality.Subsequence)]  // word by word, letter by letter
    [InlineData("xyz tfs", MatchQuality.None)]
    public void Loose_queries_match_words_in_any_order(string query, object expected)
    {
        Assert.Equal((MatchQuality)expected, Fuzzy.Match(new SearchTerms(query, loose: true), Repos).Quality);
    }

    [Fact]
    public void Tight_words_win_within_their_tier()
    {
        var adjacent = Fuzzy.Match("contoso base", Repos);
        var apart = Fuzzy.Match("tfs repos", Repos);
        Assert.True(adjacent.Score > apart.Score);
        var ordered = Fuzzy.Match(new SearchTerms("contoso repos", true), "Contoso - Repos");
        var reversed = Fuzzy.Match(new SearchTerms("repos contoso", true), "Contoso - Repos");
        Assert.Equal(MatchQuality.Words, ordered.Quality);
        Assert.Equal(MatchQuality.AnyOrder, reversed.Quality);
    }

    [Fact]
    public void Words_split_between_title_and_subtitle_match_only_when_loose()
    {
        Assert.Equal(MatchQuality.AnyOrder, Fuzzy.MatchAcross(new SearchTerms("contoso _git", true), Repos, "tfs.example/Team/_git/Contoso.Base").Quality);
        Assert.False(Fuzzy.MatchAcross(new SearchTerms("contoso _git"), Repos, "tfs.example/Team/_git/Contoso.Base").Found);
        Assert.False(Fuzzy.MatchAcross(new SearchTerms("contoso base", true), Repos, "x").Found, "all in the title: the title's own match");
        Assert.False(Fuzzy.MatchAcross(new SearchTerms("_git team", true), Repos, "tfs.example/Team/_git").Found, "none in the title");
    }

    [Theory]
    [InlineData("vsc", "Visual Studio Code", new[] { 0, 7, 14 })]
    [InlineData("pad", "Notepad", new[] { 4, 5, 6 })]
    [InlineData("vlsd", "Visual Studio", new[] { 0, 5, 7, 10 })]
    [InlineData("note", "Notepad", new[] { 0, 1, 2, 3 })]
    [InlineData("tfs base", Repos, new[] { 0, 1, 2, 12, 13, 14, 15 })]
    [InlineData("tfs repos", Repos, new[] { 0, 1, 2, 19, 20, 21, 22, 23 })]
    public void Positions_mark_the_matched_characters(string query, string text, int[] expected)
    {
        Assert.Equal(expected, Fuzzy.FindPositions(query, text));
    }

    [Fact]
    public void Loose_positions_are_in_text_order()
    {
        Assert.Equal([0, 1, 2, 12, 13, 14, 15], Fuzzy.FindPositions(new SearchTerms("base tfs", true), Repos)!);
    }

    [Fact]
    public void No_positions_without_a_match()
    {
        Assert.Null(Fuzzy.FindPositions("xyz", "Notepad"));
        Assert.Null(Fuzzy.FindPositions("", "Notepad"));
    }
}
