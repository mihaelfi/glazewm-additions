using System.Windows.Input;

namespace GlazeLauncher;

[Flags]
internal enum ActionFlags
{
    None = 0,
    /// <summary>Needs a second press in the action list. Never runs from a shortcut on the result list.</summary>
    Confirm = 1,
    /// <summary>Shown in the danger colour (End task).</summary>
    Destructive = 2,
    /// <summary>Doesn't count towards frecency (Close, End task, Open file location).</summary>
    NoUsage = 4,
    /// <summary>Gives focus back to the window that was in front when the launcher opened.</summary>
    RestoreFocus = 8,
    /// <summary>The launcher stays open: afterwards it searches <see cref="ResultAction.ThenQuery"/> if set,
    /// otherwise it rebuilds the action list (e.g. after removing an alias).</summary>
    KeepOpen = 16,
    /// <summary>A row that only informs (e.g. why an alias can't be saved); Enter does nothing.</summary>
    Disabled = 32,
    /// <summary>A submenu whose rows have no shortcuts and cost something to build (Open with ›, which asks Windows):
    /// the footer and the shortcut lookup don't open it.</summary>
    NoShortcuts = 64,
    /// <summary>Runs while the launcher stays open and waits for it (a plugin's reply): on success the launcher closes
    /// (or, with <see cref="KeepOpen"/>, stays) and runs <see cref="ResultAction.Then"/>; an
    /// <see cref="ActionFailedException"/> keeps it open and shows the message on the row.</summary>
    WaitForReply = 128,
    /// <summary>A checklist row (Save project…): Enter checks or unchecks it and the list stays as it is, with its filter
    /// and the selection on the same row. Use with <see cref="KeepOpen"/>.</summary>
    Toggle = 256,
}

/// <summary>An action couldn't be done; the message is shown to the user on the result's row.</summary>
internal sealed class ActionFailedException(string message) : Exception(message);

/// <summary>
/// What a running action says about itself without throwing: a UAC prompt answered No (<see cref="Declined"/>), or a
/// target that was gone (<see cref="Failed"/>). <see cref="Actions"/> starts a box for each run; it flows into the
/// action's own tasks (also <c>Task.Run</c>), so the action marks it wherever it finds out, and the run isn't counted as a
/// use. Outside a run (tests calling an action directly) the calls do nothing.
/// </summary>
internal sealed class ActionOutcome
{
    private static readonly AsyncLocal<ActionOutcome?> Current = new();

    private volatile bool _declined, _failed;

    public bool Declined => _declined;
    public bool Failed => _failed;

    /// <summary>A new box for the run starting on this async flow.</summary>
    public static ActionOutcome Begin() => Current.Value = new ActionOutcome();

    /// <summary>The user declined (a UAC prompt): nothing happened, and nothing is learned.</summary>
    public static void Decline() { if (Current.Value is { } box) box._declined = true; }

    /// <summary>The action couldn't do it (its window or tab is gone), though it didn't throw.</summary>
    public static void Fail() { if (Current.Value is { } box) box._failed = true; }
}

/// <summary>A key with modifiers that runs an action without opening the action list.</summary>
internal readonly record struct KeyChord(Key Key, ModifierKeys Modifiers)
{
    public static readonly KeyChord CtrlEnter = new(Key.Enter, ModifierKeys.Control);
    /// <summary>Run as administrator, as in the Start menu.</summary>
    public static readonly KeyChord CtrlShiftEnter = new(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift);

    public static KeyChord CtrlDigit(int digit) => new(Key.D0 + digit, ModifierKeys.Control);

    /// <summary>Number-pad digits count as the digit keys; Alt is ignored (the launcher never sees it as a chord).</summary>
    public static KeyChord From(Key key, ModifierKeys modifiers)
    {
        if (key is >= Key.NumPad0 and <= Key.NumPad9) key = Key.D0 + (key - Key.NumPad0);
        return new KeyChord(key, modifiers & (ModifierKeys.Control | ModifierKeys.Shift));
    }

    public KeyChord WithoutShift => this with { Modifiers = Modifiers & ~ModifierKeys.Shift };

    /// <summary>The label; the record's generated ToString would print <see cref="WithoutShift"/> forever.</summary>
    public override string ToString() => Label;

    public string Label
    {
        get
        {
            var key = Key switch
            {
                Key.Enter => "↵",
                >= Key.D0 and <= Key.D9 => ((int)(Key - Key.D0)).ToString(),
                _ => Key.ToString(),
            };
            var prefix = (Modifiers.HasFlag(ModifierKeys.Control) ? "Ctrl+" : "") + (Modifiers.HasFlag(ModifierKeys.Shift) ? "Shift+" : "");
            return prefix + key;
        }
    }
}

/// <summary>
/// Something a result can do. Providers build these on demand (only for the selected result), so the
/// first one in a result's list is its default (Enter).
/// </summary>
/// <param name="Run">Null when the action only opens <paramref name="Children"/>.</param>
/// <param name="Shortcut">Runs it straight from the result list. Shift added to it runs <paramref name="Shifted"/>.</param>
/// <param name="Hint">Shown where the shortcut goes when the action has none of its own (e.g. "Ctrl+1‒9" on a submenu).</param>
/// <param name="Detail">Muted text after the title.</param>
/// <param name="Shifted">The variant run with Shift held (Shift+Enter, Ctrl+Shift+N), e.g. "stay on this workspace".</param>
/// <param name="UsageWorkspace">Workspace the frecency is recorded for; null means the current one.</param>
/// <param name="Input">Opens a text-entry level: the search box takes text (placeholder <paramref name="InputPlaceholder"/>)
/// and the rows are built from it as you type, e.g. "Add alias".</param>
/// <param name="ThenQuery">With <see cref="ActionFlags.KeepOpen"/>: the query the launcher shows afterwards.</param>
/// <param name="Glance">What Enter does, said short for the selected row's hint ("Switch to ws 31"); null uses the title.</param>
/// <param name="Then">With <see cref="ActionFlags.WaitForReply"/>: runs after the launcher has closed (focus a window).</param>
/// <param name="AlsoShortcut">A second chord that runs it, the one its kind of action has on every result
/// (<see cref="Chords"/>: Ctrl+C copies, Ctrl+Shift+E opens the file location). The footer shows only
/// <paramref name="Shortcut"/>; the action list shows both.</param>
/// <param name="Id">A stable name for what it does ("window.close"), independent of its wording: code that looks for an
/// action (plugins' built-ins, the <c>#</c> list, the footer, the feature catalog) uses it, never the title.</param>
/// <param name="BrowseFolder">Enter opens this folder for browsing inside the launcher instead of running anything (the
/// <c>#</c> list's Search inside this folder); Esc comes back to the list.</param>
/// <param name="CreditTo">The result a use of this action counts for, when it isn't the row it's on (an action of a row
/// combined into another, <see cref="ResultItem.CombinedWith"/>).</param>
internal sealed record ResultAction(
    string Title,
    string Glyph,
    Func<Task>? Run,
    KeyChord? Shortcut = null,
    Func<IReadOnlyList<ResultAction>>? Children = null,
    ActionFlags Flags = ActionFlags.None,
    string? Hint = null,
    string? Detail = null,
    string? ConfirmTitle = null,
    ResultAction? Shifted = null,
    string? UsageWorkspace = null,
    Func<string, IReadOnlyList<ResultAction>>? Input = null,
    string? InputPlaceholder = null,
    string? ThenQuery = null,
    string? Glance = null,
    Func<Task>? Then = null,
    string? Id = null,
    KeyChord? AlsoShortcut = null,
    string? BrowseFolder = null,
    ResultItem? CreditTo = null)
{
    public WmWindow? MoveSource { get; init; }

    /// <summary>With <see cref="ThenQuery"/>: the scope the launcher switches to first (a recent search run again); one that
    /// isn't offered now means All.</summary>
    public SearchScope? ThenScope { get; init; }

    /// <summary>With <see cref="ThenQuery"/>: once that search shows the result with this ID (<see cref="ResultItem.Id"/>),
    /// within a few seconds, its default action runs (Open again on a recent search).</summary>
    public string? ThenOpen { get; init; }

    public bool IsSubmenu => Run is null && (Children is not null || Input is not null);

    /// <summary>Does nothing on Enter: an informational row.</summary>
    public bool IsInert => Flags.HasFlag(ActionFlags.Disabled) || (Run is null && !IsSubmenu && BrowseFolder is null);

    /// <summary>Finds the action for a chord in a list and its submenus. With Shift held, an action whose
    /// shortcut lacks Shift runs its <see cref="Shifted"/> variant (or itself when it has none).</summary>
    public static ResultAction? Find(IReadOnlyList<ResultAction> actions, KeyChord chord, bool allowConfirm)
    {
        var exact = FindExact(actions, chord, allowConfirm, depth: 0);
        if (exact is not null || !chord.Modifiers.HasFlag(ModifierKeys.Shift)) return exact;
        var plain = FindExact(actions, chord.WithoutShift, allowConfirm, depth: 0);
        return plain?.Shifted ?? plain;
    }

    /// <summary>Enter in the action list: a chord with Ctrl (Ctrl+↵, Ctrl+Shift+↵) runs the level's action with that
    /// shortcut, as on the result list; plain ↵, Shift+↵ and a chord no action has run the highlighted row (or its
    /// Shift variant).</summary>
    public static ResultAction ForEnterInList(IReadOnlyList<ResultAction> level, ResultAction highlighted, ModifierKeys modifiers)
    {
        if ((modifiers & ~ModifierKeys.Shift) != ModifierKeys.None
            && Find(level, KeyChord.From(Key.Enter, modifiers), allowConfirm: false) is { } chosen)
            return chosen;
        return modifiers.HasFlag(ModifierKeys.Shift) && highlighted.Shifted is { } shifted ? shifted : highlighted;
    }

    private static ResultAction? FindExact(IReadOnlyList<ResultAction> actions, KeyChord chord, bool allowConfirm, int depth)
    {
        foreach (var action in actions)
        {
            if ((action.Shortcut == chord || action.AlsoShortcut == chord) && (allowConfirm || !action.Flags.HasFlag(ActionFlags.Confirm)))
                return action;
        }
        if (depth >= 2) return null;
        foreach (var action in actions)
        {
            if (action.Children is { } children && !action.Flags.HasFlag(ActionFlags.NoShortcuts)
                && FindExact(children(), chord, allowConfirm, depth + 1) is { } hit) return hit;
        }
        return null;
    }
}

/// <summary>What a result's actions are built for: the snapshot at open time, the resolved "@N" target and the search
/// box's text (the ranking actions' "for 'ch'").</summary>
internal readonly record struct ActionContext(WmSnapshot Wm, string? TargetWorkspace)
{
    public bool FreeWorkspace { get; init; }
    public string? Query { get; init; }
}

/// <summary>
/// The second-Enter confirmation on the result list (the action list has its own, per row). The first Enter on a result
/// whose action has <see cref="ActionFlags.Confirm"/> arms that result: it reads the action's
/// <see cref="ResultAction.ConfirmTitle"/> in the danger colour. Enter on the same result again runs it; anything else
/// (another key, another row, a new query or scope, the launcher closing) cancels.
/// </summary>
internal sealed class ResultConfirmation
{
    public ResultItem? Armed { get; private set; }

    /// <summary>The armed action's <see cref="ResultAction.Id"/>, when a shortcut (Ctrl+Delete) armed one that isn't the
    /// result's default: the second Enter runs that action, not the default.</summary>
    public string? ArmedActionId { get; private set; }

    /// <summary>What Enter on <paramref name="item"/> runs: the action a shortcut armed on it, else <paramref name="chosen"/>.</summary>
    public ResultAction For(ResultItem item, IReadOnlyList<ResultAction> actions, ResultAction chosen) =>
        ReferenceEquals(Armed, item) && ArmedActionId is { } id && actions.FirstOrDefault(a => a.Id == id) is { } armed ? armed : chosen;

    /// <summary>Enter on <paramref name="item"/> with <paramref name="action"/>: true when it should run now.</summary>
    public bool Press(ResultItem item, ResultAction action)
    {
        if (!action.Flags.HasFlag(ActionFlags.Confirm) || ReferenceEquals(Armed, item))
        {
            Cancel();
            return true;
        }
        Cancel();
        Armed = item;
        ArmedActionId = action.Id;
        item.ArmedTitle = ConfirmText.For(action);
        return false;
    }

    public void Cancel()
    {
        if (Armed is null) return;
        Armed.ArmedTitle = null;
        Armed = null;
        ArmedActionId = null;
    }

    /// <summary>The rows were rebuilt with the selection kept (a provider's late results): the same result, if it's still
    /// the selected one, stays armed; anything else cancels.</summary>
    public void Carry(ResultItem? selected)
    {
        if (Armed is not { } armed || ReferenceEquals(armed, selected)) return;
        var title = armed.ArmedTitle;
        var actionId = ArmedActionId;
        Cancel();
        if (selected is null || selected.Id != armed.Id) return;
        Armed = selected;
        ArmedActionId = actionId;
        selected.ArmedTitle = title;
    }
}
