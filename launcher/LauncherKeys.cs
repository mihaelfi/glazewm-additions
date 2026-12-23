using System.Windows.Input;

namespace GlazeLauncher;

/// <summary>What a key does inside the launcher (<see cref="MainWindow"/>.HandleKey runs it).</summary>
internal enum KeyCommand
{
    None,
    Escape,
    Settings,
    Help,
    BrowseSort,
    BrowseSortReverse,
    BrowseUp,
    BrowseWiden,
    SelectNext,
    SelectPrevious,
    NextScope,
    PreviousScope,
    BackToAll,
    PageDown,
    PageUp,
    Enter,
    Actions,
    Right,
    ActionsBack,
    RunRow,
    RunResult,
    ViewImage,
}

/// <summary>The launcher's state a key depends on. <paramref name="ImageRow"/>: the selected result is a clipboard
/// image.</summary>
internal readonly record struct KeyState(bool InActions, bool Browsing, bool QueryEmpty, bool CaretAtEnd, bool InScope, bool EmacsKeys,
    bool ImageRow = false, bool NumberedResults = false);

/// <summary>One key (or chord) and the command it runs when <paramref name="When"/> holds. <paramref name="AnyMods"/>: the
/// modifiers don't matter (↑, Enter, Esc); otherwise Ctrl and Shift must be exactly <paramref name="Mods"/>, and Alt is
/// ignored unless <paramref name="NoAlt"/> (AltGr arrives as Ctrl+Alt and types letters).</summary>
internal sealed record KeyBinding(Key Key, ModifierKeys Mods, KeyCommand Command, Func<KeyState, bool>? When = null,
    bool AnyMods = false, bool NoAlt = false)
{
    public bool Matches(Key key, ModifierKeys mods, KeyState state)
    {
        if (key != Key) return false;
        if (NoAlt && mods.HasFlag(ModifierKeys.Alt)) return false;
        if (!AnyMods && (mods & (ModifierKeys.Control | ModifierKeys.Shift)) != Mods) return false;
        return When?.Invoke(state) ?? true;
    }

    /// <summary>As a keycap text ("Ctrl+Shift+Tab", "↑").</summary>
    public string Label => (Mods.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (Mods.HasFlag(ModifierKeys.Shift) ? "Shift+" : "")
        + LauncherKeys.KeyName(Key);
}

/// <summary>One line of the in-launcher key list. <paramref name="Bindings"/> are the keys <c>HandleKey</c> runs for it; an
/// entry without any is done by the selected result's actions (its chord, <see cref="Chords"/>) or is something to type.
/// <paramref name="Shown"/> overrides the keycaps shown (a range: "Ctrl+0–9"); <paramref name="Footer"/> is its short footer
/// text ("Ctrl+Tab scope").</summary>
internal sealed record LauncherKey(string Id, string Title, IReadOnlyList<KeyBinding> Bindings, IReadOnlyList<string>? Shown = null,
    string? Footer = null, bool EmacsOnly = false)
{
    public IReadOnlyList<string> Combos => Shown ?? Bindings.Select(b => b.Label).Distinct().ToList();
}

/// <summary>
/// The chords results' actions use: each means one thing on every kind of result (the action that has it may differ, its
/// meaning shouldn't). Providers take them from here; the footer, the Keys list and Help name them from here.
/// </summary>
internal static class Chords
{
    /// <summary>Ctrl+↵: the result's second action (new window, bring here, …).</summary>
    public static readonly KeyChord Alternate = KeyChord.CtrlEnter;
    /// <summary>Ctrl+Shift+↵: as administrator.</summary>
    public static readonly KeyChord Admin = KeyChord.CtrlShiftEnter;
    /// <summary>Ctrl+C with no text selected in the search box: copy the result's main text.</summary>
    public static readonly KeyChord Copy = new(Key.C, ModifierKeys.Control);
    /// <summary>Ctrl+Shift+E: open the file location in Explorer.</summary>
    public static readonly KeyChord Location = new(Key.E, ModifierKeys.Control | ModifierKeys.Shift);
    /// <summary>Ctrl+Shift+C: a shell (terminal) there.</summary>
    public static readonly KeyChord Shell = new(Key.C, ModifierKeys.Control | ModifierKeys.Shift);
    /// <summary>Ctrl+Shift+V: paste as plain text (clipboard entries).</summary>
    public static readonly KeyChord PlainPaste = new(Key.V, ModifierKeys.Control | ModifierKeys.Shift);
    /// <summary>Ctrl+W: close the window or tab.</summary>
    public static readonly KeyChord Close = new(Key.W, ModifierKeys.Control);
    /// <summary>Ctrl+Delete: remove it from a list (a clipboard entry, Recent).</summary>
    public static readonly KeyChord Remove = new(Key.Delete, ModifierKeys.Control);

    private static readonly HashSet<string> LocationIds = ["path.location", "app.location", "window.location", "process.location"];

    /// <summary>Gives a result's actions the chords every kind shares, where nothing there uses them already: Ctrl+C on
    /// the first copy row, Ctrl+Shift+E on Open file location. Added as <see cref="ResultAction.AlsoShortcut"/>, so the
    /// footer stays as it was.</summary>
    public static IReadOnlyList<ResultAction> WithShared(IReadOnlyList<ResultAction> actions)
    {
        int copy = Uses(actions, Copy) ? -1 : IndexOf(actions, a => a.Glyph == Glyphs.Copy && !a.Flags.HasFlag(ActionFlags.Confirm));
        int location = Uses(actions, Location) ? -1 : IndexOf(actions, a => a.Id is { } id && LocationIds.Contains(id));
        if (copy < 0 && location < 0) return actions;
        var list = actions.ToList();
        if (copy >= 0) list[copy] = list[copy] with { AlsoShortcut = Copy };
        if (location >= 0) list[location] = list[location] with { AlsoShortcut = Location };
        return list;
    }

    private static bool Uses(IReadOnlyList<ResultAction> actions, KeyChord chord) =>
        actions.Any(a => a.Shortcut == chord || a.AlsoShortcut == chord);

    private static int IndexOf(IReadOnlyList<ResultAction> actions, Func<ResultAction, bool> match)
    {
        for (int i = 0; i < actions.Count; i++)
            if (!actions[i].IsInert && actions[i].Run is not null && match(actions[i])) return i;
        return -1;
    }
}

/// <summary>
/// The keys inside the launcher, in one table: <c>MainWindow.HandleKey</c> asks <see cref="Match"/> what a key does, the
/// Keys cheat sheet (<see cref="KeyCatalog.InLauncher"/>) and Help list <see cref="All"/>, and the footer takes its fixed
/// parts from <see cref="Footer"/>. A key added here is handled, listed and hinted at once.
/// </summary>
internal static class LauncherKeys
{
    private static Func<KeyState, bool> Not(Func<KeyState, bool> f) => s => !f(s);
    private static readonly Func<KeyState, bool> Browsing = s => s.Browsing && !s.InActions;

    private static KeyBinding Any(Key key, KeyCommand command, Func<KeyState, bool>? when = null) =>
        new(key, ModifierKeys.None, command, when, AnyMods: true);
    private static KeyBinding Ctrl(Key key, KeyCommand command, Func<KeyState, bool>? when = null, bool shift = false) =>
        new(key, ModifierKeys.Control | (shift ? ModifierKeys.Shift : ModifierKeys.None), command, when);

    // ---- keys HandleKey runs, in the order it tries them ----

    public static readonly LauncherKey EmacsDown = new("selection.emacsDown", "Move the selection down",
        [Emacs(Key.J, KeyCommand.SelectNext), Emacs(Key.N, KeyCommand.SelectNext)], EmacsOnly: true);
    public static readonly LauncherKey EmacsUp = new("selection.emacsUp", "Move the selection up",
        [Emacs(Key.P, KeyCommand.SelectPrevious), Emacs(Key.U, KeyCommand.SelectPrevious)], EmacsOnly: true);

    /// <summary>Ctrl+J / N / P / U (<c>navigation.emacsKeys</c>): Ctrl alone, so Ctrl+Shift+N, AltGr and the like stay free.</summary>
    private static KeyBinding Emacs(Key key, KeyCommand command) => new(key, ModifierKeys.Control, command, s => s.EmacsKeys, NoAlt: true);
    public static readonly LauncherKey Escape = new("escape", "Back a level, or close", [Any(Key.Escape, KeyCommand.Escape)],
        Footer: "Esc close");
    public static readonly LauncherKey Settings = new("settings", "Launcher settings", [Ctrl(Key.OemComma, KeyCommand.Settings)],
        Shown: ["Ctrl+,"]);
    public static readonly LauncherKey Help = new("help", "Help: search what the launcher can do (again: back where you were)",
        [new(Key.F1, ModifierKeys.None, KeyCommand.Help)], Footer: "F1 help");
    public static readonly LauncherKey BrowseSort = new("browse.sort", "Sort / reverse the sort while browsing",
        [Ctrl(Key.S, KeyCommand.BrowseSort, Browsing), Ctrl(Key.S, KeyCommand.BrowseSortReverse, Browsing, shift: true)]);
    public static readonly LauncherKey BrowseUp = new("browse.up", "Up a folder while browsing",
        [Any(Key.Left, KeyCommand.BrowseUp, s => Browsing(s) && s.QueryEmpty), Any(Key.Back, KeyCommand.BrowseUp, s => Browsing(s) && s.QueryEmpty)],
        Shown: ["←", "Bksp"]);
    public static readonly LauncherKey BrowseWiden = new("browse.widen", "Search all files for the text instead of this folder (while browsing)",
        [Ctrl(Key.F, KeyCommand.BrowseWiden, Browsing)], Footer: "Ctrl+F all files");
    public static readonly LauncherKey Select = new("selection.move", "Move the selection",
        [Any(Key.Down, KeyCommand.SelectNext), Any(Key.Up, KeyCommand.SelectPrevious)], Shown: ["↑", "↓", "Tab", "Shift+Tab"]);
    public static readonly LauncherKey Scope = new("scope.cycle", "Next / previous scope",
        [Ctrl(Key.Tab, KeyCommand.NextScope), Ctrl(Key.Tab, KeyCommand.PreviousScope, shift: true)], Footer: "Ctrl+Tab scope");
    public static readonly LauncherKey Tab = new("selection.tab", "Move the selection (Tab)",
        [new(Key.Tab, ModifierKeys.None, KeyCommand.SelectNext), new(Key.Tab, ModifierKeys.Shift, KeyCommand.SelectPrevious)]);
    public static readonly LauncherKey BackToAll = new("scope.all", "Back to All (in an empty search box)",
        [Any(Key.Back, KeyCommand.BackToAll, s => s.InScope && !s.InActions && !s.Browsing && s.QueryEmpty)], Shown: ["Bksp"],
        Footer: "Backspace all results");
    public static readonly LauncherKey Page = new("selection.page", "Move the selection by a page",
        [Any(Key.PageUp, KeyCommand.PageUp), Any(Key.PageDown, KeyCommand.PageDown)], Shown: ["PgUp", "PgDn"]);
    public static readonly LauncherKey Run = new("run", "Run the selected result's default action", [Any(Key.Enter, KeyCommand.Enter)],
        Shown: ["Enter"]);
    public static readonly LauncherKey Actions = new("actions", "Actions for the selected result",
        [Ctrl(Key.K, KeyCommand.Actions)], Shown: ["Ctrl+K", "→"], Footer: "Ctrl+K actions");
    public static readonly LauncherKey Right = new("right", "Browse a folder inside the launcher (other results: their actions)",
        [new(Key.Right, ModifierKeys.None, KeyCommand.Right, s => s.CaretAtEnd), new(Key.Right, ModifierKeys.Shift, KeyCommand.Right, s => s.CaretAtEnd)],
        Shown: ["→"]);
    public static readonly LauncherKey ActionsBack = new("actions.back", "Back out of the action list (in an empty box)",
        [Any(Key.Left, KeyCommand.ActionsBack, s => s.InActions && s.QueryEmpty)], Shown: ["←"], Footer: "← back");

    public static readonly LauncherKey RunResult = new("results.number", "Hold Ctrl to number results, then press a digit (when Numbered results is on)",
        [.. Enumerable.Range(0, 10).SelectMany(d => new[] { Key.D0 + d, Key.NumPad0 + d })
            .SelectMany(key => new[] { ModifierKeys.Control, ModifierKeys.Control | ModifierKeys.Shift }
                .Select(mods => new KeyBinding(key, mods, KeyCommand.RunResult, s => s.NumberedResults && !s.InActions, NoAlt: true)))],
        Shown: ["Ctrl+1–9", "Ctrl+0"]);

    /// <summary>Ctrl+1…9 / Ctrl+0 inside the action list (number-pad digits too, with or without Shift).</summary>
    public static readonly LauncherKey RunRow = new("actions.row", "In the actions: run row N (Shift: its Shift variant)",
        [.. Enumerable.Range(0, 10).SelectMany(d => new[]
        {
            Ctrl(Key.D0 + d, KeyCommand.RunRow, s => s.InActions), Ctrl(Key.D0 + d, KeyCommand.RunRow, s => s.InActions, shift: true),
            Ctrl(Key.NumPad0 + d, KeyCommand.RunRow, s => s.InActions), Ctrl(Key.NumPad0 + d, KeyCommand.RunRow, s => s.InActions, shift: true),
        })], Shown: ["Ctrl+0–9"], Footer: "Ctrl+1‒0 row");

    /// <summary>Save project…'s checklist (done by its rows: <see cref="ActionFlags.Toggle"/> and Save checked's chord).</summary>
    public static readonly LauncherKey Checklist = new("project.checklist",
        "In Save project…'s checklist: Enter checks or unchecks a row, Ctrl+Enter saves the checked ones, Esc goes back", [],
        Shown: ["Enter", "Ctrl+Enter", "Esc"], Footer: "↵ check   Ctrl+↵ save checked   Esc back");

    /// <summary>Space on a clipboard image with an empty search box (with text in the box, Space types a space); Ctrl+↵ is
    /// the image's View large action.</summary>
    public static readonly LauncherKey ViewImage = new("clipboard.viewImage",
        "Show a clipboard image large (Space in an empty box, or Ctrl+Enter; in it: wheel, + and − zoom, 1 actual size, 0 fit, Esc closes)",
        [new(Key.Space, ModifierKeys.None, KeyCommand.ViewImage, s => s.ImageRow && s.QueryEmpty && !s.InActions && !s.Browsing)],
        Shown: ["Space", "Ctrl+Enter"], Footer: "Space view large");

    /// <summary>The order <c>HandleKey</c> tries them in (the first match wins).</summary>
    internal static readonly LauncherKey[] Handled =
        [EmacsDown, EmacsUp, Escape, Settings, Help, BrowseSort, BrowseUp, BrowseWiden, Select, Scope, Tab, BackToAll, Page, Run, Actions, Right,
            ActionsBack, RunRow, RunResult, ViewImage];

    /// <summary>What <paramref name="key"/> does in <paramref name="state"/>; <see cref="KeyCommand.None"/> when the
    /// table has nothing (a Ctrl chord then goes to the selected result's actions; anything else to the search box).</summary>
    public static KeyCommand Match(Key key, ModifierKeys mods, KeyState state)
    {
        foreach (var entry in Handled)
            foreach (var binding in entry.Bindings)
                if (binding.Matches(key, mods, state)) return binding.Command;
        return KeyCommand.None;
    }

    // ---- what results' actions do with a chord (TryShortcut finds the action) ----

    public static readonly LauncherKey Alternate = new("chord.alternate", "Its second action (new window, bring here, shell here, view an image large, …)", [],
        Shown: [Words(Chords.Alternate)]);
    public static readonly LauncherKey ConsistentAlternate = new("chord.alternate",
        "Open another one: a new window or tab (on a window: bring it to this workspace; on a clipboard image: view it large)", [],
        Shown: [Words(Chords.Alternate)]);
    public static readonly LauncherKey Stay = new("chord.stay", "Stay on this workspace, or open in a new window", [], Shown: ["Shift+Enter"]);
    public static readonly LauncherKey Admin = new("chord.admin", "Run as administrator", [], Shown: [Words(Chords.Admin)]);
    public static readonly LauncherKey Workspace = new("chord.workspace", "Send to workspace N when Numbered results is off (Shift stays here)", [], Shown: ["Ctrl+0–9"]);
    public static readonly LauncherKey Close = new("chord.close", "Close the selected window", [], Shown: [Words(Chords.Close)]);
    public static readonly LauncherKey Remove = new("chord.remove", "Remove it from a list: a clipboard entry, or a home screen row from Recent", [], Shown: ["Ctrl+Del"]);
    public static readonly LauncherKey CopyMain = new("chord.copy", "Copy the result's path, address or value (no text selected in the box)", [],
        Shown: [Words(Chords.Copy)]);
    public static readonly LauncherKey LocationKey = new("chord.location", "Open its file location in Explorer", [], Shown: [Words(Chords.Location)]);
    public static readonly LauncherKey ShellKey = new("chord.shell", "Open a shell (terminal) in its folder", [], Shown: [Words(Chords.Shell)]);
    public static readonly LauncherKey PlainPaste = new("chord.plainPaste", "Paste a clipboard entry as plain text", [],
        Shown: [Words(Chords.PlainPaste)]);
    public static readonly LauncherKey CopySelection = new("chord.copySelection",
        "Copy part of a clipboard entry: select it in the preview with the mouse, then Ctrl+C (Ctrl+K: Paste selection)", [],
        Shown: [Words(Chords.Copy)], Footer: "Ctrl+C copy selection");

    // ---- things to type ----

    public static readonly LauncherKey Loose = new("syntax.loose",
        "Loose search: any word order, looser matching (type * first, also after a scope's prefix)", [], Shown: [Query.LoosePrefix.ToString()]);
    public static readonly LauncherKey FrontWindow = new("syntax.front",
        "Actions for the window that was in front (type # first, #@ to choose, #3 or #@3 to move, #@free for empty)", [], Shown: [FrontWindowSource.Prefix.ToString()]);
    public static readonly LauncherKey FreeWorkspace = new("syntax.free",
        "Open an app or a new window on a free workspace on this monitor (Shift to stay here)", [], Shown: ["@free"]);
    public static readonly LauncherKey OnWorkspace = new("syntax.workspace",
        "Open the result on workspace N, or move a window there (type @3 after the text)", [], Shown: ["@N"]);
    public static readonly LauncherKey WebSearch = new("syntax.web", "Search the web for the text (type ?? first)", [], Shown: ["??"]);
    public static readonly LauncherKey Path = new("syntax.path", @"Go to a path (type C:\, \\server, .\, %VAR% or ~ first)", [],
        Shown: ["\\", "\\\\", ".\\"]);

    /// <summary>Every in-launcher line, in the cheat sheet's order. Scope prefixes come from <see cref="Scopes.List"/> and
    /// plugins' declared shortcuts from <paramref name="pluginKeys"/>.</summary>
    public static IEnumerable<LauncherKey> All(bool emacsKeys, IEnumerable<(string Title, string Keys)>? pluginKeys = null,
        bool consistent = false)
    {
        yield return Run;
        yield return consistent ? ConsistentAlternate : Alternate;
        yield return Stay;
        yield return Admin;
        yield return Actions;
        yield return RunResult;
        yield return Workspace;
        yield return RunRow;
        yield return Checklist;
        yield return Close;
        yield return Remove;
        yield return CopyMain;
        yield return LocationKey;
        yield return ShellKey;
        yield return PlainPaste;
        yield return CopySelection;
        yield return ViewImage;
        yield return Select;
        if (emacsKeys)
        {
            yield return EmacsDown;
            yield return EmacsUp;
        }
        yield return Page;
        yield return Scope;
        foreach (var (prefix, placeholder) in Scopes.List.Select(s => (s.Prefix, s.Placeholder)))
            if (prefix is { } p)
                yield return new LauncherKey("scope." + p, $"{placeholder.TrimEnd('…', '.')} (type {p} first)", [], Shown: [p.ToString()]);
        yield return Loose;
        yield return FrontWindow;
        yield return OnWorkspace;
        yield return FreeWorkspace;
        yield return WebSearch;
        yield return Path;
        yield return BackToAll;
        yield return Right;
        yield return ActionsBack;
        yield return BrowseUp;
        yield return BrowseSort;
        yield return BrowseWiden;
        yield return Settings;
        yield return Help;
        yield return Escape;
        foreach (var (title, keys) in pluginKeys ?? [])
            yield return new LauncherKey("plugin." + keys, title, [], Shown: [keys]);
    }

    /// <summary>The footer's fixed parts.</summary>
    public static string ScopeHint => Footer(Scope);
    public static string CloseHint => Footer(Escape);
    public const string BackHint = "Esc back";
    /// <summary>Esc and ← both go back (the action list with an empty box): one hint, not two.</summary>
    public const string BothBackHint = "Esc ← back";
    public static string ActionsHint => Footer(Actions);
    public static string LeftBackHint => Footer(ActionsBack);
    public static string RowHint => Footer(RunRow);
    public static string AllHint => Footer(BackToAll);

    /// <summary>An entry by its id (any state, every scope prefix), or null.</summary>
    public static LauncherKey? ById(string id) => All(emacsKeys: true).Concat(Handled).FirstOrDefault(k => k.Id == id);

    /// <summary>An entry's footer text ("Ctrl+Tab scope"), or its first keycap and title.</summary>
    public static string Footer(LauncherKey entry) => entry.Footer ?? $"{entry.Combos[0]} {entry.Title}";

    /// <summary>A chord written as a key list for the cheat sheet ("Ctrl+Shift+Enter").</summary>
    public static string Words(KeyChord chord) =>
        (chord.Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (chord.Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "")
        + KeyName(chord.Key);

    internal static string KeyName(Key key) => key switch
    {
        Key.Enter => "Enter",
        Key.Escape => "Esc",
        Key.Up => "↑",
        Key.Down => "↓",
        Key.Left => "←",
        Key.Right => "→",
        Key.Back => "Bksp",
        Key.Delete => "Del",
        Key.PageUp => "PgUp",
        Key.PageDown => "PgDn",
        Key.OemComma => ",",
        Key.Space => "Space",
        >= Key.D0 and <= Key.D9 => ((int)(key - Key.D0)).ToString(),
        >= Key.NumPad0 and <= Key.NumPad9 => ((int)(key - Key.NumPad0)).ToString(),
        _ => key.ToString(),
    };
}
