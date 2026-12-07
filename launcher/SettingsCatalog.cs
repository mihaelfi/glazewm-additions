using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GlazeLauncher;

/// <summary>What this PC offers, read once: the Windows build, the page names the Settings app knows (null when they
/// couldn't be read or look wrong), which classic tools' files exist, and whether it has a battery.</summary>
internal sealed record SettingsEnvironment(int Build, IReadOnlySet<string>? KnownPages, Func<string, bool> SystemFileExists,
    bool HasBattery, bool SettingsApp = true);

/// <summary>
/// The policies that hide Settings pages and Control Panel items, read on each open. <see cref="NoControlPanel"/>
/// ("Prohibit access to Control Panel and PC settings") hides everything. <see cref="PageVisibility"/> is
/// SettingsPageVisibility: <c>showonly:</c> or <c>hide:</c> and page names separated by semicolons. DisallowCpl and
/// RestrictCpl list Control Panel items by canonical name (<see cref="HiddenCpl"/>, <see cref="OnlyCpl"/>).
/// </summary>
internal sealed record SettingsPolicy(bool NoControlPanel = false, string? PageVisibility = null,
    IReadOnlySet<string>? HiddenCpl = null, IReadOnlySet<string>? OnlyCpl = null)
{
    public static readonly SettingsPolicy None = new();

    /// <summary>Whether SettingsPageVisibility lets a page show.</summary>
    public bool ShowsPage(string page)
    {
        if (string.IsNullOrWhiteSpace(PageVisibility)) return true;
        var text = PageVisibility.Trim();
        int colon = text.IndexOf(':');
        if (colon < 0) return true;
        var mode = text[..colon].Trim().ToLowerInvariant();
        var pages = text[(colon + 1)..].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.StartsWith(SettingsPage.Scheme, StringComparison.OrdinalIgnoreCase) ? p[SettingsPage.Scheme.Length..] : p);
        bool listed = pages.Contains(page, StringComparer.OrdinalIgnoreCase);
        return mode switch
        {
            "showonly" => listed,
            "hide" => !listed,
            _ => true, // Windows ignores a value it can't read, so this does too
        };
    }

    /// <summary>Whether DisallowCpl and RestrictCpl let a classic tool show (by canonical name or its file).</summary>
    public bool ShowsClassic(SettingsPage page)
    {
        bool Named(IReadOnlySet<string> names) =>
            page.CplName is { } cpl && names.Contains(cpl) || page.SystemFile is { } file && names.Contains(file);
        if (HiddenCpl is { } hidden && Named(hidden)) return false;
        // RestrictCpl lists the only items Control Panel shows; tools without a Control Panel item aren't covered.
        if (OnlyCpl is { } only && page.CplName is not null && !Named(only)) return false;
        return true;
    }
}

/// <summary>A page as it shows on this PC: its title and category for the running build.</summary>
internal sealed record AvailableSettingsPage(SettingsPage Page, string Title, SettingsArea Area);

/// <summary>Which pages of <see cref="SettingsPages.All"/> show on this PC, under which names.</summary>
internal static class SettingsCatalog
{
    /// <summary>Fewer names than this from the Settings app means the read went wrong: then only the table's builds count.</summary>
    public const int MinKnownPages = 100;

    public static IReadOnlyList<AvailableSettingsPage> Available(IEnumerable<SettingsPage> pages, SettingsEnvironment env,
        SettingsPolicy policy)
    {
        if (policy.NoControlPanel) return [];
        var list = new List<AvailableSettingsPage>();
        foreach (var page in pages)
        {
            if (env.Build < page.MinBuild || env.Build >= page.MaxBuild) continue;
            if (page.NeedsBattery && !env.HasBattery) continue;
            if (page.PageName is { } name)
            {
                if (!env.SettingsApp) continue;
                if (env.KnownPages is { } known && !known.Contains(name)) continue;
                if (!policy.ShowsPage(name)) continue;
            }
            else
            {
                if (page.SystemFile is { } file && !env.SystemFileExists(file)) continue;
                if (!policy.ShowsClassic(page)) continue;
            }
            list.Add(new AvailableSettingsPage(page, page.TitleFor(env.Build), page.AreaFor(env.Build)));
        }
        return list;
    }

    /// <summary>The <c>ms-settings:</c> page names in a Settings binary (UTF-16 strings), lower case.</summary>
    public static void ScanPageNames(ReadOnlySpan<byte> bytes, ISet<string> into)
    {
        ReadOnlySpan<byte> marker = "m\0s\0-\0s\0e\0t\0t\0i\0n\0g\0s\0:\0"u8;
        int at = 0;
        Span<char> name = stackalloc char[96];
        while (at < bytes.Length)
        {
            int hit = bytes[at..].IndexOf(marker);
            if (hit < 0) break;
            int i = at + hit + marker.Length, length = 0;
            while (i + 1 < bytes.Length && length < name.Length && bytes[i + 1] == 0 && IsNameChar((char)bytes[i]))
            {
                name[length++] = char.ToLowerInvariant((char)bytes[i]);
                i += 2;
            }
            if (length > 0) into.Add(new string(name[..length]));
            at = Math.Max(i, at + hit + 2);
        }
    }

    private static bool IsNameChar(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_';

    /// <summary>The names, or null when they look wrong (too few, or no <c>display</c>), so a Settings app that keeps them
    /// elsewhere never hides pages that work.</summary>
    public static IReadOnlySet<string>? Trusted(ISet<string> names) =>
        names.Count >= MinKnownPages && names.Contains("display") ? names.ToHashSet(StringComparer.Ordinal) : null;
}

/// <summary>Reads <see cref="SettingsEnvironment"/> and <see cref="SettingsPolicy"/> from Windows.</summary>
internal interface ISettingsSystem
{
    SettingsEnvironment ReadEnvironment();
    SettingsPolicy ReadPolicy();
}

internal sealed class WindowsSettingsSystem : ISettingsSystem
{
    /// <summary>The build, the Settings app's page names (its binaries in ImmersiveControlPanel; a few milliseconds), the
    /// System32 files and the battery. Called once, in the background.</summary>
    public SettingsEnvironment ReadEnvironment()
    {
        int build = Environment.OSVersion.Version.Build;
        var system32 = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var files = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        bool Exists(string file)
        {
            lock (files)
            {
                if (!files.TryGetValue(file, out bool there)) files[file] = there = File.Exists(Path.Combine(system32, file));
                return there;
            }
        }
        var known = KnownPages();
        bool app = Registry.ClassesRoot.OpenSubKey("ms-settings") is { } key && Dispose(key);
        Log.Info($"settings pages: build {build}, {(known is null ? "page names not read (table only)" : $"{known.Count} page names")}"
            + (app ? "" : ", no ms-settings handler"));
        return new SettingsEnvironment(build, known, Exists, HasBattery(), app);
    }

    private static bool Dispose(RegistryKey key)
    {
        key.Dispose();
        return true;
    }

    private static IReadOnlySet<string>? KnownPages()
    {
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "ImmersiveControlPanel");
            if (!Directory.Exists(folder)) return null;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Directory.EnumerateFiles(folder, "*.dll", SearchOption.AllDirectories)
                         .Concat(Directory.EnumerateFiles(folder, "*.exe", SearchOption.AllDirectories)))
            {
                try { SettingsCatalog.ScanPageNames(File.ReadAllBytes(file), names); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return SettingsCatalog.Trusted(names);
        }
        catch (Exception e)
        {
            Log.Error("settings pages: reading the Settings app's pages", e);
            return null;
        }
    }

    private const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\Explorer";

    /// <summary>The machine policy first, then the user's (SettingsPageVisibility exists in both since Windows 11; the
    /// machine one wins, as in Windows).</summary>
    public SettingsPolicy ReadPolicy()
    {
        try
        {
            using var machine = Registry.LocalMachine.OpenSubKey(PolicyKey);
            using var user = Registry.CurrentUser.OpenSubKey(PolicyKey);
            bool noPanel = IsOn(machine, "NoControlPanel") || IsOn(user, "NoControlPanel");
            var visibility = machine?.GetValue("SettingsPageVisibility") as string;
            if (string.IsNullOrWhiteSpace(visibility)) visibility = user?.GetValue("SettingsPageVisibility") as string;
            var hidden = Listed(machine, user, "DisallowCpl");
            var only = Listed(machine, user, "RestrictCpl");
            return new SettingsPolicy(noPanel, visibility, hidden, only);
        }
        catch (Exception e)
        {
            Log.Error("settings pages: reading policies", e);
            return SettingsPolicy.None;
        }
    }

    private static bool IsOn(RegistryKey? key, string name) => key?.GetValue(name) is int value && value != 0;

    /// <summary>A Control Panel list policy: on (1) with its names in the subkey of the same name.</summary>
    private static IReadOnlySet<string>? Listed(RegistryKey? machine, RegistryKey? user, string name)
    {
        HashSet<string>? names = null;
        foreach (var key in new[] { machine, user })
        {
            if (!IsOn(key, name)) continue;
            names ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var list = key!.OpenSubKey(name);
            foreach (var value in list?.GetValueNames() ?? [])
                if (list!.GetValue(value) is string item && item.Trim().Length > 0) names.Add(item.Trim());
        }
        return names;
    }

    private static bool HasBattery()
    {
        // BatteryFlag 128: no system battery; 255: unknown (then assume one, so the pages aren't wrongly hidden).
        return !GetSystemPowerStatus(out var status) || status.BatteryFlag != 128;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
}

/// <summary>Opens a page or tool.</summary>
internal interface ISettingsOpener
{
    /// <param name="elevated">Ask for administrator rights (UAC).</param>
    Task Open(SettingsPage page, bool elevated);
}

/// <summary>ShellExecute, so the page or tool inherits none of the launcher's handles. Elevated: the <c>runas</c> verb
/// (MMC consoles through <c>mmc.exe</c>), off the UI thread because ShellExecute waits for the UAC prompt; a declined
/// prompt is not an error.</summary>
internal sealed class ShellSettingsOpener : ISettingsOpener
{
    private const int ErrorCancelled = 1223;

    public Task Open(SettingsPage page, bool elevated)
    {
        var (file, arguments) = StartInfo(page, elevated);
        Log.Info($"settings page {page.Id}: {file} {arguments}{(elevated ? " (elevated)" : "")}");
        var start = new System.Diagnostics.ProcessStartInfo(file, arguments)
        {
            UseShellExecute = true,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (!elevated)
        {
            System.Diagnostics.Process.Start(start)?.Dispose();
            return Task.CompletedTask;
        }
        start.Verb = "runas";
        return Task.Run(() =>
        {
            try { System.Diagnostics.Process.Start(start)?.Dispose(); }
            catch (System.ComponentModel.Win32Exception e) when (e.NativeErrorCode == ErrorCancelled)
            {
                Log.Info($"settings page {page.Id}: UAC prompt cancelled");
            }
        });
    }

    /// <summary>What to start: the target and its arguments; an elevated MMC console as <c>mmc.exe</c> with its full path.</summary>
    internal static (string File, string Arguments) StartInfo(SettingsPage page, bool elevated)
    {
        var arguments = page.Arguments is null ? "" : Environment.ExpandEnvironmentVariables(page.Arguments);
        if (elevated && page.Target.EndsWith(".msc", StringComparison.OrdinalIgnoreCase))
            return ("mmc.exe", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), page.Target));
        return (page.Target, arguments);
    }
}
