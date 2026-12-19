namespace GlazeLauncher.Tests;

/// <summary>The everyday-words matcher (roadmap S2): pure, offline, explainable, and it never runs or prepares anything.
/// Synthetic phrases only.</summary>
public sealed class FeatureMatcherTests
{
    private static readonly FeatureMatcher Matcher = FeatureMatcher.For(FeatureCatalog.BuiltIn);

    private static string? Top(string text, ResultKind? selected = null, bool typos = false) =>
        Matcher.Match(text, selected, typos).Top?.Feature.Id;

    [Theory]
    [InlineData("send this program to another desktop", "window.move")]
    [InlineData("move to monitor two", "window.monitor")]
    [InlineData("move this window to the other screen", "window.monitor")]
    [InlineData("bring that window here", "window.bring")]
    [InlineData("always on top", "window.top")]
    [InlineData("open with", "file.handler")]
    [InlineData("open a new window", "app.new")]
    [InlineData("paste as plain text", "clipboard.plain")]
    [InlineData("stop remembering what I type", "settings.learning")]
    [InlineData("erase ranking history", "settings.learning")]
    public void Phrases_find_their_feature(string text, string expected) => Assert.Equal(expected, Top(text));

    [Theory]
    [InlineData("window move", "window.move")]                 // reordered
    [InlineData("moving windows", "window.move")]              // inflections
    [InlineData("moved the window", "window.move")]
    [InlineData("Move   this, window!", "window.move")]        // punctuation and spaces
    [InlineData("MOVE THIS WINDOW", "window.move")]            // case
    [InlineData("move move window window", "window.move")]     // duplicated words count once
    [InlineData("go to workspace 3", "workspace.go")]          // numerals
    [InlineData("go to workspace three", "workspace.go")]
    [InlineData("go to the third workspace", "workspace.go")]
    [InlineData("paste plain text \u05E2\u05D1\u05E8\u05D9\u05EA", "clipboard.plain")] // mixed scripts: the unknown word is ignored
    [InlineData("move the zorblax window", "window.move")]   // an unknown word (an app name) doesn't stop it
    [InlineData("\u201Calways on top\u201D", "window.top")]  // smart quotes
    public void Words_are_read_the_same_whatever_their_form(string text, string expected) => Assert.Equal(expected, Top(text));

    [Fact]
    public void Monitor_and_workspace_are_different_things()
    {
        Assert.Equal("window.monitor", Top("move to monitor two"));
        Assert.Equal("window.move", Top("move to workspace two"));
        // Naming the other place costs a feature as much as the opposite direction.
        Assert.Equal(FeatureMatcher.Contradiction,
            Matcher.Match("move window to other screen").Ranked.Single(m => m.Feature.Id == "window.move").Penalty);
        // "desktop" is a workspace only with a move or go: alone it's something to search for.
        Assert.Equal("workspace.go", Top("switch desktop"));
        Assert.NotEqual("workspace.go", Top("desktop"));
    }

    [Fact]
    public void The_opposite_direction_costs_points()
    {
        var bring = Matcher.Match("move that app here").Ranked;
        Assert.Equal("window.bring", bring[0].Feature.Id);
        var move = bring.FirstOrDefault(m => m.Feature.Id == "window.move");
        Assert.True(move is null || move.Penalty == FeatureMatcher.Contradiction);
        Assert.True(Matcher.Match("move this window here to another workspace").Conflicting);
    }

    [Theory]
    [InlineData("move")]
    [InlineData("close")]
    [InlineData("pin")]
    public void A_single_word_is_ambiguous_and_lists_several(string text)
    {
        var matches = Matcher.Match(text);
        Assert.True(matches.Ranked.Count >= 2, text);
        Assert.All(matches.Ranked, m => Assert.True(m.Signals <= 1 || m.Literal, $"{text}: {m.Feature.Id}"));
    }

    [Fact]
    public void Negation_is_flagged_not_acted_on()
    {
        var matches = Matcher.Match("don't move this window");
        Assert.True(matches.Negated);
        Assert.False(Matcher.Match("move this window").Negated);
        Assert.True(Matcher.Match("I don\u2019t want it on top").Negated);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("the of a")]
    [InlineData("qwxz plorf")]
    public void Nothing_or_only_unknown_words_match_nothing(string text) => Assert.Empty(Matcher.Match(text).Ranked);

    [Theory]
    [InlineData("#", "window.move")]
    [InlineData("#5", "window.move")]
    [InlineData("??", "web.search")]
    [InlineData("@3", "workspace.go")]
    [InlineData("@12", "workspace.go")]
    [InlineData("!", "keys.find")]
    [InlineData("Ctrl+K", "search.actions")]
    [InlineData("*.pdf", "file.extension")]
    public void Literal_shortcuts_come_first(string text, string expected)
    {
        var top = Matcher.Match(text).Top!;
        Assert.Equal(expected, top.Feature.Id);
        Assert.True(top.Literal);
        Assert.True(top.Score >= FeatureMatcher.LiteralPart, $"{top.Score}");
    }

    [Fact]
    public void The_exact_title_scores_full()
    {
        var top = Matcher.Match("Keep a window on top").Top!;
        Assert.Equal(("window.top", FeatureMatcher.Exact), (top.Feature.Id, top.Score));
    }

    [Fact]
    public void A_score_explains_itself_with_the_typed_words()
    {
        const string text = "send my window over to the other screen";
        var top = Matcher.Match(text).Top!;
        Assert.Equal("window.monitor", top.Feature.Id);
        Assert.True(top.Verb > 0 && top.Object > 0 && top.Qualifier > 0, "verb, object and direction");
        Assert.Equal(top.Score, top.Verb + top.Object + top.Qualifier + top.Phrase + top.Coverage + top.Context - top.Penalty);
        var because = top.Because(text);
        Assert.Contains("send", because);
        Assert.Contains("window", because);
        Assert.Contains("screen", because);
        Assert.Equal(because.Split(" · ").Length, because.Split(" · ").Distinct().Count());
        Assert.DoesNotContain("other · other", because);
    }

    [Fact]
    public void Whats_selected_lifts_its_own_features_a_little()
    {
        var plain = Matcher.Match("copy the location").Ranked.First(m => m.Feature.Id == "file.copy");
        var onFile = Matcher.Match("copy the location", ResultKind.File).Ranked.First(m => m.Feature.Id == "file.copy");
        Assert.Equal(plain.Score + FeatureMatcher.ContextPoints, onFile.Score);
    }

    [Fact]
    public void Long_text_is_capped()
    {
        var text = string.Join(' ', Enumerable.Repeat("window", 200)) + " always on top";
        Assert.True(FeatureWords.Read(text).Count <= FeatureWords.MaxWords);
        Matcher.Match(new string('x', 10_000));
    }

    [Theory]
    [InlineData("transfre this window to another workspace", "window.move")]
    [InlineData("alwyas on top", "window.top")]
    [InlineData("clipbaord history", "clipboard.find")]
    public void A_typo_in_a_long_word_is_read_when_asked(string text, string expected)
    {
        var matches = Matcher.Match(text, typos: true);
        Assert.True(matches.Fuzzy);
        Assert.Equal(expected, matches.Top?.Feature.Id);
    }

    [Fact]
    public void Typos_are_not_read_in_short_words_numbers_or_paths()
    {
        Assert.False(Matcher.Match("mvoe window", typos: true).Fuzzy);            // four letters
        Assert.False(Matcher.Match("go to workspace 33", typos: true).Fuzzy);
        Assert.False(Matcher.Match(@"C:\Tmep\notes.txt", typos: true).Fuzzy && Top(@"C:\Tmep\notes.txt", typos: true) is "window.move");
        Assert.False(Matcher.Match("transfre this window").Fuzzy);               // only when asked
    }

    [Fact]
    public void Stems_are_the_same_for_a_word_and_its_forms()
    {
        Assert.Equal(FeatureWords.Canonical("move"), FeatureWords.Canonical("moving"));
        Assert.Equal(FeatureWords.Canonical("move"), FeatureWords.Canonical("sends"));
        Assert.Equal(FeatureWords.Canonical("window"), FeatureWords.Canonical("windows"));
        Assert.Equal(FeatureWords.Canonical("setting"), FeatureWords.Canonical("settings"));
        Assert.NotEqual(FeatureWords.Canonical("set"), FeatureWords.Canonical("settings"));
        Assert.NotEqual(FeatureWords.Canonical("browse"), FeatureWords.Canonical("browser"));
        Assert.Equal(FeatureWords.Number, FeatureWords.Canonical("12"));
    }

    [Fact]
    public void Help_lists_matcher_hits_first_and_keeps_the_word_search_ones()
    {
        var rows = HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, "send this program to another desktop", null)
            .Where(r => !r.IsHeader).ToList();
        Assert.Equal(HelpSearch.RowPrefix + "window.move", rows[0].Id);
        // Help rows never carry actions: Enter only prepares a feature's route (MainWindow.Help.cs).
        Assert.All(rows, r => Assert.Empty(r.Actions(new ActionContext(TestData.Snapshot(), null))));
        // The plain-word search's hits are still there ("zip" is only in file.extension's words and examples).
        Assert.Contains(HelpSearch.Rows(FeatureCatalog.BuiltIn, FeatureContext.Everything, "zip", null),
            r => r.Id == HelpSearch.RowPrefix + "file.extension");
    }

    [Fact]
    public void A_plugin_connecting_reuses_the_built_in_features_work()
    {
        var withPlugin = FeatureCatalog.For([new ScopeInfo((SearchScope)(PluginKinds.Base + 50), "VS Code", null, "Search VS Code…")]);
        var matcher = FeatureMatcher.For(withPlugin);
        Assert.Same(matcher, FeatureMatcher.For(withPlugin));
        Assert.Equal("plugin." + (PluginKinds.Base + 50), matcher.Match("search vs code").Top?.Feature.Id);
        Assert.Equal("window.move", matcher.Match("send this program to another desktop").Top?.Feature.Id);
    }

    [Fact]
    public void The_holdout_questions_are_not_written_into_the_catalog()
    {
        var holdout = FeatureQuestions.Load().Where(q => q.Split == FeatureQuestions.Holdout).Select(q => FeatureQuestions.Normalize(q.Text)).ToHashSet();
        foreach (var feature in FeatureCatalog.BuiltIn)
        {
            var written = feature.Examples.Concat(feature.Intent?.Phrases ?? []).Append(feature.Title).Append(feature.Summary);
            Assert.All(written, text => Assert.DoesNotContain(FeatureQuestions.Normalize(text), holdout));
        }
    }
}
