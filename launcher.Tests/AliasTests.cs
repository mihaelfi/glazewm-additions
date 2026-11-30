namespace GlazeLauncher.Tests;

/// <summary>Aliases (Aliases.cs): matching, normalization, and editing through settings.json.</summary>
public sealed class AliasTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private AliasBook Book(string json) => TestData.Aliases(TestData.Settings(_dir, json));

    [Fact]
    public void Matches_exactly_or_by_prefix_only()
    {
        var book = Book("""{ "aliases": { "codex": "app:chatgpt" } }""");

        Assert.Equal(new AliasHit(new TextMatch(MatchQuality.Exact, 1000), "codex"), book.Match("codex")["app:chatgpt"]);
        Assert.Equal(new AliasHit(new TextMatch(MatchQuality.Strong, 998), "codex"), book.Match("cod")["app:chatgpt"]);
        Assert.Empty(book.Match("dex"));
        Assert.Empty(book.Match("codexx"));
        Assert.Empty(book.Match(""));
    }

    [Fact]
    public void The_best_alias_per_target_wins()
    {
        var book = Book("""{ "aliases": { "code": "app:x", "codex": "app:x" } }""");

        Assert.Equal("code", book.Match("code")["app:x"].Alias);
    }

    [Fact]
    public void Hand_edits_in_any_case_and_spacing_are_normalized()
    {
        var book = Book("""{ "aliases": { "  My   App ": "app:x", "": "app:y", "empty": "" } }""");

        Assert.Equal("app:x", book.TargetOf("MY APP"));
        Assert.Equal(["my app"], book.AliasesFor("app:x"));
        Assert.Null(book.TargetOf("empty"));
    }

    [Theory]
    [InlineData("  Co   Dex ", "co dex")]
    [InlineData("CODEX", "codex")]
    [InlineData("", "")]
    public void Normalize_lowers_and_collapses_spaces(string text, string expected)
    {
        Assert.Equal(expected, AliasBook.Normalize(text));
    }

    [Fact]
    public void Validate_refuses_at_signs_and_long_aliases()
    {
        Assert.NotNull(AliasBook.Validate("a@b", out _));
        Assert.NotNull(AliasBook.Validate(new string('a', 41), out _));
        Assert.Null(AliasBook.Validate(new string('a', 40), out _));
        Assert.Null(AliasBook.Validate(" Co Dex ", out var alias));
        Assert.Equal("co dex", alias);
    }

    [Fact]
    public void Add_moves_an_alias_and_Remove_drops_it()
    {
        var settings = TestData.Settings(_dir, """{ "aliases": { "Codex": "app:a", "zed": "app:a" } }""");
        var book = TestData.Aliases(settings);

        Assert.Equal(["codex", "zed"], book.AliasesFor("app:a"));
        Assert.True(book.Add("CODEX", "app:b"));
        Assert.Equal("app:b", book.TargetOf("codex"));
        Assert.Equal(["zed"], book.AliasesFor("app:a"));
        Assert.Single(settings.Current.Aliases, a => a.Key.Equals("codex", StringComparison.OrdinalIgnoreCase));

        Assert.True(book.Remove("Zed"));
        Assert.Empty(book.AliasesFor("app:a"));
        Assert.Contains("\"codex\": \"app:b\"", File.ReadAllText(settings.FilePath));
    }

    [Fact]
    public void An_alias_finds_a_command_and_shows_as_its_tag()
    {
        var settings = TestData.Settings(_dir, """{ "aliases": { "rl": "cmd:Reload GlazeWM config" } }""");
        var book = TestData.Aliases(settings);
        var actions = new Actions(new GlazeClient(), new UsageStore(_dir.File("usage.json")), new WindowIdentity());
        var engine = new SearchEngine([new CommandSearchProvider(actions, book)], new UsageStore(_dir.File("usage.json")), book);

        var rows = engine.Search(Query.Parse("rl"), TestData.Snapshot());

        Assert.Equal("Reload GlazeWM config", rows[1].Title);
        Assert.Equal("rl", rows[1].MatchedAlias);
        Assert.Equal([0, 1], rows[1].AliasText.Positions!);
    }
}
