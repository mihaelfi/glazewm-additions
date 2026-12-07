using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Windows.Management.Deployment;

namespace GlazeLauncher;

/// <summary>An entry from shell:AppsFolder (Start menu shortcuts + packaged apps, one list).</summary>
internal sealed class AppEntry
{
    public required string Name { get; init; }
    /// <summary>AppsFolder parsing name: an AUMID (e.g. "Chrome", "Pkg_hash!App") or a known-folder path.</summary>
    public required string Id { get; init; }
    public string? TargetPath { get; init; }

    /// <summary>A packaged (MSIX / Store) app: its ID is an AUMID such as "Pkg_hash!App".</summary>
    public bool IsPackaged { get; init; }

    /// <summary>The Start menu offers "Run as administrator" for it (see <see cref="ShellIndex"/>.CanElevate).</summary>
    public bool CanRunAsAdmin { get; init; }

    /// <summary>Lower-case identifiers used to match this app to a running window
    /// (AUMID, exe name without extension, display name without spaces).</summary>
    public required HashSet<string> MatchIds { get; init; }

    /// <summary>A shortcut that passes arguments to its program ("Developer PowerShell for VS"), so it's not the plain
    /// program when several apps start the same exe (<see cref="AppMatcher"/>).</summary>
    public bool HasArguments { get; init; }

    /// <summary>The program it starts, when that's an exe: the shortcut target, or the ID when that's an exe path.</summary>
    public string? ExePath => ShellIndex.ExeOf(Id, TargetPath);

    /// <summary>Lower-case file name of <see cref="ExePath"/> without the extension (not Squirrel's <c>Update.exe</c>).</summary>
    public string? ExeStem => ExePath is { } exe && Path.GetFileNameWithoutExtension(exe).ToLowerInvariant() is var stem
        && stem != "update" ? stem : null;

    public string IconPath => @"shell:AppsFolder\" + Id;
    public string UsageKey => "app:" + Id;
}

internal sealed class ShellIndex(StaWorker worker)
{
    private static readonly TimeSpan Stale = TimeSpan.FromMinutes(2);
    private static readonly Regex PackagedAppId = new(
        @"^([a-z0-9.-]{3,50}_[a-hj-km-np-tv-z0-9]{13})!.+$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Packaged apps whose process name can't be derived from the AppsFolder entry.
    private static readonly Dictionary<string, string> PackagedProcessAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Microsoft.WindowsNotepad"] = "notepad",
        ["Microsoft.WindowsTerminal"] = "windowsterminal",
        ["Microsoft.WindowsCalculator"] = "calculatorapp",
        ["Microsoft.Paint"] = "mspaint",
        ["Microsoft.PowerShell"] = "pwsh",
    };

    private DateTime _loadedAt = DateTime.MinValue;
    private Task? _loading;

    public IReadOnlyList<AppEntry> Apps { get; internal set; } = [];
    public IReadOnlyList<KnownFolder> Folders { get; internal set; } = [];
    public event Action? Changed;

    public Task RefreshIfStale()
    {
        if (DateTime.UtcNow - _loadedAt < Stale) return Task.CompletedTask;
        return Refresh();
    }

    public Task Refresh()
    {
        if (_loading is { IsCompleted: false }) return _loading;
        _loading = RefreshCore();
        return _loading;
    }

    private async Task RefreshCore()
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var (apps, folders) = await worker.Invoke(() => (EnumerateApps(), KnownFolder.Enumerate()));
            Apps = apps;
            Folders = folders;
            _loadedAt = DateTime.UtcNow;
            Log.Info($"indexed {apps.Count} apps and {folders.Count} folders in {sw.ElapsedMilliseconds} ms");
            Changed?.Invoke();
        }
        catch (Exception e)
        {
            Log.Error("shell index", e);
        }
    }

    private static List<AppEntry> EnumerateApps()
    {
        var result = new List<AppEntry>(400);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var installedFamilies = GetInstalledPackageFamilies();

        var shellType = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException("Shell.Application missing");
        dynamic shell = Activator.CreateInstance(shellType)!;
        object? folder = null, items = null;
        try
        {
            folder = shell.NameSpace("shell:AppsFolder");
            items = ((dynamic)folder!).Items();
            foreach (dynamic item in (dynamic)items!)
            {
                // Each item is a shell object; release it now rather than at some later garbage collection.
                try { if (Read((object)item, installedFamilies, seen) is { } app) result.Add(app); }
                finally { Marshal.ReleaseComObject((object)item); }
            }
        }
        finally
        {
            if (items is not null) Marshal.ReleaseComObject(items);
            if (folder is not null) Marshal.ReleaseComObject(folder);
            Marshal.FinalReleaseComObject(shell);
        }
        result.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    /// <summary>One AppsFolder item as an app, or null when it's noise, a Store listing, uninstalled or seen already.</summary>
    private static AppEntry? Read(object shellItem, HashSet<string>? installedFamilies, HashSet<string> seen)
    {
        dynamic item = shellItem;
        string name = item.Name ?? "";
        string id = item.Path ?? "";
        if (name.Length == 0 || id.Length == 0) return null;
        if (IsNoise(name, id) || IsStoreListing(id)) return null;

        var packaged = PackagedAppId.Match(id);
        if (packaged.Success && installedFamilies is not null && !installedFamilies.Contains(packaged.Groups[1].Value))
            return null;

        string? target = null;
        try { target = item.ExtendedProperty("System.Link.TargetParsingPath") as string; } catch { }
        if (string.IsNullOrWhiteSpace(target)) target = null;
        if ((!packaged.Success && IsStoreListing(target)) || !seen.Add(id)) return null;

        return new AppEntry
        {
            Name = name, Id = id, TargetPath = target, MatchIds = BuildMatchIds(name, id, target),
            IsPackaged = packaged.Success, CanRunAsAdmin = CanElevate((object)item, id, target, packaged.Success),
            HasArguments = !packaged.Success && ExeOf(id, target) is not null && HasLinkArguments((object)item),
        };
    }

    private static bool HasLinkArguments(object shellItem)
    {
        try { return ((dynamic)shellItem).ExtendedProperty("System.Link.Arguments") is string args && !string.IsNullOrWhiteSpace(args); }
        catch { return false; }
    }

    /// <summary>The exe an AppsFolder entry starts: its shortcut target, or its ID when that's an exe path.</summary>
    internal static string? ExeOf(string id, string? target)
    {
        string? exe = target ?? (id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? id : null);
        return exe is not null && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe : null;
    }

    private static HashSet<string>? GetInstalledPackageFamilies()
    {
        try
        {
            var installed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var manager = new PackageManager();
            bool supportsStubStatus = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041);
            foreach (var package in manager.FindPackagesForUserWithPackageTypes("", PackageTypes.Main | PackageTypes.Optional))
            {
                if (!supportsStubStatus || !package.IsStub) installed.Add(package.Id.FamilyName);
            }
            return installed;
        }
        catch (Exception error) when (error is COMException or UnauthorizedAccessException)
        {
            // Preserve search results if Windows cannot supply the current user's package inventory.
            Log.Error("installed package inventory", error);
            return null;
        }
    }

    private static readonly string[] ElevatableExtensions = [".exe", ".bat", ".cmd", ".msc"];

    /// <summary>
    /// Whether the AppsFolder item has the "Run as administrator" verb, without building its context menu (about
    /// 15 ms per item). Both rules matched the shell's verb list for all 295 entries on 2026-11-28:
    /// a Win32 entry has it when its target is a program (not a .url, .pdf, .chm, Steam link, …); a packaged app has it
    /// when <c>System.AppUserModel.HostEnvironment</c> is 2 (desktop-bridge / full-trust apps such as Terminal and
    /// Notepad). UWP apps (Calculator, Settings) are 1 and can't be elevated.
    /// </summary>
    private static bool CanElevate(object shellItem, string id, string? target, bool packaged)
    {
        if (packaged)
        {
            try { return ((dynamic)shellItem).ExtendedProperty("System.AppUserModel.HostEnvironment") is object value && Convert.ToInt32(value) == 2; }
            catch { return false; }
        }
        var program = target ?? id;
        return Path.IsPathFullyQualified(program)
            && ElevatableExtensions.Contains(Path.GetExtension(program), StringComparer.OrdinalIgnoreCase);
    }

    private static bool IsStoreListing(string? path)
    {
        if (!Uri.TryCreate(path, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme == "ms-windows-store") return uri.Host.Equals("pdp", StringComparison.OrdinalIgnoreCase);
        return uri.Scheme is "https" or "http" && uri.Host.Equals("apps.microsoft.com", StringComparison.OrdinalIgnoreCase)
            && uri.AbsolutePath.StartsWith("/detail/", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsNoise(string name, string id)
    {
        if (name.StartsWith("Uninstall", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains(" uninstall", StringComparison.OrdinalIgnoreCase)) return true;
        if (id.EndsWith(".chm", StringComparison.OrdinalIgnoreCase) || id.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)
            || id.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || id.EndsWith(".html", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    private static HashSet<string> BuildMatchIds(string name, string id, string? target)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { id.ToLowerInvariant() };
        ids.Add(NameKey(name));

        if (ExeOf(id, target) is { } exe)
        {
            var stem = Path.GetFileNameWithoutExtension(exe).ToLowerInvariant();
            // Squirrel installers (Discord, Slack, ...) point at Update.exe; it is not the app's process.
            if (stem != "update") ids.Add(stem);
        }

        int bang = id.IndexOf('!');
        if (bang > 0)
        {
            // "Publisher.Product_hash!App" -> family "Publisher.Product"
            var family = id[..bang];
            int us = family.IndexOf('_');
            if (us > 0) family = family[..us];
            if (PackagedProcessAliases.TryGetValue(family, out var alias)) ids.Add(alias);
            int dot = family.LastIndexOf('.');
            ids.Add((dot >= 0 ? family[(dot + 1)..] : family).ToLowerInvariant());
        }
        return ids;
    }

    public static string NameKey(string s)
    {
        Span<char> buf = stackalloc char[Math.Min(s.Length, 256)];
        int n = 0;
        foreach (var c in s)
        {
            if (n == buf.Length) break;
            if (char.IsLetterOrDigit(c)) buf[n++] = char.ToLowerInvariant(c);
        }
        return new string(buf[..n]);
    }
}
