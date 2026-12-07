namespace GlazeLauncher;

/// <summary>
/// Which app a window belongs to, when several apps share its IDs. Start menu shortcuts often point at the same program:
/// "Windows PowerShell", "Developer PowerShell for VS" and Visual Studio's "Debuggable Package Manager" all start
/// <c>powershell.exe</c>, and many "… Command Prompt" shortcuts start <c>cmd.exe</c>. The best one is, in order: the app
/// whose ID is the window's AUMID, then the one that starts the window's exe from the same path, a plain shortcut (no
/// arguments) before one that adds a script, and an app matched by its exe name before one matched by its name or
/// package family. Ties keep the app list's order. Candidates come from an ID → apps index built once per app list, so a
/// window costs a few dictionary lookups, not a scan of every app.
/// </summary>
internal sealed class AppMatcher
{
    private readonly object _gate = new();
    private IReadOnlyList<AppEntry>? _apps;
    private Dictionary<string, List<int>> _byId = new(StringComparer.OrdinalIgnoreCase);

    public AppEntry? Best(IReadOnlyList<AppEntry> apps, IReadOnlySet<string> ids, string? exePath)
    {
        var index = IndexFor(apps);
        AppEntry? best = null;
        int bestScore = 0, bestOrder = int.MaxValue;
        foreach (var id in ids)
        {
            if (!index.TryGetValue(id, out var candidates)) continue;
            foreach (var order in candidates)
            {
                if (order == bestOrder) continue;
                var app = apps[order];
                int score = Score(app, ids, exePath);
                if (score > bestScore || (score == bestScore && order < bestOrder))
                {
                    best = app;
                    bestScore = score;
                    bestOrder = order;
                }
            }
        }
        return best;
    }

    /// <summary>How well an app that shares an ID with a window fits it (higher is better).</summary>
    internal static int Score(AppEntry app, IReadOnlySet<string> ids, string? exePath)
    {
        if (ids.Contains(app.Id.ToLowerInvariant())) return 100;
        int score = 10;
        if (app.ExeStem is { } stem && ids.Contains(stem))
        {
            score += 2;
            if (!app.HasArguments) score += 2;
        }
        if (exePath is not null && app.ExePath is { } path && string.Equals(path, exePath, StringComparison.OrdinalIgnoreCase))
            score += 4;
        return score;
    }

    private Dictionary<string, List<int>> IndexFor(IReadOnlyList<AppEntry> apps)
    {
        lock (_gate)
        {
            if (ReferenceEquals(apps, _apps)) return _byId;
            var byId = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < apps.Count; i++)
            {
                foreach (var id in apps[i].MatchIds)
                {
                    if (!byId.TryGetValue(id, out var list)) byId[id] = list = [];
                    list.Add(i);
                }
            }
            _apps = apps;
            return _byId = byId;
        }
    }
}

/// <summary>
/// The shell in a terminal window's active tab, from the window title. A console program started from GlazeWM or Start
/// opens in Windows Terminal when that's the default terminal, so its window belongs to <c>WindowsTerminal.exe</c>
/// (one process for all its windows), and only the title tells what runs in it: the program's path (the console's
/// first title, e.g. <c>C:\Windows\System32\cmd.exe</c>) or a shell's own title ("Windows PowerShell"). A shell that
/// sets another title (a prompt that shows the folder) isn't recognised; the window still counts for Terminal.
/// </summary>
internal static class TerminalShells
{
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "WindowsTerminal" };

    private const string AdminPrefix = "Administrator: ";

    private static readonly (string Title, string Stem)[] DefaultTitles =
    [
        ("Windows PowerShell", "powershell"),
        ("Command Prompt", "cmd"),
        ("PowerShell", "pwsh"),
    ];

    /// <summary>The IDs and exe path of the shell a terminal window shows, or null for any other window.</summary>
    public static (HashSet<string> Ids, string? ExePath)? For(WmWindow window)
    {
        if (!Hosts.Contains(window.ProcessName)) return null;
        if (FromTitle(window.Title) is not { } shell) return null;
        return (new HashSet<string>(StringComparer.OrdinalIgnoreCase) { shell.Stem }, shell.ExePath);
    }

    internal static (string Stem, string? ExePath)? FromTitle(string title)
    {
        var text = title.Trim();
        if (text.StartsWith(AdminPrefix, StringComparison.OrdinalIgnoreCase)) text = text[AdminPrefix.Length..];

        // "C:\Windows\System32\cmd.exe" or "C:\Windows\System32\cmd.exe - ping host"
        int exe = text.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0 && (exe + 4 == text.Length || !char.IsLetterOrDigit(text[exe + 4])))
        {
            var path = text[..(exe + 4)];
            if (Path.IsPathFullyQualified(path)) return (Path.GetFileNameWithoutExtension(path).ToLowerInvariant(), path);
        }

        foreach (var (name, stem) in DefaultTitles)
        {
            if (text.Equals(name, StringComparison.OrdinalIgnoreCase)
                || text.StartsWith(name + " ", StringComparison.OrdinalIgnoreCase))
                return (stem, null);
        }
        return null;
    }
}
