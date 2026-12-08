namespace GlazeLauncher.Tests;

/// <summary>The calculator's evaluator (<see cref="Calculator"/>) and its provider (the <c>=</c> scope and math in All).</summary>
public sealed class CalculatorTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly SettingsStore _settings;
    private readonly AliasBook _aliases;
    private static readonly IReadOnlyDictionary<string, double> NoRecents = new Dictionary<string, double>();

    public CalculatorTests()
    {
        _settings = TestData.Settings(_dir);
        _aliases = TestData.Aliases(_settings);
    }

    public void Dispose() => _dir.Dispose();

    private static CalcOutput Eval(string text, CalcValue? ans = null)
    {
        var result = Calculator.Evaluate(text, ans);
        Assert.True(result.Ok, $"{text}: {result.Error}");
        return Calculator.Format(result);
    }

    // ---- the evaluator ----

    [Theory]
    // Precedence and associativity
    [InlineData("1+2*3", "7")]
    [InlineData("(1+2)*3", "9")]
    [InlineData("10-4-3", "3")]
    [InlineData("100/10/5", "2")]
    [InlineData("2*3^2", "18")]
    [InlineData("2^3^2", "512")]
    [InlineData("(2^3)^2", "64")]
    [InlineData("2**10", "1024")]
    [InlineData("  7 × 6 ÷ 2 − 1 ", "20")]
    // Unary minus binds looser than ^
    [InlineData("-2^2", "-4")]
    [InlineData("(-2)^2", "4")]
    [InlineData("2^-1", "0.5")]
    [InlineData("--3", "3")]
    [InlineData("-(3+4)", "-7")]
    [InlineData("2*-3", "-6")]
    [InlineData("+5", "5")]
    // decimal is exact where double isn't; results show 15 significant digits
    [InlineData("0.1+0.2", "0.3")]
    [InlineData("1/3", "0.333333333333333")]
    [InlineData("2/3", "0.666666666666667")]
    [InlineData("1/3*3", "1")]
    [InlineData(".5+5.", "5.5")]
    // % between operands is the remainder; after a number, percent
    [InlineData("10 % 3", "1")]
    [InlineData("10%3", "1")]
    [InlineData("-7 % 3", "-1")]
    [InlineData("10 mod 3", "1")]
    [InlineData("10 mod -3", "1")]
    [InlineData("50%", "0.5")]
    [InlineData("200 + 10%", "220")]
    [InlineData("200 - 10%", "180")]
    [InlineData("200 + -10%", "180")]
    [InlineData("15% of 80", "12")]
    [InlineData("15% of 80 + 5", "17")]
    [InlineData("10% * 3", "0.3")]
    [InlineData("10% + 5", "5.1")]
    [InlineData("(1+1)%", "0.02")]
    // Implicit multiplication
    [InlineData("2pi", "6.28318530717959")]
    [InlineData("2π", "6.28318530717959")]
    [InlineData("3(4+5)", "27")]
    [InlineData("(1+2)(3+4)", "21")]
    [InlineData("2sqrt(9)", "6")]
    [InlineData("2 e", "5.43656365691809")]
    // Separators: "." is the decimal point; "," groups thousands strictly, outside function arguments; "_" anywhere
    [InlineData("1,234,567.5 + 1", "1234568.5")]
    [InlineData("1,000 * 3", "3000")]
    [InlineData("1_000_000 * 2", "2000000")]
    [InlineData("max(1,234)", "234")]
    [InlineData("max((1,000), 2)", "1000")]
    [InlineData("min(1_000, 2,000)", "0")]
    // Scientific notation, hex and binary
    [InlineData("1e3 + 1", "1001")]
    [InlineData("2.5e-3*2", "0.005")]
    [InlineData("1E+2", "100")]
    [InlineData("0xff + 1", "256")]
    [InlineData("0XFF_FF", "65535")]
    [InlineData("0b1010", "10")]
    [InlineData("0b1111_0000", "240")]
    // Functions and constants
    [InlineData("sqrt(16)", "4")]
    [InlineData("sqrt(2)", "1.4142135623731")]
    [InlineData("abs(-5)", "5")]
    [InlineData("round(2.5)", "3")]
    [InlineData("round(-2.5)", "-3")]
    [InlineData("round(3.14159, 2)", "3.14")]
    [InlineData("floor(-2.5)", "-3")]
    [InlineData("ceil(2.1)", "3")]
    [InlineData("ceiling(2.1)", "3")]
    [InlineData("min(3, 1, 2)", "1")]
    [InlineData("max(3; 7)", "7")]
    [InlineData("log(1000)", "3")]
    [InlineData("log(8, 2)", "3")]
    [InlineData("ln(e)", "1")]
    [InlineData("LN(E^2)", "2")]
    [InlineData("pi", "3.14159265358979")]
    // Radians, with ° or deg for degrees
    [InlineData("sin(30°)", "0.5")]
    [InlineData("cos(60deg)", "0.5")]
    [InlineData("tan(45°)", "1")]
    [InlineData("sin(pi)", "0")]
    [InlineData("cos(pi)", "-1")]
    [InlineData("sin(pi/2)", "1")]
    // Big numbers: exact in decimal while they fit, then double
    [InlineData("2^64", "18446744073709551616")]
    [InlineData("2^90", "1237940039285380274899124224")]
    [InlineData("2^95 * 4", "1.58456325028529E+29")]
    [InlineData("2^100", "1.26765060022823E+30")]
    [InlineData("1e-20 * 1e-20", "1E-40")]
    [InlineData("0.1^20", "1E-20")]
    [InlineData("1e-13 + 0", "1E-13")]
    [InlineData("123456789 * 987654321", "121932631112635269")]
    [InlineData("0.000123456789012345678", "0.000123456789012346")]
    public void Evaluates(string text, string expected) => Assert.Equal(expected, Eval(text).Copy);

    [Theory]
    [InlineData("1/0", Calculator.ErrDivideByZero)]
    [InlineData("5 mod 0", Calculator.ErrDivideByZero)]
    [InlineData("5 % (2-2)", Calculator.ErrDivideByZero)]
    [InlineData("0^-1", Calculator.ErrDivideByZero)]
    [InlineData("2+", Calculator.ErrIncomplete)]
    [InlineData("(2+3", Calculator.ErrIncomplete)]
    [InlineData("()", Calculator.ErrIncomplete)]
    [InlineData("sqrt", Calculator.ErrIncomplete)]
    [InlineData("max(1,", Calculator.ErrIncomplete)]
    [InlineData("(2 3)", Calculator.ErrMissingOperator)]
    [InlineData("2+3)", Calculator.ErrUnmatchedParen)]
    [InlineData("2 3", Calculator.ErrMissingOperator)]
    [InlineData("foo(2)", Calculator.ErrUnknownName)]
    [InlineData("2 apples", Calculator.ErrUnknownName)]
    [InlineData("1,23", Calculator.ErrBadSeparator)]
    [InlineData("1234,567", Calculator.ErrBadSeparator)]
    [InlineData("1,2345", Calculator.ErrBadSeparator)]
    [InlineData("1,234,56", Calculator.ErrBadSeparator)]
    [InlineData("1.2.3", Calculator.ErrBadNumber)]
    [InlineData("0x", Calculator.ErrBadNumber)]
    [InlineData("0b102", Calculator.ErrBadNumber)]
    [InlineData("1e400", Calculator.ErrTooBig)]
    [InlineData("10^400", Calculator.ErrTooBig)]
    [InlineData("(-8)^(1/3)", Calculator.ErrNotReal)]
    [InlineData("ans + 1", Calculator.ErrNoAns)]
    [InlineData("5 of 3", Calculator.ErrOfNeedsPercent)]
    [InlineData("5 in furlongs", Calculator.ErrBadTarget)]
    [InlineData("5 in", Calculator.ErrBadTarget)]
    [InlineData("2.5 in hex", Calculator.ErrNotWhole)]
    [InlineData("max(1,2,3,4,5,6,7,8,9)", Calculator.ErrArguments)]
    [InlineData("round(1,2,3)", Calculator.ErrArguments)]
    [InlineData("2 # 3", Calculator.ErrUnexpected)]
    [InlineData("sqrt(-1)", "Square root of a negative number")]
    [InlineData("ln(0)", "ln needs a number above 0")]
    [InlineData("log(8, 1)", "log's base must be above 0 and not 1")]
    [InlineData("tan(90°)", "tan isn't defined there")]
    [InlineData("abs(1,2)", "abs takes one value")]
    [InlineData("sqrt 4", "Write sqrt(…)")]
    [InlineData("round(1.5, 16)", "round's places must be 0–15")]
    public void Errors_are_messages_not_exceptions(string text, string error)
    {
        var result = Calculator.Evaluate(text);
        Assert.False(result.Ok);
        Assert.Equal(error, result.Error);
        Assert.False(result.IsMath);
    }

    [Fact]
    public void Length_and_nesting_are_limited()
    {
        Assert.Equal(Calculator.ErrTooLong, Calculator.Evaluate(new string('1', Calculator.MaxLength + 1)).Error);
        Assert.Equal(Calculator.ErrTooDeep, Calculator.Evaluate(new string('(', 100) + "1" + new string(')', 100)).Error);
        Assert.Equal(Calculator.ErrTooDeep, Calculator.Evaluate(new string('-', 100) + "1").Error);
        Assert.Equal(Calculator.ErrTooDeep, Calculator.Evaluate(string.Join("^", Enumerable.Repeat("1", 100))).Error);
        Assert.Equal("1", Eval(new string('(', 30) + "1" + new string(')', 30)).Copy);
    }

    [Theory]
    [InlineData("255 in hex", "0xFF", "0xFF")]
    [InlineData("255 to HEX", "0xFF", "0xFF")]
    [InlineData("-255 in hex", "-0xFF", "-0xFF")]
    [InlineData("0xff in bin", "0b1111_1111", "0b11111111")]
    [InlineData("5 in binary", "0b101", "0b101")]
    [InlineData("0b1010 in dec", "10", "10")]
    [InlineData("2^70 in hex", "0x400000000000000000", "0x400000000000000000")]
    [InlineData("1.5GB in MB", "1,536 MB", "1536 MB")]
    [InlineData("1.5 gb to mb", "1,536 MB", "1536 MB")]
    [InlineData("3000 MB to GB", "2.9296875 GB", "2.9296875 GB")]
    [InlineData("1 GiB in KB", "1,048,576 KB", "1048576 KB")]
    [InlineData("1536 in KB", "1.5 KB", "1.5 KB")]
    [InlineData("1.5GB", "1.5 GB", "1.5 GB")]
    [InlineData("512 KiB + 512 KiB", "1 MB", "1 MB")]
    [InlineData("100 b", "100 bytes", "100 bytes")]
    [InlineData("2 TB / 4", "512 GB", "512 GB")]
    public void Converts(string text, string title, string copy)
    {
        var output = Eval(text);
        Assert.Equal(title, output.Title);
        Assert.Equal(copy, output.Copy);
    }

    [Fact]
    public void The_title_groups_digits_and_whole_numbers_get_hex_and_binary()
    {
        var product = Eval("12*7");
        Assert.Equal(("84", "84", "0x54", "0b1010100"), (product.Title, product.Copy, product.Hex, product.Bin));

        var million = Eval("1000*1000.5");
        Assert.Equal(("1,000,500", "1000500"), (million.Title, million.Copy));
        Assert.Equal("-0x54", Eval("-12*7").Hex);
        Assert.Equal("0xFFFFFFFFFFFFFFFF", Eval("2^64-1").Hex);
        Assert.Null(Eval("2^64").Hex);
        Assert.Null(Eval("1/3").Hex);
        Assert.Null(Eval("2^100").Bin);
        Assert.Equal("1,610,612,736 bytes", Eval("1.5GB").Bytes);
        Assert.Equal("101_0100", Calculator.GroupBinary("1010100"));
        Assert.Equal("1010", Calculator.GroupBinary("1010"));
    }

    [Theory]
    [InlineData("12*7", "12 × 7")]
    [InlineData("2pi", "2 × π")]
    [InlineData("-2^2", "-2^2")]
    [InlineData("max(1;2)", "max(1, 2)")]
    [InlineData("200+10%", "200 + 10%")]
    [InlineData("15%of 80", "15% of 80")]
    [InlineData("10%3", "10 mod 3")]
    [InlineData("1.5gb in mb", "1.5 GB in MB")]
    [InlineData("0xFF in BIN", "0xFF in bin")]
    [InlineData("sin(30deg)", "sin(30°)")]
    [InlineData("1,000/8", "1,000 ÷ 8")]
    public void The_expression_is_normalized_for_the_subtitle(string text, string expected)
    {
        var normalized = new System.Text.StringBuilder();
        Assert.True(Calculator.Evaluate(text, null, normalized).Ok);
        Assert.Equal(expected, normalized.ToString());
    }

    [Fact]
    public void Ans_is_the_previous_result()
    {
        Assert.Equal("42", Eval("ans*2", CalcValue.Of(21m)).Copy);
        Assert.Equal("1.5", Eval("ANS", CalcValue.Of(1.5m)).Copy);
    }

    [Theory]
    [InlineData("42", false)]
    [InlineData("-5", false)]
    [InlineData("1e5", false)]
    [InlineData("1,000", false)]
    [InlineData("1.5GB", false)]
    [InlineData("pi", false)]
    [InlineData("0xff", true)]
    [InlineData("1+1", true)]
    [InlineData("2pi", true)]
    [InlineData("sqrt(4)", true)]
    [InlineData("50%", true)]
    [InlineData("5 in hex", true)]
    public void Only_arithmetic_counts_as_math(string text, bool math) => Assert.Equal(math, Calculator.Evaluate(text).IsMath);

    [Theory]
    [InlineData("12*7", true)]
    [InlineData("12 * 7", true)]
    [InlineData("sqrt(2)", true)]
    [InlineData("0xff", true)]
    [InlineData("2pi", true)]
    [InlineData("1.5gb in mb", true)]
    [InlineData("200 + 10%", true)]
    [InlineData("12/7", true)]
    [InlineData("", false)]
    [InlineData("chrome", false)]
    [InlineData("pi", false)]
    [InlineData("42", false)]
    [InlineData("2026-12-07", false)]
    [InlineData("7/12/2026", false)]
    [InlineData(@"C:\temp", false)]
    [InlineData("a@b", false)]
    [InlineData("10:30", false)]
    [InlineData("\"5+5\"", false)]
    public void All_tries_only_text_that_looks_like_math(string text, bool expected) =>
        Assert.Equal(expected, Calculator.LooksLikeMath(text));

    [Fact]
    public void Typing_in_All_allocates_nothing_to_speak_of()
    {
        Calculator.Evaluate("(12*7 + sqrt(2)) % 5 in hex");
        Calculator.LooksLikeMath("chrome");
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            Calculator.LooksLikeMath("visual studio code");
            Calculator.Evaluate("(12*7 + sqrt(2)) * 5 - 1,000.5 ^ 2 / max(1, 2, 3)");
            Calculator.Evaluate("windows 11");
        }
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1024);
    }

    // ---- the provider ----

    private sealed class FakeClipboard : IClipboardWriter
    {
        public List<string> Log { get; } = [];
        public void SetText(string text) => Log.Add(text);
        public void SetImage(byte[] png) { }
        public void SetFiles(IReadOnlyList<string> paths) { }
    }

    private sealed class FakeInput(List<string> log) : IPasteInput
    {
        public IntPtr Foreground() => 42;
        public bool IsWindow(IntPtr hwnd) => true;
        public void SendPaste() => log.Add("ctrl+v");
    }

    private (CalculatorSearchProvider Provider, FakeClipboard Clipboard) Provider()
    {
        var clipboard = new FakeClipboard();
        var paster = new ClipboardPaster(clipboard, new FakeInput(clipboard.Log), _ => Task.CompletedTask);
        return (new CalculatorSearchProvider(paster, () => 42), clipboard);
    }

    private static SearchContext Context(string query, SearchScope scope = SearchScope.Calculator)
    {
        var parsed = Query.Parse(query);
        return new SearchContext(parsed.ToLower(), TestData.Snapshot(), NoRecents, AliasBook.NoHits, scope) { TypedText = parsed.Text };
    }

    [Fact]
    public void The_calculator_scope_shows_the_result_with_hex_and_binary()
    {
        var (provider, _) = Provider();
        var row = Assert.Single(provider.Search(Context("12*7")));
        Assert.True(row.Pinned);
        Assert.Equal("84", row.Item.Title);
        Assert.Equal("12 × 7 · 0x54 · 0b101_0100", row.Item.Subtitle);
        Assert.Equal(CalculatorSearchProvider.RowId, row.Item.Id);

        Assert.Equal("1.5 GB in MB · 1,610,612,736 bytes", Assert.Single(provider.Search(Context("1.5GB in MB"))).Item.Subtitle);
        Assert.Equal("255 in hex", Assert.Single(provider.Search(Context("255 in hex"))).Item.Subtitle);
        Assert.Equal("1 ÷ 3", Assert.Single(provider.Search(Context("1/3"))).Item.Subtitle);

        // A leading or trailing = (spreadsheet and pocket-calculator habits) is ignored.
        Assert.Equal("84", Assert.Single(provider.Search(Context("=12*7"))).Item.Title);
        Assert.Equal("84", Assert.Single(provider.Search(Context("12*7 ="))).Item.Title);
        Assert.True(CalculatorSearchProvider.IsRow(row.Item));
        Assert.True(CalculatorSearchProvider.IsRow(Assert.Single(provider.Search(Context("1/0"))).Item));
    }

    [Fact]
    public void A_bad_expression_shows_its_message_on_an_inert_row_in_the_scope_only()
    {
        var (provider, _) = Provider();
        var row = Assert.Single(provider.Search(Context("1/0")));
        Assert.Equal(Calculator.ErrDivideByZero, row.Item.Title);
        Assert.Equal("1/0", row.Item.Subtitle);
        Assert.True(Assert.Single(row.Item.Actions(default)).IsInert);

        Assert.Empty(provider.Search(Context("1/0", SearchScope.All)));
        Assert.Empty(provider.Search(Context("2+", SearchScope.All)));
    }

    [Theory]
    [InlineData("12*7", true)]
    [InlineData("12 * 7", true)]
    [InlineData("0xff", true)]
    [InlineData("200 + 10%", true)]
    [InlineData("42", false)]
    [InlineData("chrome", false)]
    [InlineData("windows 11", false)]
    [InlineData("7zip", false)]
    [InlineData("2026-12-07", false)]
    [InlineData("10gb", false)]
    [InlineData("*12*7", false)]
    [InlineData("12*7 @3", false)]
    [InlineData("12*7=", true)]
    public void Math_typed_in_All_gets_a_pinned_row(string query, bool shown)
    {
        var (provider, _) = Provider();
        var rows = provider.Search(Context(query, SearchScope.All)).ToList();
        Assert.Equal(shown, rows.Count == 1 && rows[0].Pinned);
        if (!shown) Assert.Empty(rows);
    }

    // Ordinary app, file and folder names with digits and operators: the pinned row must never push them down.
    [Theory]
    [InlineData("7-zip")]
    [InlineData("notepad++")]
    [InlineData("c++")]
    [InlineData("c#")]
    [InlineData("win32")]
    [InlineData("x64")]
    [InlineData("win-x64")]
    [InlineData("windows 10")]
    [InlineData("office 365")]
    [InlineData("1password")]
    [InlineData("3d builder")]
    [InlineData("4k video downloader")]
    [InlineData("mp3tag")]
    [InlineData("ffmpeg-6.1")]
    [InlineData("v1.2.3")]
    [InlineData("python 3.12")]
    [InlineData("net8.0-windows")]
    [InlineData("report_2024-q3")]
    [InlineData("file (1).txt")]
    [InlineData("img_1234.jpg")]
    [InlineData("a+b")]
    [InlineData("ui-2")]
    [InlineData("2fa")]
    [InlineData("h.264")]
    [InlineData("cs2")]
    [InlineData("site:example.com")]
    [InlineData(@"c:\win")]
    [InlineData(@"%temp%\x")]
    public void Names_with_digits_and_operators_get_no_pinned_row(string query)
    {
        var (provider, _) = Provider();
        Assert.Empty(provider.Search(Context(query, SearchScope.All)));
    }

    [Fact]
    public void Enter_copies_the_result_and_it_becomes_ans()
    {
        var (provider, clipboard) = Provider();
        Assert.Empty(provider.Search(Context("")));

        var actions = Assert.Single(provider.Search(Context("12*7"))).Item.Actions(default);
        Assert.Equal(["Copy result", "Paste into the previous window", "Copy expression", "Copy as hex", "Copy as binary"],
            actions.Select(a => a.Title));
        Assert.All(actions, a => Assert.True(a.Flags.HasFlag(ActionFlags.NoUsage)));
        Assert.Equal(KeyChord.CtrlEnter, actions[1].Shortcut);

        actions[0].Run!();
        Assert.Equal(["84"], clipboard.Log);
        Assert.Equal("84", Assert.Single(provider.Search(Context("ans"))).Item.Title);
        Assert.Equal("168", Assert.Single(provider.Search(Context("ans*2"))).Item.Title);

        // An empty = shows the previous result.
        var previous = Assert.Single(provider.Search(Context("")));
        Assert.Equal("84", previous.Item.Title);
        Assert.StartsWith("Previous result (ans)", previous.Item.Subtitle);
        Assert.Empty(provider.Search(Context("", SearchScope.All)));
    }

    [Fact]
    public async Task The_other_actions_copy_the_expression_hex_and_binary_and_paste()
    {
        var (provider, clipboard) = Provider();
        var actions = Assert.Single(provider.Search(Context("1,000 + 24"))).Item.Actions(default);
        await actions[2].Run!();
        await actions[3].Run!();
        await actions[4].Run!();
        await actions[1].Run!();
        Assert.Equal(["1,000 + 24", "0x400", "0b10000000000", "1024", "ctrl+v"], clipboard.Log);

        var fraction = Assert.Single(provider.Search(Context("1/4"))).Item.Actions(default);
        Assert.Equal(["Copy result", "Paste into the previous window", "Copy expression"], fraction.Select(a => a.Title));
        await fraction[0].Run!();
        Assert.Equal("0.25", clipboard.Log[^1]);
    }

    [Fact]
    public void In_the_search_the_row_answers_math_without_a_loose_suggestion_and_obeys_its_settings()
    {
        var usage = TestData.Usage(_dir);
        var engine = new SearchEngine([Provider().Provider], usage, _aliases, _settings);
        Assert.True(new LauncherSettings().Search.Providers.Calculator);
        Assert.Equal(1, new LauncherSettings().Search.SectionSizes.Calculator);

        Assert.Equal(["84"], engine.Search(Query.Parse("12 * 7"), TestData.Snapshot()).Select(r => r.Title));
        Assert.Equal(["84"], engine.Search(Query.Parse("12 * 7"), TestData.Snapshot(), SearchScope.Calculator).Select(r => r.Title));
        Assert.Contains(SearchScope.Calculator, engine.AvailableScopes());

        // 0 rows in All: only after =.
        Assert.True(_settings.Update(s => s.Search.SectionSizes.Calculator = 0));
        Assert.DoesNotContain(engine.Search(Query.Parse("12 * 7"), TestData.Snapshot()), r => r.Title == "84");
        Assert.Equal(["84"], engine.Search(Query.Parse("12*7"), TestData.Snapshot(), SearchScope.Calculator).Select(r => r.Title));

        Assert.True(_settings.Update(s => s.Search.Providers.Set(ProviderSwitches.CalculatorKey, false)));
        Assert.Empty(engine.Search(Query.Parse("12*7"), TestData.Snapshot(), SearchScope.Calculator));
        Assert.DoesNotContain(SearchScope.Calculator, engine.AvailableScopes());
    }
}
