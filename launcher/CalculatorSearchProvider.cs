using System.Text;

namespace GlazeLauncher;

/// <summary>
/// The calculator (the <c>=</c> scope, and math typed in All): one row with the result of <see cref="Calculator"/>. In
/// <c>=</c> a bad or unfinished expression shows its message on an inert row, and an empty query shows the previous
/// result (<c>ans</c>). In All the row is pinned on top only for text that is clearly math (an operator, a function,
/// <c>0x</c>, a conversion) and works out; a plain number or word, a date and errors show nothing. Enter copies the
/// result and closes; Ctrl+Enter pastes it into the window that was in front. Clipboard history records the copy only
/// while it's on (its listener sees the launcher's own copies like any other).
/// </summary>
internal sealed class CalculatorSearchProvider(ClipboardPaster paster, Func<IntPtr> previousWindow) : ISearchProvider
{
    public const string RowId = "calc:result";
    private const string ErrorRowId = "calc:error";
    private const string UsageKey = "calc";
    private const string CalculatorGlyph = "\uE8EF";
    private const string WarningGlyph = "\uE7BA";
    private const string CopyGlyph = "\uE8C8";
    private const string PasteGlyph = "\uE77F";

    /// <summary>The normalized text of the expression being shown; the search runs on the UI thread, one at a time.</summary>
    private readonly StringBuilder _normalized = new(64);

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Calculation;
    public string SettingKey => ProviderSwitches.CalculatorKey;

    /// <summary>The last result copied or pasted: <c>ans</c> in the next expression (this session only).</summary>
    internal CalcValue? Ans { get; private set; }

    /// <summary>The calculator's result or error row.</summary>
    public static bool IsRow(ResultItem? item) => item?.Id is RowId or ErrorRowId;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        bool all = context.Scope == SearchScope.All;
        if (all && (context.Query.WorkspaceToken is not null || context.Query.Loose)) yield break;
        var text = context.TypedText.Trim();
        // Habits from spreadsheets and pocket calculators: "=12*7" after the = chip, "12*7=".
        text = (all ? text.TrimEnd('=') : text.Trim('=')).Trim();
        if (all && !Calculator.LooksLikeMath(text)) yield break;

        if (text.Length == 0)
        {
            if (!all && Ans is { } ans) yield return new ProviderResult(AnsRow(ans), default, Pinned: true);
            yield break;
        }

        _normalized.Clear();
        var result = Calculator.Evaluate(text, Ans, _normalized);
        if (all && (!result.Ok || !result.IsMath)) yield break;
        var row = result.Ok ? ResultRow(text, result, _normalized.ToString()) : ErrorRow(text, result.Error!);
        yield return new ProviderResult(row, default, Pinned: true);
    }

    private ResultItem ResultRow(string typed, CalcResult result, string normalized)
    {
        var output = Calculator.Format(result);
        var subtitle = new StringBuilder(normalized);
        if (output.Bytes is { } bytes) subtitle.Append(" · ").Append(bytes);
        else if (result.Target == CalcTarget.Auto || result.Target == CalcTarget.Dec)
        {
            if (output.Hex is { } hex) subtitle.Append(" · ").Append(hex);
            if (output.Bin is { } bin) subtitle.Append(" · ").Append(GroupedBinary(bin));
        }
        var value = Calculator.Settle(result.Value);
        return new ResultItem
        {
            Id = RowId,
            Title = output.Title,
            Subtitle = subtitle.ToString(),
            Glyph = CalculatorGlyph,
            UsageKey = UsageKey,
            FixedTitleMatches = [],
            Actions = _ => ActionsFor(typed, output, value),
        };
    }

    private ResultItem AnsRow(CalcValue ans)
    {
        var output = Calculator.Format(new CalcResult(ans, null, 0, CalcTarget.Auto, 0, false, true));
        var subtitle = "Previous result (ans)";
        if (output.Hex is { } hex) subtitle += " · " + hex + " · " + GroupedBinary(output.Bin!);
        return new ResultItem
        {
            Id = RowId,
            Title = output.Title,
            Subtitle = subtitle,
            Glyph = CalculatorGlyph,
            UsageKey = UsageKey,
            FixedTitleMatches = [],
            Actions = _ => ActionsFor("ans", output, ans),
        };
    }

    private static ResultItem ErrorRow(string typed, string error) => new()
    {
        Id = ErrorRowId,
        Title = error,
        Subtitle = typed,
        Glyph = WarningGlyph,
        UsageKey = "",
        FixedTitleMatches = [],
        Actions = _ => [new ResultAction(error, WarningGlyph, null, Flags: ActionFlags.Disabled)],
    };

    /// <summary><c>-0b1010100</c> → <c>-0b101_0100</c>.</summary>
    private static string GroupedBinary(string bin)
    {
        int at = bin.IndexOf('b') + 1;
        return bin[..at] + Calculator.GroupBinary(bin[at..]);
    }

    /// <summary>Enter copies the result, Ctrl+Enter pastes it into the window that was in front; then the expression, and
    /// the hex and binary forms of a whole number. Nothing counts towards frecency.</summary>
    internal IReadOnlyList<ResultAction> ActionsFor(string typed, CalcOutput output, CalcValue value)
    {
        const ActionFlags flags = ActionFlags.NoUsage | ActionFlags.RestoreFocus;
        var list = new List<ResultAction>(5)
        {
            new("Copy result", CopyGlyph, () => Copy(output.Copy, value), Detail: output.Copy, Flags: flags, Glance: "Copy"),
            new("Paste into the previous window", PasteGlyph, () =>
            {
                Ans = value;
                return paster.PasteAsync(output.Copy, previousWindow());
            }, Shortcut: KeyChord.CtrlEnter, Flags: flags, Id: "calc.paste", AlsoShortcut: Chords.PlainPaste),
            new("Copy expression", CopyGlyph, () => Copy(typed, null), Detail: typed, Flags: flags),
        };
        if (output.Hex is { } hex) list.Add(new("Copy as hex", CopyGlyph, () => Copy(hex, value), Detail: hex, Flags: flags));
        if (output.Bin is { } bin) list.Add(new("Copy as binary", CopyGlyph, () => Copy(bin, value), Detail: bin, Flags: flags));
        return list;
    }

    private Task Copy(string text, CalcValue? value)
    {
        if (value is { } v) Ans = v;
        paster.Copy(text);
        return Task.CompletedTask;
    }
}
