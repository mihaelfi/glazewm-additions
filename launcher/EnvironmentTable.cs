using Microsoft.Win32;

namespace GlazeLauncher;

/// <summary>Where a variable comes from: the user's or the machine's variables in the registry, the sign-in session's
/// (<c>HKCU\Volatile Environment</c>: APPDATA, USERPROFILE…), or only the launcher's own environment.</summary>
internal enum EnvSource { User, System, Session, Process }

/// <summary>An environment variable. <paramref name="Secret"/>: its name looks like a secret (<see cref="EnvSecrets"/>), so
/// its value is never shown, matched, expanded or logged.</summary>
internal sealed record EnvVar(string Name, string Value, EnvSource Source, bool Secret)
{
    public string Badge => Source switch
    {
        EnvSource.User => "user",
        EnvSource.System => "system",
        EnvSource.Session => "session",
        _ => "process",
    };
}

/// <summary>A well-known folder with no variable of its own (Startup, SendTo, the GlazeWM config…).</summary>
internal sealed record ShellFolder(string Name, string Path);

/// <summary>Which variable names count as secrets (the user's rule, 2026-12-07): the name contains <c>TOKEN</c>,
/// <c>SECRET</c>, <c>PASSW</c>, <c>PWD</c>, <c>CRED</c>, <c>KEY</c>, <c>AUTH</c>, <c>CERT</c>, <c>COOKIE</c> or
/// <c>SESSION</c>, or one of its parts between <c>_</c>, <c>-</c> or <c>.</c> is <c>PAT</c>, <c>PASS</c>, <c>PW</c>,
/// <c>SAS</c> or <c>CONNSTR</c>; any case. So <c>REGISTRY_PAT</c> and <c>GH_TOKEN</c> are secrets, <c>PATH</c> isn't.</summary>
internal static class EnvSecrets
{
    private static readonly string[] Words = ["TOKEN", "SECRET", "PASSW", "PWD", "CRED", "KEY", "AUTH", "CERT", "COOKIE", "SESSION"];
    private static readonly HashSet<string> Parts = new(["PAT", "PASS", "PW", "SAS", "CONNSTR"], StringComparer.OrdinalIgnoreCase);

    public static bool IsSecret(string name)
    {
        foreach (var word in Words)
            if (name.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;
        foreach (var part in name.Split(['_', '-', '.'], StringSplitOptions.RemoveEmptyEntries))
            if (Parts.Contains(part)) return true;
        return false;
    }
}

/// <summary>
/// The environment variables and well-known folders the <c>%</c> scope and typed paths use. Read from the launcher's own
/// environment and the registry (user, machine and session variables), so a variable set after the launcher started
/// shows the next time it opens (<see cref="RefreshAsync"/>, in the background). Readers get one consistent snapshot.
/// </summary>
internal sealed class EnvironmentTable(
    Func<IEnumerable<(string Name, string Value, EnvSource Source)>>? read = null,
    Func<IReadOnlyList<ShellFolder>>? folders = null)
{
    private sealed record Snapshot(IReadOnlyList<EnvVar> Variables, Dictionary<string, EnvVar> ByName, IReadOnlyList<ShellFolder> Folders);

    private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(2);

    private readonly Func<IEnumerable<(string Name, string Value, EnvSource Source)>> _read = read ?? ReadReal;
    private readonly Func<IReadOnlyList<ShellFolder>> _folders = folders ?? ShellFolders.Resolve;
    private volatile Snapshot? _current;
    private DateTime _loadedAt = DateTime.MinValue;
    private int _loading;

    /// <summary>Raised (on a background thread) after a reload.</summary>
    public event Action? Changed;

    public IReadOnlyList<EnvVar> Variables => Current.Variables;
    public IReadOnlyList<ShellFolder> Folders => Current.Folders;

    private Snapshot Current => _current ?? Empty;

    private static readonly Snapshot Empty = new([], new Dictionary<string, EnvVar>(StringComparer.OrdinalIgnoreCase), []);

    /// <summary>Reads everything now, on this thread (tests; the launcher uses <see cref="RefreshAsync"/>).</summary>
    internal void Reload() => Load();

    /// <summary>A variable by name (any case); null when there's none.</summary>
    public EnvVar? Find(string name) => Current.ByName.GetValueOrDefault(name);

    /// <summary>A variable's value for expanding into a path: null when it's unknown or a secret.</summary>
    public string? ValueForPath(string name) => Find(name) is { Secret: false } v ? v.Value : null;

    /// <summary>Reads everything again in the background (at most every 2 s); never blocks.</summary>
    public Task RefreshAsync()
    {
        if (DateTime.UtcNow - _loadedAt < MinInterval || Interlocked.Exchange(ref _loading, 1) == 1) return Task.CompletedTask;
        return Task.Run(() =>
        {
            try
            {
                Load();
                Changed?.Invoke();
            }
            catch (Exception e) { Log.Error("environment variables", e); }
            finally { Volatile.Write(ref _loading, 0); }
        });
    }

    private Snapshot Load()
    {
        var variables = Merge(_read());
        var byName = new Dictionary<string, EnvVar>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in variables) byName[v.Name] = v;
        IReadOnlyList<ShellFolder> shell;
        try { shell = _folders(); }
        catch (Exception e)
        {
            Log.Error("shell folders", e);
            shell = _current?.Folders ?? [];
        }
        var snapshot = new Snapshot(variables, byName, shell);
        _current = snapshot;
        _loadedAt = DateTime.UtcNow;
        return snapshot;
    }

    /// <summary>One row per name (any case): the user's value over the session's over the machine's over the process's;
    /// <c>Path</c> is the machine's then the user's, as Windows builds it. Empty values are left out. Sorted by name.</summary>
    internal static List<EnvVar> Merge(IEnumerable<(string Name, string Value, EnvSource Source)> raw)
    {
        var bySource = new Dictionary<string, Dictionary<EnvSource, (string Name, string Value)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value, source) in raw)
        {
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(value) || name.Contains('=')) continue;
            if (!bySource.TryGetValue(name, out var sources)) bySource[name] = sources = [];
            sources[source] = (name, value);
        }

        var list = new List<EnvVar>(bySource.Count);
        foreach (var (key, sources) in bySource)
        {
            EnvVar v;
            if (key.Equals("Path", StringComparison.OrdinalIgnoreCase)
                && sources.TryGetValue(EnvSource.System, out var machine) && sources.TryGetValue(EnvSource.User, out var user))
                v = new EnvVar(machine.Name, machine.Value.TrimEnd(';') + ";" + user.Value, EnvSource.System, false);
            else
            {
                var source = new[] { EnvSource.User, EnvSource.Session, EnvSource.System, EnvSource.Process }.First(sources.ContainsKey);
                var (name, value) = sources[source];
                v = new EnvVar(name, value, source, EnvSecrets.IsSecret(name));
            }
            list.Add(v);
        }
        list.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        return list;
    }

    private static IEnumerable<(string, string, EnvSource)> ReadReal()
    {
        var list = new List<(string, string, EnvSource)>();
        foreach (System.Collections.DictionaryEntry entry in Environment.GetEnvironmentVariables())
            if (entry.Key is string name && entry.Value is string value) list.Add((name, value, EnvSource.Process));
        ReadKey(Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", EnvSource.System, list);
        ReadKey(Registry.CurrentUser, "Volatile Environment", EnvSource.Session, list);
        ReadKey(Registry.CurrentUser, "Environment", EnvSource.User, list);
        return list;
    }

    /// <summary>The key's string values; <c>REG_EXPAND_SZ</c> ones expanded against the launcher's environment.</summary>
    private static void ReadKey(RegistryKey root, string path, EnvSource source, List<(string, string, EnvSource)> into)
    {
        try
        {
            using var key = root.OpenSubKey(path);
            if (key is null) return;
            foreach (var name in key.GetValueNames())
                if (key.GetValue(name) is string value) into.Add((name, value, source));
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            Log.Info($"environment: can't read {path}: {e.GetType().Name}");
        }
    }
}

/// <summary>The well-known folders the <c>%</c> scope lists besides the variables (the user's list, 2026-12-07).</summary>
internal static class ShellFolders
{
    private static readonly (string Name, Guid Id)[] Known =
    [
        ("Desktop", new Guid("b4bfcc3a-db2c-424c-b029-7fe99a87c641")),
        ("Documents", new Guid("fdd39ad0-238f-46af-adb4-6c85480369c7")),
        ("Downloads", new Guid("374de290-123f-4565-9164-39c4925e467b")),
        ("Pictures", new Guid("33e28130-4e1e-4676-835a-98395c3bc3bb")),
        ("Music", new Guid("4bd8d571-6d19-48d3-be97-422220080e43")),
        ("Videos", new Guid("18989b1d-99b5-455b-841c-ab7c74e4ddfc")),
        ("Startup", new Guid("b97d20bb-f46a-4c97-ba10-5e3608430854")),
        ("Startup (all users)", new Guid("82a5ea35-d9cd-47c5-9629-e15d2f714e6e")),
        ("Start menu programs", new Guid("a77f5d77-2e2b-44c3-a6a2-aba601054a51")),
        ("Start menu programs (all users)", new Guid("0139d44e-6afe-49f2-8690-3dafcae6ffb8")),
        ("SendTo", new Guid("8983036c-27c0-404b-8f08-102d10dcfd74")),
        ("Recent", new Guid("ae50c081-ebd2-438a-8655-8a092e34987a")),
        ("Fonts", new Guid("fd228cb7-ae11-4ae3-864c-16f3910ab8fe")),
        ("Templates", new Guid("a63293e8-664e-48db-a079-df759e0509f7")),
    ];

    public static IReadOnlyList<ShellFolder> Resolve()
    {
        var list = new List<ShellFolder>(Known.Length + 4);
        foreach (var (name, id) in Known)
            if (KnownFolder.PathOf(id) is { } path) list.Add(new ShellFolder(name, path));
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (profile.Length > 0)
        {
            list.Add(new ShellFolder("GlazeWM config", Path.Combine(profile, ".glzr", "glazewm")));
            list.Add(new ShellFolder("Zebar config", Path.Combine(profile, ".glzr", "zebar")));
        }
        if (local.Length > 0)
        {
            list.Add(new ShellFolder("Launcher data", Path.Combine(local, "GlazeLauncher")));
            list.Add(new ShellFolder("GlazeIndex data", Path.Combine(local, "GlazeIndex")));
        }
        return list;
    }
}
