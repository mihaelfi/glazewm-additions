using Xunit;

namespace GlazeLauncher.Tests;

public sealed class IndexStarterTests : IDisposable
{
    private readonly List<string> _started = [];
    private DateTime _now = new(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
    private bool _service;
    private readonly HashSet<string> _files = new(StringComparer.OrdinalIgnoreCase);
    private readonly FileIndexSettings _settings = new();

    public IndexStarterTests()
    {
        IndexStarter.Reset();
        IndexStarter.Configure(() => _settings);
        IndexStarter.ServiceInstalled = () => _service;
        IndexStarter.FileExists = _files.Contains;
        IndexStarter.Start = _started.Add;
        IndexStarter.Now = () => _now;
    }

    public void Dispose()
    {
        IndexStarter.Reset();
        IndexStarter.ServiceInstalled = () => false;
        IndexStarter.FileExists = File.Exists;
        IndexStarter.Start = _ => { };
        IndexStarter.Now = () => DateTime.UtcNow;
    }

    private string NextToLauncher => IndexStarter.Candidates(new FileIndexSettings()).First();

    [Fact]
    public void Starts_the_exe_next_to_the_launcher_first()
    {
        var local = IndexStarter.Candidates(new FileIndexSettings()).Last();
        _files.Add(NextToLauncher);
        _files.Add(local);

        Assert.True(IndexStarter.OnUnreachable());
        Assert.Equal([NextToLauncher], _started);
    }

    [Fact]
    public void Falls_back_to_local_programs_folder()
    {
        var local = IndexStarter.Candidates(new FileIndexSettings()).Last();
        Assert.EndsWith(Path.Combine("Programs", "GlazeIndex", "GlazeIndex.exe"), local);
        _files.Add(local);

        Assert.True(IndexStarter.OnUnreachable());
        Assert.Equal([local], _started);
    }

    [Fact]
    public void Configured_path_is_the_only_candidate()
    {
        _settings.ExePath = @"D:\tools\GlazeIndex.exe";
        _files.Add(NextToLauncher);

        Assert.False(IndexStarter.OnUnreachable());
        Assert.Empty(_started);

        _now += TimeSpan.FromMinutes(2);
        _files.Add(@"D:\tools\GlazeIndex.exe");
        Assert.True(IndexStarter.OnUnreachable());
        Assert.Equal([@"D:\tools\GlazeIndex.exe"], _started);
    }

    [Fact]
    public void At_most_one_attempt_a_minute()
    {
        _files.Add(NextToLauncher);
        Assert.True(IndexStarter.OnUnreachable());
        _now += TimeSpan.FromSeconds(30);
        Assert.False(IndexStarter.OnUnreachable());
        _now += TimeSpan.FromSeconds(31);
        Assert.True(IndexStarter.OnUnreachable());
        Assert.Equal(2, _started.Count);
    }

    [Fact]
    public void Never_starts_when_the_service_is_installed()
    {
        _service = true;
        _files.Add(NextToLauncher);
        Assert.False(IndexStarter.OnUnreachable());
        Assert.Empty(_started);
    }

    [Fact]
    public void Off_setting_does_nothing()
    {
        _settings.AutoStart = false;
        _files.Add(NextToLauncher);
        Assert.False(IndexStarter.OnUnreachable());
        Assert.Empty(_started);
    }

    [Fact]
    public void Not_configured_does_nothing()
    {
        IndexStarter.Reset();
        _files.Add(NextToLauncher);
        Assert.False(IndexStarter.OnUnreachable());
        Assert.Empty(_started);
    }

    [Fact]
    public void A_failed_start_is_not_thrown()
    {
        _files.Add(NextToLauncher);
        IndexStarter.Start = _ => throw new InvalidOperationException("boom");
        Assert.False(IndexStarter.OnUnreachable());
    }

    [Fact]
    public void Settings_default_on_and_path_is_cleaned()
    {
        var dir = Path.Combine(Path.GetTempPath(), "GlazeLauncher.Tests", "fileindex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "settings.json");
            File.WriteAllText(path, """{ "fileIndex": { "exePath": "  \"C:\\x\\GlazeIndex.exe\" ", "future": 1 } }""");
            var store = new SettingsStore(path);
            store.Load();
            Assert.True(store.Current.FileIndex.AutoStart);
            Assert.Equal(@"C:\x\GlazeIndex.exe", store.Current.FileIndex.ExePath);
            Assert.True(store.Current.FileIndex.Unknown!.ContainsKey("future"));

            File.WriteAllText(path, """{ "fileIndex": null }""");
            var empty = new SettingsStore(path);
            empty.Load();
            Assert.True(empty.Current.FileIndex.AutoStart);
            Assert.Null(empty.Current.FileIndex.ExePath);
            Assert.True(new LauncherSettings().FileIndex.AutoStart);
        }
        finally { Directory.Delete(dir, true); }
    }
}
