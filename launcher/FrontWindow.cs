namespace GlazeLauncher;

/// <summary>One item selected in Explorer. <paramref name="IsFolder"/>: a real folder (not a .zip, which Explorer also
/// calls a folder).</summary>
internal sealed record ExplorerItem(string Path, bool IsFolder);

/// <summary>What an Explorer window in front shows: its active tab's folder and the items selected in it (at most
/// <see cref="FrontWindowSource.SelectionCap"/>; <paramref name="SelectedCount"/> is how many there were).</summary>
internal sealed record ExplorerContext(string Folder, string Name, IReadOnlyList<ExplorerItem> Selected, int SelectedCount)
{
    public bool IsShellOnly => Folder.StartsWith("::", StringComparison.Ordinal);
    public bool IsNetwork => Folder.StartsWith(@"\\", StringComparison.Ordinal);
}

/// <summary>
/// The window that was in front when the launcher opened (<see cref="MainWindow.PreviousForeground"/>), with what the
/// launcher read about it then. GlazeWM's view of it (<see cref="Managed"/>) comes from the snapshot the actions are built
/// for, so a refresh after opening is seen.
/// </summary>
/// <param name="IsExplorerFolder">A File Explorer folder window (<c>CabinetWClass</c>): <see cref="Explorer"/> follows.</param>
/// <param name="IsTopmost">The window has <c>WS_EX_TOPMOST</c>. GlazeWM 3.10.1 keeps a window "shown on top" that way but
/// reports <c>shownOnTop: false</c> in its state, so this is how "Stop keeping on top" is known.</param>
internal sealed record FrontWindow(IntPtr Hwnd, string Title, string ProcessName, string? ExePath, bool IsExplorerFolder,
    bool IsTopmost = false)
{
    /// <summary>The Explorer window's folder and selection, once read (null before, or for other windows).</summary>
    public ExplorerContext? Explorer { get; init; }

    public long Handle => Hwnd.ToInt64();

    /// <summary>The name used in row titles: the process name ("notepad"), or the title for a nameless process.</summary>
    public string AppName => ProcessName.Length > 0 ? ProcessName : Title;

    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? AppName : Title;

    /// <summary>The window as GlazeWM manages it; null when it doesn't (ignored, a popup, GlazeWM not running).</summary>
    public WmWindow? Managed(WmSnapshot wm)
    {
        foreach (var window in wm.Windows)
            if (window.Handle == Handle) return window;
        return null;
    }

    /// <summary>GlazeWM's window, or a stand-in with no ID for the actions that only need the handle (End task, the
    /// administrator rows).</summary>
    public WmWindow AsWindow(WmSnapshot wm) => Managed(wm) ?? new WmWindow("", Handle, Title, ProcessName, null, false);
}

/// <summary>The Win32 facts <see cref="FrontWindowSource.Resolve"/> needs (a fake in tests).</summary>
internal interface IWindowFacts
{
    bool Exists(IntPtr hwnd);
    string ClassName(IntPtr hwnd);
    int ProcessId(IntPtr hwnd);
    string Title(IntPtr hwnd);
    string? ExePath(IntPtr hwnd);
    bool IsTopmost(IntPtr hwnd);
    int OwnProcessId { get; }
}

/// <summary>Reads only what Windows itself keeps about a window, never asking the window (no WM_GETTEXT and no
/// AttachThreadInput), so a busy or hung app can't hold the caller.</summary>
internal sealed class Win32WindowFacts : IWindowFacts
{
    public bool Exists(IntPtr hwnd) => Native.IsWindow(hwnd);
    public string ClassName(IntPtr hwnd) => Native.ClassName(hwnd);

    public int ProcessId(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return (int)pid;
    }

    public string Title(IntPtr hwnd) => Native.StoredWindowText(hwnd);
    public string? ExePath(IntPtr hwnd) => Native.ProcessExePath(hwnd);
    public bool IsTopmost(IntPtr hwnd) => Native.IsTopmost(hwnd);
    public int OwnProcessId => Environment.ProcessId;
}

/// <summary>
/// Keeps the window that was in front when the launcher opened and gives its result row: the <c>#</c> prefix opens its
/// action list, the home screen can show it (<c>frontWindow.homeRow</c>), and <c>@N</c> offers to move it. For an Explorer
/// window it reads the folder and selection in the background (<see cref="Changed"/> says when they arrive).
/// </summary>
internal sealed class FrontWindowSource(Actions actions, Func<FrontWindowSettings> settings, IWindowFacts facts,
    Func<long, Task<ExplorerContext?>>? readExplorer = null)
{
    public const char Prefix = '#';
    public const int SelectionCap = 500;

    /// <summary>Not a window to act on: the desktop, the taskbars, Start and search.</summary>
    private static readonly HashSet<string> ShellClasses = new(StringComparer.Ordinal)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
    };

    private FrontWindow? _current;
    private long _version;
    private readonly Lock _gate = new();

    /// <summary>The <c>#</c> prefix, Alt+Shift+N inside the launcher and the <c>@N</c> row.</summary>
    public bool Enabled => settings().Enabled;

    /// <summary>The "This window" row at the top of the home screen.</summary>
    public bool HomeRow => settings().HomeRow;

    public FrontWindow? Current => Volatile.Read(ref _current);

    /// <summary>The Explorer folder and selection arrived (any thread).</summary>
    public event Action? Changed;

    /// <summary>A capture that took longer than <see cref="CaptureWait"/> finished after the launcher opened (any thread).</summary>
    public event Action? Resolved;

    /// <summary>How long opening the launcher waits for the window's facts. They are read without asking the window
    /// (<see cref="Win32WindowFacts"/>), normally in well under a millisecond; when the PC is busy the row follows.</summary>
    public static readonly TimeSpan CaptureWait = TimeSpan.FromMilliseconds(30);

    /// <summary>Takes the window in front as the launcher opens; null when there's none to act on, or while its facts are
    /// still being read (on a worker thread, so a slow read never holds the opening launcher; <see cref="Resolved"/>).</summary>
    public FrontWindow? Capture(IntPtr hwnd)
    {
        long version;
        lock (_gate)
        {
            version = ++_version;
            Volatile.Write(ref _current, null);
        }
        var read = Task.Run(() =>
        {
            try { return Resolve(hwnd, facts); }
            catch (Exception e)
            {
                Log.Info($"front window: {e.Message}");
                return null;
            }
        });
        if (read.Wait(CaptureWait)) return Take(read.Result, version);

        Log.Info($"front window: not read within {CaptureWait.TotalMilliseconds:0} ms; its row follows");
        _ = read.ContinueWith(done =>
        {
            if (Take(done.Result, version) is not null) Resolved?.Invoke();
        }, TaskScheduler.Default);
        return null;
    }

    private FrontWindow? Take(FrontWindow? front, long version)
    {
        lock (_gate)
        {
            if (_version != version) return null;
            Volatile.Write(ref _current, front);
        }
        if (front is { IsExplorerFolder: true } && readExplorer is not null) _ = ReadExplorerAsync(front, version);
        return front;
    }

    private async Task ReadExplorerAsync(FrontWindow front, long version)
    {
        ExplorerContext? context;
        try { context = await readExplorer!(front.Handle); }
        catch (Exception e)
        {
            Log.Info($"front window: reading Explorer failed: {e.Message}");
            return;
        }
        if (context is null || Interlocked.Read(ref _version) != version) return;
        Volatile.Write(ref _current, front with { Explorer = context });
        Changed?.Invoke();
    }

    internal static FrontWindow? Resolve(IntPtr hwnd, IWindowFacts facts)
    {
        if (hwnd == IntPtr.Zero || !facts.Exists(hwnd)) return null;
        var className = facts.ClassName(hwnd);
        if (ShellClasses.Contains(className)) return null;
        int pid = facts.ProcessId(hwnd);
        if (pid == 0 || pid == facts.OwnProcessId) return null;
        var exe = facts.ExePath(hwnd);
        var process = exe is null ? "" : Path.GetFileNameWithoutExtension(exe);
        return new FrontWindow(hwnd, facts.Title(hwnd), process, exe, className == "CabinetWClass", facts.IsTopmost(hwnd));
    }

    /// <summary>The row for the window in front: Enter opens its actions. Null when there's none.</summary>
    public ResultItem? Item(WmSnapshot wm)
    {
        if (Current is not { } front) return null;
        var window = front.Managed(wm);
        return new ResultItem
        {
            Target = ResultTarget.Window,
            Id = "front:" + front.Handle,
            Title = front.DisplayTitle,
            Subtitle = "This window · " + front.AppName + (front.Explorer is { } explorer && explorer.SelectedCount > 0
                ? $" · {explorer.SelectedCount} selected" : ""),
            Badge = window?.WorkspaceName is { } ws ? "ws " + wm.LabelFor(ws) : "",
            BadgeHere = window?.WorkspaceName is not null && window.WorkspaceName == wm.FocusedWorkspace?.Name,
            Glyph = "\uE737",
            IconPath = front.ExePath,
            NoHistory = BrowserProfile.For(front.ProcessName) is not null,
            UsageKey = "win:" + front.ProcessName,
            OpensActions = true,
            Preview = PreviewTargets.ForWindow(front.Handle),
            // The latest capture, so an Explorer selection read after the row was built is in its actions.
            Actions = ctx => ActionKits.FrontWindow(actions, Current is { } now && now.Handle == front.Handle ? now : front, ctx),
        };
    }

    /// <summary>The <c>#</c> list when nothing was in front (the desktop, the taskbar).</summary>
    public static ResultItem NoneItem() => new()
    {
        Id = "front:none",
        Title = "No window",
        UsageKey = "",
        Glyph = "\uE737",
        Actions = _ => [new ResultAction("No window was in front when the launcher opened", "\uE946", null, Flags: ActionFlags.Disabled)],
    };
}

/// <summary>The front window's rows in All: the home screen's "This window" row (<c>frontWindow.homeRow</c>) and, for a
/// query that is only <c>@N</c>, "Move notepad to workspace N" under "Go to workspace N". Both pinned, only in All.</summary>
internal sealed class FrontWindowSearchProvider(FrontWindowSource front, Actions actions) : ISearchProvider
{
    public int Priority => 0;
    public ResultKind Kind => ResultKind.Workspace;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Scope != SearchScope.All || !context.IsHome) yield break;
        if (context.Query.WorkspaceToken is { } token)
        {
            if (!front.Enabled || front.Current is not { } current || current.Managed(context.Wm) is not { } window) yield break;
            var workspace = context.Wm.ResolveWorkspace(token);
            if (window.WorkspaceName == workspace) yield break;
            var label = context.Wm.LabelFor(workspace);
            var title = $"Move {current.AppName} to workspace {label}";
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.Window,
                Id = "front:move",
                Title = title,
                Subtitle = "This window · " + current.DisplayTitle,
                Glyph = "\uE7C4",
                IconPath = current.ExePath,
                NoHistory = BrowserProfile.For(current.ProcessName) is not null,
                UsageKey = "win:" + current.ProcessName,
                Preview = PreviewTargets.ForWindow(current.Handle),
                Actions = _ =>
                [
                    new ResultAction(title, "\uE7C4", () => actions.MoveWindow(window, workspace, follow: true),
                        UsageWorkspace: workspace, Glance: $"Move to ws {label}",
                        Shifted: new ResultAction(title + ActionKits.StayHere, "\uE7C4", () => actions.MoveWindow(window, workspace, follow: false),
                            UsageWorkspace: workspace)),
                ],
            }, default, Pinned: true);
        }
        else if (front.HomeRow && front.Item(context.Wm) is { } item)
        {
            yield return new ProviderResult(item, default, Pinned: true);
        }
    }
}
