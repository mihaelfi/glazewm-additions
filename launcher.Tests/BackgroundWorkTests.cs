using System.Diagnostics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlazeLauncher.Tests;

/// <summary>Nothing that may wait on a disk or a server runs on the UI thread or holds up urgent shell work.</summary>
public class BackgroundWorkTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(5);

    // ---- PathExistence ----------------------------------------------------------------------------

    [Fact]
    public void Existence_is_unknown_until_checked_in_the_background()
    {
        int callerThread = Environment.CurrentManagedThreadId, checkThread = 0;
        using var changed = new ManualResetEventSlim();
        var existence = new PathExistence(path => { checkThread = Environment.CurrentManagedThreadId; return PathState.File; }, _ => false);
        existence.Changed += changed.Set;

        Assert.Null(existence.Get(@"C:\docs\a.txt"));
        Assert.True(changed.Wait(Wait));
        Assert.Equal(PathState.File, existence.Get(@"C:\docs\a.txt"));
        Assert.NotEqual(callerThread, checkThread);
    }

    [Fact]
    public void A_server_that_hangs_holds_back_neither_the_caller_nor_other_paths()
    {
        using var release = new ManualResetEventSlim();
        using var localDone = new ManualResetEventSlim();
        var existence = new PathExistence(path =>
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal)) release.Wait(Wait);
            else localDone.Set();
            return PathState.File;
        }, path => path.StartsWith(@"\\", StringComparison.Ordinal));

        var clock = Stopwatch.StartNew();
        Assert.Null(existence.Get(@"\\gone\share\report.docx"));
        Assert.Null(existence.Get(@"C:\docs\a.txt"));
        Assert.True(clock.Elapsed < Wait / 2); // the hung check holds its thread for Wait; the caller never waits on it
        Assert.True(localDone.Wait(Wait));
        release.Set();
    }

    [Fact]
    public void A_missing_path_raises_nothing_and_a_stale_answer_is_checked_again()
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        int checks = 0, raised = 0;
        var state = PathState.Missing;
        var existence = new PathExistence(_ => { Interlocked.Increment(ref checks); return state; }, _ => false) { Clock = () => now };
        existence.Changed += () => Interlocked.Increment(ref raised);

        existence.Get(@"C:\gone.txt");
        SpinWait.SpinUntil(() => existence.Get(@"C:\gone.txt") is not null, Wait);
        Assert.Equal(PathState.Missing, existence.Get(@"C:\gone.txt"));
        Assert.Equal(0, raised);
        Assert.Equal(1, checks);

        state = PathState.File;
        now += PathExistence.Fresh + TimeSpan.FromSeconds(1);
        Assert.Equal(PathState.Missing, existence.Get(@"C:\gone.txt")); // the old answer, while it's checked again
        Assert.True(SpinWait.SpinUntil(() => existence.Get(@"C:\gone.txt") == PathState.File, Wait));
        Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref raised) == 1, Wait));
    }

    // ---- the home screen's recent files -----------------------------------------------------------

    private static SearchContext Home(params string[] paths) => new(
        new Query("", null), TestData.Snapshot(),
        paths.ToDictionary(p => FileSearchProvider.KeyPrefix + p, _ => 1.0), AliasBook.NoHits);

    [Fact]
    public void Recent_files_never_check_the_disk_on_the_caller_thread()
    {
        using var dir = new TempDir();
        using var release = new ManualResetEventSlim();
        using var changed = new ManualResetEventSlim();
        int callerThread = Environment.CurrentManagedThreadId;
        bool checkedOnCaller = false;
        var provider = new FileSearchProvider(new IndexClient(), TestData.Shell())
        {
            Opened = new WindowsRecent(dir.Path),
            Existence = new PathExistence(path =>
            {
                checkedOnCaller |= Environment.CurrentManagedThreadId == callerThread;
                release.Wait(Wait);
                return path.EndsWith("folder", StringComparison.Ordinal) ? PathState.Folder : PathState.File;
            }, _ => false),
        };
        provider.Changed += changed.Set;
        var context = Home(@"\\nas\docs\plan.docx", @"C:\work\folder");

        var clock = Stopwatch.StartNew();
        Assert.Empty(provider.Search(context));
        Assert.True(clock.Elapsed < Wait / 2); // the checks wait for the release; the search doesn't

        release.Set();
        Assert.True(changed.Wait(Wait));
        Assert.True(SpinWait.SpinUntil(() => provider.Search(context).Count() == 2, Wait));
        var rows = provider.Search(context).Select(r => r.Item).ToList();
        Assert.Contains(rows, r => r.Title == "plan.docx" && r.BrowsePath is null);
        Assert.Contains(rows, r => r.Title == "folder" && r.BrowsePath == @"C:\work\folder");
        Assert.False(checkedOnCaller);
    }

    [Fact]
    public void Windows_recent_items_on_the_network_are_checked_through_the_cache()
    {
        using var dir = new TempDir();
        var target = Path.Combine(dir.Path, "netshare", "budget.xlsx"); // doesn't exist: a read must not ask the disk
        ShellLink.Create(dir.File("budget.xlsx.lnk"), target);
        var recent = new WindowsRecent(dir.Path, path => path.Contains("netshare", StringComparison.Ordinal));
        _ = recent.Items;
        Assert.True(SpinWait.SpinUntil(() => recent.Items.Count == 1, Wait));
        Assert.True(recent.Items[0].Unchecked);

        var state = PathState.Missing;
        var provider = new FileSearchProvider(new IndexClient(), TestData.Shell())
        {
            Opened = recent,
            Existence = new PathExistence(_ => state, _ => true) { Clock = () => DateTime.UtcNow.AddHours(1) },
        };
        provider.Search(Home());
        Assert.True(SpinWait.SpinUntil(() => provider.Existence.Get(target) is not null, Wait));
        Assert.Empty(provider.Search(Home()));

        state = PathState.File;
        var existence = new PathExistence(_ => state, _ => true);
        provider = new FileSearchProvider(new IndexClient(), TestData.Shell()) { Opened = recent, Existence = existence };
        provider.Search(Home());
        Assert.True(SpinWait.SpinUntil(() => provider.Search(Home()).Any(), Wait));
        var row = Assert.Single(provider.Search(Home()));
        Assert.Equal("Recently opened", row.HomeSection);
        Assert.Equal("budget.xlsx", row.Item.Title);

        // Remove from Recent put it on home.hiddenRecent: it stays off.
        var settings = TestData.Settings(dir, $$"""{ "home": { "hiddenRecent": [{{System.Text.Json.JsonSerializer.Serialize(target.ToUpperInvariant())}}] } }""");
        provider = new FileSearchProvider(new IndexClient(), TestData.Shell(), settings) { Opened = recent, Existence = existence };
        provider.Search(Home());
        Assert.True(SpinWait.SpinUntil(() => existence.Get(target) is not null, Wait));
        Assert.Empty(provider.Search(Home()));
    }

    // ---- icons --------------------------------------------------------------------------------------

    private static readonly ImageSource Image = CreateImage();

    private static ImageSource CreateImage()
    {
        var image = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[4], 4);
        image.Freeze();
        return image;
    }

    private static bool Loaded(IconCache icons, string path) =>
        SpinWait.SpinUntil(() => icons.TryGet(path, out _), Wait);

    [Fact]
    public void Network_paths_get_no_shell_icon_and_are_never_loaded()
    {
        int loads = 0;
        var icons = new IconCache(new StaWorker("test"), (_, _) => { Interlocked.Increment(ref loads); return Image; },
            path => path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("Z:", StringComparison.Ordinal));

        Assert.True(icons.TryGet(@"\\nas\docs\plan.docx", out var unc));
        Assert.Null(unc);
        Assert.True(icons.TryGet(@"Z:\plan.docx", out var mapped));
        Assert.Null(mapped);
        icons.Request(@"\\nas\docs\plan.docx", _ => Interlocked.Increment(ref loads));
        icons.Request(@"C:\local.txt");
        Assert.True(Loaded(icons, @"C:\local.txt"));
        Assert.Equal(1, loads);
    }

    [Fact]
    public void The_icon_cache_keeps_the_most_recently_used_icons()
    {
        var icons = new IconCache(new StaWorker("test"), (_, _) => Image, _ => false);
        for (int i = 0; i < IconCache.MaxEntries; i++) icons.Request($@"C:\f\{i}.txt");
        Assert.True(Loaded(icons, $@"C:\f\{IconCache.MaxEntries - 1}.txt"));
        Assert.True(icons.TryGet(@"C:\f\0.txt", out _)); // used: now the newest

        icons.Request(@"C:\f\new.txt");
        Assert.True(Loaded(icons, @"C:\f\new.txt"));
        Assert.Equal(IconCache.MaxEntries, icons.Count);
        Assert.True(icons.TryGet(@"C:\f\0.txt", out _));
        Assert.False(icons.TryGet(@"C:\f\1.txt", out _)); // the least recently used went
    }

    [Fact]
    public void A_missing_icon_is_tried_again_after_a_minute()
    {
        var now = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);
        ImageSource? result = null;
        int loads = 0;
        var icons = new IconCache(new StaWorker("test"), (_, _) => { Interlocked.Increment(ref loads); return result; }, _ => false)
        {
            Clock = () => now,
        };
        icons.Request(@"C:\new.exe");
        Assert.True(Loaded(icons, @"C:\new.exe"));
        Assert.True(icons.TryGet(@"C:\new.exe", out var none));
        Assert.Null(none);

        now += IconCache.RetryMissAfter + TimeSpan.FromSeconds(1);
        result = Image;
        Assert.False(icons.TryGet(@"C:\new.exe", out _));
        icons.Request(@"C:\new.exe");
        Assert.True(SpinWait.SpinUntil(() => icons.TryGet(@"C:\new.exe", out var icon) && icon is not null, Wait));
        Assert.Equal(2, loads);
    }

    // ---- the shell worker -------------------------------------------------------------------------

    [Fact]
    public async Task Urgent_shell_work_runs_before_queued_background_work()
    {
        var worker = new StaWorker("test");
        using var gate = new ManualResetEventSlim();
        var order = new List<string>();
        worker.Post(() => gate.Wait(Wait));
        for (int i = 0; i < 5; i++)
        {
            int n = i;
            worker.Post(() => { lock (order) order.Add($"icon {n}"); });
        }
        var urgent = worker.Invoke(() => { lock (order) order.Add("enter"); return true; }, urgent: true);
        var last = worker.Invoke(() => true);
        gate.Set();
        await urgent;
        await last;

        Assert.Equal("enter", order[0]);
        Assert.Equal(6, order.Count);
    }
}
