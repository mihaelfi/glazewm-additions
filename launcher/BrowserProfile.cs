using System.Text.RegularExpressions;

namespace GlazeLauncher;

/// <summary>
/// Everything browser-specific about reading tabs (UI Automation) and, for site icons and favorites, the browser's "User
/// Data" folder and exe (from the older launcher). Adding a Chromium browser (Brave, Vivaldi, …) means adding a profile to <see cref="All"/>.
/// </summary>
/// <param name="Name">Shown in results ("Edge tab").</param>
/// <param name="ProcessName">Process name as GlazeWM reports it (no ".exe").</param>
/// <param name="TabStripClassNames">UIA class names of the browser's own tab strip (horizontal and vertical).</param>
/// <param name="TabStripClassSuffixes">Class-name endings that also mark the tab strip (Chrome's "…TabStripRegionView").</param>
/// <param name="StatusSuffix">Status text the browser appends to tab names, stripped repeatedly from the end.</param>
/// <param name="AddressBarClassName">UIA class name of the address bar, which holds the active tab's URL.</param>
/// <param name="UserDataDirectory">The Chromium "User Data" folder (Local State and each profile's Favicons and History).</param>
/// <param name="ExecutableName">The browser's exe, for opening favorites (<see cref="ResolveExecutable"/>).</param>
internal sealed record BrowserProfile(
    string Name,
    string ProcessName,
    IReadOnlyList<string> TabStripClassNames,
    IReadOnlyList<string> TabStripClassSuffixes,
    Regex? StatusSuffix,
    string AddressBarClassName = "OmniboxViewViews",
    string? UserDataDirectory = null,
    string? ExecutableName = null)
{
    // Status text Chromium browsers append to a tab's accessible name.
    private static readonly Regex ChromiumStatusSuffix = new(
        @"\s+-\s+(Sleeping|Memory usage - [\d.,]+\s*[KMG]?B|Audio playing|Muted|Pinned|Crashed|Network error|Using your (camera|microphone|location)[^-]*)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly string[] ChromiumTabStrips = ["TabContainer", "EdgeVerticalTabContainerView"];
    private static readonly string[] ChromiumTabStripSuffixes = ["TabStripRegionView"];

    private static readonly string LocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public static readonly BrowserProfile Edge = new(
        "Edge", "msedge", ChromiumTabStrips, ChromiumTabStripSuffixes, ChromiumStatusSuffix,
        UserDataDirectory: Path.Combine(LocalAppData, "Microsoft", "Edge", "User Data"),
        ExecutableName: "msedge.exe");

    public static readonly BrowserProfile Chrome = new(
        "Chrome", "chrome", ChromiumTabStrips, ChromiumTabStripSuffixes, ChromiumStatusSuffix,
        UserDataDirectory: Path.Combine(LocalAppData, "Google", "Chrome", "User Data"),
        ExecutableName: "chrome.exe");

    public static readonly IReadOnlyList<BrowserProfile> All = [Edge, Chrome];

    /// <summary>The profile of a window's process ("msedge", any case), or null for anything that isn't a known browser.</summary>
    public static BrowserProfile? For(string? processName, IReadOnlyList<BrowserProfile>? among = null) =>
        (among ?? All).FirstOrDefault(browser => string.Equals(browser.ProcessName, processName, StringComparison.OrdinalIgnoreCase));

    public bool IsTabStrip(string className) =>
        TabStripClassNames.Contains(className, StringComparer.Ordinal)
        || TabStripClassSuffixes.Any(suffix => className.EndsWith(suffix, StringComparison.Ordinal));

    /// <summary>"Docs - Sleeping - Memory usage - 133 MB" → "Docs".</summary>
    public string CleanTitle(string name)
    {
        var title = name.Trim();
        if (StatusSuffix is null) return title;

        string previous;
        do
        {
            previous = title;
            title = StatusSuffix.Replace(title, string.Empty).TrimEnd();
        }
        while (title != previous);
        return title;
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string?> Executables = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The browser's exe from Windows' App Paths (the user's, then the machine's), as the older launcher did;
    /// else the bare <see cref="ExecutableName"/>, which ShellExecute still finds; null without one. Cached.</summary>
    public string? ResolveExecutable() =>
        ExecutableName is null ? null : Executables.GetOrAdd(ExecutableName, static exe =>
        {
            foreach (var hive in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                try
                {
                    using var key = hive.OpenSubKey($@"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\{exe}");
                    if (key?.GetValue(null) is string path && File.Exists(path.Trim('"'))) return path.Trim('"');
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            }
            return exe;
        });
}
