using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace GlazeLauncher.Tests;

/// <summary>The browser extension's host runs from a copy of its own (BrowserHost.cs), so a browser never locks the
/// launcher's folder: the copy is kept current, a running copy is moved aside, and old manifests are moved to the host.</summary>
public sealed class BrowserHostTests : IDisposable
{
    private readonly TempDir _dir = new();
    private readonly string _launcher, _data;
    private static readonly DateTime Now = new(2026, 12, 7, 23, 30, 0);

    public BrowserHostTests()
    {
        _launcher = Directory.CreateDirectory(_dir.File("launcher")).FullName;
        _data = Directory.CreateDirectory(_dir.File("data")).FullName;
    }

    public void Dispose() => _dir.Dispose();

    private string Host => Path.Combine(BrowserHostSetup.Folder(_data), BrowserHostSetup.ExeName);

    private void Register(string path)
    {
        var manifest = BrowserHostSetup.ManifestPath(_data);
        Directory.CreateDirectory(Path.GetDirectoryName(manifest)!);
        File.WriteAllText(manifest, new JsonObject { ["name"] = BrowserHostSetup.HostName, ["path"] = path, ["type"] = "stdio" }.ToJsonString());
    }

    private string ManifestHostPath() =>
        JsonNode.Parse(File.ReadAllText(BrowserHostSetup.ManifestPath(_data)))!["path"]!.GetValue<string>();

    private void Deploy(byte[] content) => File.WriteAllBytes(Path.Combine(_launcher, BrowserHostSetup.ExeName), content);

    [Fact]
    public void Nothing_is_copied_while_the_host_is_not_registered()
    {
        Deploy([1, 2, 3]);
        Assert.Equal("not registered", BrowserHostSetup.Refresh(_launcher, _data, Now));
        Assert.False(Directory.Exists(BrowserHostSetup.Folder(_data)));
    }

    [Fact]
    public void A_manifest_naming_the_launcher_moves_to_a_copy_of_the_host()
    {
        Deploy([1, 2, 3]);
        Register(Path.Combine(_launcher, "GlazeLauncher.exe"));

        BrowserHostSetup.Refresh(_launcher, _data, Now);

        Assert.Equal([1, 2, 3], File.ReadAllBytes(Host));
        Assert.Equal(Host, ManifestHostPath());
        Assert.Equal("current", BrowserHostSetup.Refresh(_launcher, _data, Now));
    }

    [Fact]
    public void A_manifest_naming_another_host_is_left_alone()
    {
        Deploy([1, 2, 3]);
        var own = _dir.File("dev\\GlazeBrowserHost.exe");
        Register(own);

        BrowserHostSetup.Refresh(_launcher, _data, Now);

        Assert.Equal(own, ManifestHostPath());
        Assert.True(File.Exists(Host));
    }

    [Fact]
    public void Without_the_host_next_to_the_launcher_the_manifest_stays()
    {
        var launcherExe = Path.Combine(_launcher, "GlazeLauncher.exe");
        Register(launcherExe);
        Assert.Contains("isn't next to the launcher", BrowserHostSetup.Refresh(_launcher, _data, Now));
        Assert.Equal(launcherExe, ManifestHostPath());
    }

    /// <summary>A browser running the host maps it like a DLL: it can be renamed but not replaced or deleted.</summary>
    [Fact]
    public void A_running_copy_is_moved_aside_and_deleted_once_it_stops()
    {
        var native = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", "e_sqlite3.dll");
        Directory.CreateDirectory(BrowserHostSetup.Folder(_data));
        File.Copy(native, Host);
        Register(Host);
        Deploy([4, 5, 6]);
        var running = NativeLibrary.Load(Host);
        try
        {
            Assert.Contains("moved aside", BrowserHostSetup.Refresh(_launcher, _data, Now));
            Assert.Equal([4, 5, 6], File.ReadAllBytes(Host));
            Assert.True(File.Exists(Host + ".old-20261207-233000"));
        }
        finally { NativeLibrary.Free(running); }

        BrowserHostSetup.Refresh(_launcher, _data, Now);
        Assert.Empty(Directory.GetFiles(BrowserHostSetup.Folder(_data), "*.old-*"));
    }

    [Theory]
    [InlineData(new[] { "chrome-extension://abcdefghijklmnopabcdefghijklmnop/", "--parent-window=0" }, true)]
    [InlineData(new[] { "--show" }, false)]
    [InlineData(new string[0], false)]
    public void The_old_browser_launch_is_recognised_by_its_origin_argument(string[] args, bool expected) =>
        Assert.Equal(expected, BrowserHostSetup.IsBrowserLaunch(args));
}
