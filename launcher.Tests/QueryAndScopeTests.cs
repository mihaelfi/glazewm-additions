namespace GlazeLauncher.Tests;

/// <summary>Query parsing (<c>@N</c>) and the scope prefixes.</summary>
public class QueryAndScopeTests
{
    [Theory]
    [InlineData("chrome @3", "chrome", "3")]
    [InlineData("@3 chrome", "chrome", "3")]
    [InlineData("chrome @23", "chrome", "23")]
    [InlineData("@3", "", "3")]
    [InlineData("  chrome  ", "chrome", null)]
    [InlineData("chrome @123", "chrome @123", null)]   // three digits are not a workspace
    [InlineData("a@3", "a@3", null)]                   // must start a word
    [InlineData("@3x", "@3x", null)]                   // must end a word
    [InlineData("@", "@", null)]
    [InlineData("open @2 now", "open  now", "2")]      // the inner spaces are kept as they are
    public void At_N_is_split_off_the_text(string raw, string text, string? token)
    {
        Assert.Equal(new Query(text, token), Query.Parse(raw));
    }

    [Theory]
    [InlineData("*base tfs", "base tfs", null, true)]
    [InlineData("* base tfs", "base tfs", null, true)]
    [InlineData("*base tfs @3", "base tfs", "3", true)]
    [InlineData("*", "", null, true)]                       // nothing typed yet: the home screen
    [InlineData("*.zip", "*.zip", null, false)]             // the file extension filter, not loose
    [InlineData("* *.zip report", "*.zip report", null, true)]
    [InlineData("base *", "base *", null, false)]            // only first
    public void A_leading_star_makes_a_loose_query(string raw, string text, string? token, bool loose)
    {
        Assert.Equal(new Query(text, token, loose), Query.Parse(raw));
    }

    [Theory]
    [InlineData("tfs base", "*tfs base")]
    [InlineData("  tfs base", "*tfs base")]
    [InlineData("@3 tfs base", "@3 *tfs base")]          // after a leading workspace target
    [InlineData("tfs base @3", "*tfs base @3")]
    [InlineData("*tfs base", "*tfs base")]               // already loose: unchanged
    [InlineData("*.zip report", "**.zip report")]        // the extension filter stays a filter after the *
    public void A_query_is_made_loose_by_a_star_before_its_words(string raw, string expected)
    {
        Assert.Equal(expected, Query.WithLoose(raw));
        Assert.True(Query.Parse(Query.WithLoose(raw)).Loose);
    }

    [Fact]
    public void Placeholders_mention_the_star_where_it_changes_matching()
    {
        string Shown(SearchScope scope) =>
            Scopes.ShownPlaceholder(new ScopeInfo(scope, "", null, Scopes.Placeholder(scope)));
        Assert.Contains("* any order", Scopes.Placeholder(SearchScope.All));
        Assert.Equal("Search apps…   * any order", Shown(SearchScope.Apps));
        Assert.Equal("Search files and folders…", Shown(SearchScope.Files));
        Assert.Equal(Scopes.Placeholder(SearchScope.All), Shown(SearchScope.All));
    }

    [Fact]
    public void The_star_is_not_a_scope_prefix_and_plugins_cannot_take_it()
    {
        Assert.Null(Scopes.ForPrefix('*'));
        Assert.False(PluginParser.IsAllowedPrefix('*'));
    }

    [Theory]
    [InlineData('.', SearchScope.Apps)]
    [InlineData('<', SearchScope.Windows)]
    [InlineData('^', SearchScope.Tabs)]
    [InlineData('?', SearchScope.Files)]
    [InlineData('>', SearchScope.Commands)]
    [InlineData('!', SearchScope.Keys)]
    [InlineData('"', SearchScope.Clipboard)]
    [InlineData('$', SearchScope.Settings)]
    [InlineData('=', SearchScope.Calculator)]
    [InlineData(';', SearchScope.RecentSearches)]
    public void Each_scope_has_its_prefix(char prefix, object scope)
    {
        Assert.Equal((SearchScope)scope, Scopes.ForPrefix(prefix));
    }

    [Theory]
    [InlineData('@')]   // workspaces
    [InlineData('_')]
    [InlineData('{')]
    [InlineData('a')]
    [InlineData('\\')]
    public void Other_characters_are_not_prefixes(char c)
    {
        Assert.Null(Scopes.ForPrefix(c));
    }

    [Fact]
    public void Chips_are_in_order_with_All_first()
    {
        Assert.Equal(
            [SearchScope.All, SearchScope.Apps, SearchScope.Windows, SearchScope.Tabs, SearchScope.Files, SearchScope.Env, SearchScope.Commands, SearchScope.Settings, SearchScope.Calculator, SearchScope.Keys, SearchScope.Clipboard, SearchScope.RecentSearches, SearchScope.Processes],
            Scopes.List.Select(s => s.Scope));
        Assert.Null(Scopes.List[0].Prefix);
    }

    [Theory]
    [InlineData(SearchScope.All, new[] { ResultKind.App, ResultKind.Window, ResultKind.Tab, ResultKind.File, ResultKind.Command, ResultKind.Workspace, ResultKind.ExplorerTab, ResultKind.Favorite, ResultKind.Shortcut, ResultKind.Key, ResultKind.Clipboard, ResultKind.Setting,     ResultKind.Calculation, ResultKind.Path, ResultKind.Env, ResultKind.RecentSearch, ResultKind.Process })]
    [InlineData(SearchScope.Apps, new[] { ResultKind.App })]
    [InlineData(SearchScope.Windows, new[] { ResultKind.Window, ResultKind.Tab, ResultKind.ExplorerTab })]
    [InlineData(SearchScope.Tabs, new[] { ResultKind.Tab, ResultKind.ExplorerTab, ResultKind.Favorite })]
    [InlineData(SearchScope.Files, new[] { ResultKind.File, ResultKind.Shortcut, ResultKind.Path })]
    [InlineData(SearchScope.Env, new[] { ResultKind.Env })]
    [InlineData(SearchScope.Commands, new[] { ResultKind.Command })]
    [InlineData(SearchScope.Keys, new[] { ResultKind.Key })]
    [InlineData(SearchScope.Clipboard, new[] { ResultKind.Clipboard })]
    [InlineData(SearchScope.Settings, new[] { ResultKind.Setting })]
    [InlineData(SearchScope.Calculator, new[] { ResultKind.Calculation })]
    [InlineData(SearchScope.RecentSearches, new[] { ResultKind.RecentSearch })]
    [InlineData(SearchScope.Processes, new[] { ResultKind.Process })]
    public void A_scope_shows_its_kinds_only(object scope, object kinds)
    {
        Assert.Equal((ResultKind[])kinds, Enum.GetValues<ResultKind>().Where(kind => Scopes.Includes((SearchScope)scope, kind)));
    }
}
