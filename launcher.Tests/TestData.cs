using System.Runtime.CompilerServices;

// The launcher keeps some state in statics (WorkspaceGroups.LeftToRight, OpenWith.Shared, ExplorerFolders.Shared,
// Log.MaxBytes, the data folder) and tests set GLAZEWM_CONFIG_PATH (ScopedEnv),
// so tests run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace GlazeLauncher.Tests;

internal static class TestSetup
{
    /// <summary>The parent of every test run's folder. Not <c>GlazeLauncher.Tests</c>: older checkouts empty that one
    /// whole at start and exit.</summary>
    public static readonly string Root = Path.Combine(Path.GetTempPath(), "GlazeLauncher.TestRuns");

    /// <summary>This test process's own folder. Test runs from several checkouts can run at once; a shared folder that
    /// each run empties at start and exit deleted the other run's files mid-test (a test's image folder vanished).</summary>
    public static readonly string DataDir = Path.Combine(Root, "run-" + Environment.ProcessId);

    /// <summary>Runs before any test: the launcher's log, usage and settings files go to a temp folder, never the real one.
    /// It's emptied first, and so are folders of runs whose process is gone, because the test host doesn't always run
    /// exit handlers.</summary>
    [ModuleInitializer]
    internal static void Init()
    {
        DeleteDeadRuns();
        TestData.DeleteQuietly(DataDir);
        Paths.UseDataDir(DataDir);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TestData.DeleteQuietly(DataDir);
    }

    private static void DeleteDeadRuns()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var dir in Directory.EnumerateDirectories(Root, "run-*"))
        {
            if (!int.TryParse(Path.GetFileName(dir)["run-".Length..], out int pid) || IsRunning(pid)) continue;
            TestData.DeleteQuietly(dir);
        }
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }
}

/// <summary>An environment variable set for one test and put back on dispose.</summary>
internal sealed class ScopedEnv : IDisposable
{
    private readonly string _name;
    private readonly string? _before;

    public ScopedEnv(string name, string? value)
    {
        (_name, _before) = (name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose() => Environment.SetEnvironmentVariable(_name, _before);
}

/// <summary>A temp folder deleted on dispose.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(TestSetup.DataDir, Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose() => TestData.DeleteQuietly(Path);
}

internal static class TestData
{
    /// <summary>Best effort: antivirus can briefly lock a file a test just wrote, and cleanup must not fail a test.</summary>
    public static void DeleteQuietly(string path)
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            try
            {
                if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
                else if (File.Exists(path)) File.Delete(path);
                return;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(100);
            }
        }
    }

    public static WmMonitor Monitor(int x, int y = 0, bool focus = false) => new(x, y, 1920, 1080, 1.0, focus);

    public static WmWorkspace Workspace(string name, int monitor = 0, bool focus = false, bool displayed = false, string? label = null) =>
        new("ws-" + name, name, label ?? name, displayed || focus, focus, monitor);

    private static long _nextHandle = 0x7EEE0000;

    /// <summary>A window with a handle no real window has, so Win32 lookups on it find nothing.</summary>
    public static WmWindow Window(string title, string process = "app", string? workspace = "11", bool focus = false) =>
        new(Guid.NewGuid().ToString(), Interlocked.Increment(ref _nextHandle), title, process, workspace, focus);

    /// <summary>One primary monitor with workspaces 11 (focused) to 19.</summary>
    public static WmSnapshot Snapshot(params WmWindow[] windows) => new(
        [Monitor(0, focus: true)],
        [Workspace("11", focus: true), .. Enumerable.Range(12, 8).Select(n => Workspace(n.ToString()))],
        windows);

    /// <summary>The primary monitor (group 1, focused, 11 shown) and one to its right (group 2, 21 shown).</summary>
    public static WmSnapshot TwoMonitors(params WmWindow[] windows) => new(
        [Monitor(0, focus: true), Monitor(1920)],
        [Workspace("11", 0, focus: true), Workspace("12", 0), Workspace("21", 1, displayed: true), Workspace("22", 1)],
        windows);

    public static SettingsStore Settings(TempDir dir, string? json = null)
    {
        var path = dir.File("settings.json");
        if (json is not null) File.WriteAllText(path, json);
        var store = new SettingsStore(path);
        store.Load();
        return store;
    }

    public static AliasBook Aliases(SettingsStore settings) => new(settings, target => target);

    /// <summary>The test folder's usage (frecency) file.</summary>
    public static UsageStore Usage(TempDir dir, string name = "usage.json") => new(dir.File(name));

    /// <summary>Actions with a GlazeWM client that isn't connected (or <paramref name="glaze"/>), the test folder's usage
    /// and no windows known.</summary>
    public static Actions Actions(TempDir dir, GlazeClient? glaze = null) => new(glaze ?? new GlazeClient(), Usage(dir), new WindowIdentity());

    /// <summary>One shell worker for the run: each <see cref="StaWorker"/> is a thread that lives until the process ends.</summary>
    public static StaWorker Sta { get; } = new("test");

    /// <summary>An app and folder index with nothing in it (set <c>Apps</c> or <c>Folders</c>), on <see cref="Sta"/>.</summary>
    public static ShellIndex Shell() => new(Sta);

    public static ResultItem Item(string title, string? id = null) => new()
    {
        Id = id ?? title,
        Title = title,
        UsageKey = id ?? title,
        Actions = _ => [],
    };

    public static ProviderResult Hit(string title, MatchQuality quality = MatchQuality.Substring, double score = 500,
        WmWindow? window = null, string? id = null) =>
        new(Item(title, id), new TextMatch(quality, score), window);
}

/// <summary>A provider that returns whatever the test gives it.</summary>
internal class FakeProvider(ResultKind kind, Func<SearchContext, IEnumerable<ProviderResult>> results, int priority = 0,
    string? settingKey = null) : ISearchProvider
{
    public FakeProvider(ResultKind kind, params ProviderResult[] fixedResults) : this(kind, _ => fixedResults) { }

    public int Priority => priority;
    public ResultKind Kind => kind;
    public string? SettingKey => settingKey;
    public IEnumerable<ProviderResult> Search(SearchContext context) => results(context);
}

/// <summary>A provider whose cache refreshes when the launcher opens; counts the refreshes.</summary>
internal sealed class FakeRefreshingProvider(ResultKind kind, string settingKey)
    : FakeProvider(kind, _ => [], settingKey: settingKey), IRefreshableSearchProvider
{
    public int Refreshes { get; private set; }

    public Task RefreshAsync(WmSnapshot snapshot)
    {
        Refreshes++;
        return Task.CompletedTask;
    }
}
