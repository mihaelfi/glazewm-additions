using System.Runtime.InteropServices;

namespace GlazeLauncher;

internal enum ShortcutKind
{
    /// <summary>A <c>.lnk</c> to a folder or network share; Enter opens it like any folder result.</summary>
    Folder,
    /// <summary>A <c>.lnk</c> to a file or program; Enter opens the shortcut itself, so its arguments are kept.</summary>
    LinkedFile,
    /// <summary>A <c>.url</c> web link.</summary>
    WebLink,
    /// <summary>A plain file in the shortcut folder.</summary>
    File,
    /// <summary>A <c>.lnk</c> to a shell item without a file system path (a Control Panel page).</summary>
    ShellItem,
}

/// <summary>One entry of a shortcut folder (<c>indexedFolders</c>).</summary>
/// <param name="File">The <c>.lnk</c>, <c>.url</c> or plain file in the shortcut folder.</param>
/// <param name="Target">Folder or file path, URL, or <see cref="File"/> itself for plain files and shell items.</param>
/// <param name="IsNetwork">The target is on a network share or a mapped network drive: nothing may touch it.</param>
/// <param name="IconPath">What the shell may read for the row's icon; null when that could reach the network.</param>
/// <param name="Group">The folder it came from (<c>launcher shortcuts › Network</c>).</param>
internal sealed record Shortcut(string Name, string File, ShortcutKind Kind, string Target, bool IsNetwork, string? IconPath,
    string Group = "", string Badge = Shortcut.DefaultBadge)
{
    public const string DefaultBadge = "Shortcut";
    public const string KeyPrefix = "shortcut:";

    /// <summary>Its usage and alias key. Not <c>path:</c>: the home screen checks <c>path:</c> recents on disk, and this
    /// must never make it touch a share.</summary>
    public string Key => KeyPrefix + File;
}

/// <summary>What reading a shortcut folder may ask the file system about a target (tests record it).</summary>
internal interface IPathProbe
{
    bool DirectoryExists(string path);
    /// <summary>A drive letter mapped to a network share (<c>GetDriveType</c>, answered locally).</summary>
    bool IsRemoteDrive(char letter);
}

internal sealed class RealPathProbe : IPathProbe
{
    public static readonly RealPathProbe Instance = new();

    public bool DirectoryExists(string path) => Directory.Exists(path);

    public bool IsRemoteDrive(char letter)
    {
        try { return new DriveInfo(letter + ":\\").DriveType == DriveType.Network; }
        catch (ArgumentException) { return false; }
    }
}

/// <summary>
/// Whether a path is on the network (UNC, or a mapped network drive), cheap enough for the UI thread: decided from the
/// text and the drive letter's type, which is cached for half a minute per letter. Nothing on disk is touched.
/// </summary>
internal static class NetworkPath
{
    private static readonly TimeSpan DriveTypeLife = TimeSpan.FromSeconds(30);
    private static readonly Lock Gate = new();
    private static readonly Dictionary<char, (bool Remote, DateTime At)> Drives = [];

    public static bool Is(string path) => ShortcutFolders.IsNetwork(path, CachedProbe.Instance);

    private sealed class CachedProbe : IPathProbe
    {
        public static readonly CachedProbe Instance = new();

        public bool DirectoryExists(string path) => RealPathProbe.Instance.DirectoryExists(path);

        public bool IsRemoteDrive(char letter)
        {
            var now = DateTime.UtcNow;
            lock (Gate)
                if (Drives.TryGetValue(letter, out var known) && now - known.At < DriveTypeLife) return known.Remote;
            bool remote = RealPathProbe.Instance.IsRemoteDrive(letter);
            lock (Gate) Drives[letter] = (remote, now);
            return remote;
        }
    }
}

/// <summary>
/// Reads shortcut folders (from the older launcher's <c>ShortcutFolders</c>): <c>.lnk</c> shortcuts to folders, network
/// shares, files and programs, <c>.url</c> web links, and plain files; subfolders become groups. A shortcut's target is
/// never resolved or opened, and nothing on a network path (a <c>\\server\share</c> or a mapped network drive) is ever
/// probed, so an unreachable server can't slow indexing or searching down.
/// </summary>
internal sealed class ShortcutFolders(IPathProbe? probe = null)
{
    private const int MaxDepth = 4;
    public const int MaxItems = 2000;

    private readonly IPathProbe _probe = probe ?? RealPathProbe.Instance;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (DateTime Stamp, Shortcut? Item)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Everything in the folders, in folder order. Missing and network roots are skipped.</summary>
    public IReadOnlyList<Shortcut> Scan(IEnumerable<IndexedFolder> roots)
    {
        var items = new List<Shortcut>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in roots)
        {
            var path = root.Path.Trim();
            if (path.Length == 0 || !seen.Add(Root(path))) continue;
            if (!IsUsableRoot(path, _probe)) continue;
            var badge = string.IsNullOrWhiteSpace(root.Badge) ? Shortcut.DefaultBadge : root.Badge.Trim();
            Walk(path, Path.GetFileName(Root(path)) is { Length: > 0 } name ? name : path, badge, 0, items);
        }
        lock (_gate)
        {
            // Forget files that are gone, so the cache can't grow without bound.
            var current = items.Select(i => i.File).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var stale in _cache.Keys.Where(k => !current.Contains(k)).ToList()) _cache.Remove(stale);
        }
        return items;
    }

    /// <summary>A shortcut folder must be a local folder that exists; a network root is skipped without touching it.</summary>
    public static bool IsUsableRoot(string path, IPathProbe probe) =>
        Path.IsPathFullyQualified(path) && !IsNetwork(path, probe) && probe.DirectoryExists(path);

    /// <summary>The folder without a trailing backslash (a drive root keeps it).</summary>
    public static string Root(string path) => PathMatch.Normalize(path);

    /// <summary>A UNC path (<c>\\server\share</c>, <c>\\?\UNC\…</c>) or a path on a mapped network drive. Decided from the
    /// text and the drive letter's type only.</summary>
    public static bool IsNetwork(string path, IPathProbe probe)
    {
        var text = path.Trim().Replace('/', '\\');
        if (text.StartsWith(@"\\?\", StringComparison.Ordinal) || text.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            if (text[4..].StartsWith(@"UNC\", StringComparison.OrdinalIgnoreCase)) return true;
            text = text[4..];
        }
        if (text.StartsWith(@"\\", StringComparison.Ordinal)) return true;
        return text.Length >= 2 && text[1] == ':' && char.IsAsciiLetter(text[0]) && probe.IsRemoteDrive(char.ToUpperInvariant(text[0]));
    }

    /// <summary>Reads one entry of a shortcut folder; null for things to skip (<c>desktop.ini</c>, a <c>.url</c> without a URL).</summary>
    internal static Shortcut? Read(string file, string group, IPathProbe? probe = null)
    {
        probe ??= RealPathProbe.Instance;
        var name = Path.GetFileNameWithoutExtension(file);
        switch (Path.GetExtension(file).ToLowerInvariant())
        {
            case ".lnk":
            {
                var target = ShellLink.ReadTarget(file, out var isDirectory, out var icon);
                bool networkIcon = icon is not null && IsNetwork(icon, probe);
                if (string.IsNullOrEmpty(target))
                    return new Shortcut(name, file, ShortcutKind.ShellItem, file, false, networkIcon ? null : file, group);
                bool network = IsNetwork(target, probe);
                bool folder = IsFolderTarget(target, isDirectory, network, probe);
                // The shell reads a link's icon from its icon file or its target; neither may be on the network.
                string? iconPath = network || networkIcon ? null : folder ? target : file;
                return new Shortcut(name, file, folder ? ShortcutKind.Folder : ShortcutKind.LinkedFile, target, network, iconPath, group);
            }
            case ".url":
            {
                var (url, icon) = ReadUrl(file);
                if (url is null) return null;
                string? iconPath = icon is not null && IsNetwork(icon, probe) ? null : file;
                return new Shortcut(name, file, ShortcutKind.WebLink, url, false, iconPath, group);
            }
            case ".ini":
                return null;
            default:
                return new Shortcut(Path.GetFileName(file), file, ShortcutKind.File, file, false, file, group);
        }
    }

    /// <summary>
    /// Uses the attributes saved in the shortcut when it has them. Shortcuts made while the target was unreachable have
    /// none; then a local folder that exists is a folder, and otherwise a target without an extension
    /// (<c>\\server\share\public</c>) is taken to be a folder. A network target is never checked on disk.
    /// </summary>
    internal static bool IsFolderTarget(string target, bool? savedIsDirectory, bool network, IPathProbe probe)
    {
        if (savedIsDirectory is bool known) return known;
        if (!network && probe.DirectoryExists(target)) return true;
        return string.IsNullOrEmpty(Path.GetExtension(target.TrimEnd('\\')));
    }

    /// <summary>The <c>URL=</c> and <c>IconFile=</c> lines of a <c>.url</c> file.</summary>
    internal static (string? Url, string? IconFile) ReadUrl(string file)
    {
        string? url = null, icon = null;
        try
        {
            foreach (var line in System.IO.File.ReadLines(file))
            {
                if (url is null && line.StartsWith("URL=", StringComparison.OrdinalIgnoreCase))
                    url = line[4..].Trim() is { Length: > 0 } u ? u : null;
                else if (icon is null && line.StartsWith("IconFile=", StringComparison.OrdinalIgnoreCase))
                    icon = line[9..].Trim() is { Length: > 0 } i ? i : null;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (url, icon);
    }

    private void Walk(string directory, string group, string badge, int depth, List<Shortcut> output)
    {
        List<string> files, directories;
        try
        {
            files = Directory.EnumerateFiles(directory).Order(StringComparer.OrdinalIgnoreCase).ToList();
            directories = depth < MaxDepth
                ? Directory.EnumerateDirectories(directory).Order(StringComparer.OrdinalIgnoreCase).ToList()
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Info($"shortcuts: can't list {directory}: {e.Message}");
            return;
        }

        foreach (var file in files)
        {
            if (output.Count >= MaxItems)
            {
                Log.Info($"shortcuts: stopped at {MaxItems} items in {directory}");
                return;
            }
            if (Hidden(file)) continue;
            if (CachedRead(file, group) is { } item) output.Add(item with { Badge = badge });
        }
        foreach (var sub in directories)
        {
            if (!Hidden(sub)) Walk(sub, $"{group} › {Path.GetFileName(sub)}", badge, depth + 1, output);
        }
    }

    private static bool Hidden(string path)
    {
        try { return (System.IO.File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System)) != 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    private Shortcut? CachedRead(string file, string group)
    {
        DateTime stamp;
        try { stamp = System.IO.File.GetLastWriteTimeUtc(file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        lock (_gate)
        {
            if (_cache.TryGetValue(file, out var cached) && cached.Stamp == stamp && (cached.Item is null || cached.Item.Group == group))
                return cached.Item;
        }

        Shortcut? item;
        try { item = Read(file, group, _probe); }
        catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or ArgumentException or InvalidCastException)
        {
            Log.Info($"shortcuts: can't read {file}: {e.Message}");
            item = null;
        }
        lock (_gate) _cache[file] = (stamp, item);
        return item;
    }
}

/// <summary>
/// The current contents of the shortcut folders, kept up to date without polling: scanned on the shell worker at start,
/// when <c>indexedFolders</c> changes, and shortly after a <see cref="FileSystemWatcher"/> sees a change in a folder.
/// A folder that doesn't exist yet is checked again when the launcher opens (<see cref="CheckRootsAsync"/>).
/// </summary>
internal sealed class ShortcutFolderIndex : IDisposable
{
    private readonly SettingsStore? _settings;
    private readonly StaWorker? _worker;
    private readonly IPathProbe _probe;
    private readonly ShortcutFolders _reader;
    private readonly int _debounceMs;
    private readonly Lock _gate = new();
    private readonly Timer _debounce;
    private List<FileSystemWatcher> _watchers = [];
    private IReadOnlyList<IndexedFolder> _roots = [];
    private string _rootsKey = "";
    private HashSet<string> _watched = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<Shortcut> _items = [];
    private int _generation;
    private bool _disposed;

    public ShortcutFolderIndex(SettingsStore? settings, StaWorker? worker, IPathProbe? probe = null, int debounceMs = 500)
    {
        _settings = settings;
        _worker = worker;
        _probe = probe ?? RealPathProbe.Instance;
        _reader = new ShortcutFolders(_probe);
        _debounceMs = debounceMs;
        _debounce = new Timer(_ => _ = RescanAsync(), null, Timeout.Infinite, Timeout.Infinite);
        if (settings is not null) settings.Changed += s => Apply(s.IndexedFolders);
    }

    /// <summary>The last scan (tests may set it).</summary>
    public IReadOnlyList<Shortcut> Items { get => _items; internal set => _items = value; }

    /// <summary>The folders in use, as set in <c>indexedFolders</c>.</summary>
    public IReadOnlyList<IndexedFolder> Roots => _roots;

    /// <summary>Raised on a background thread after a scan changed <see cref="Items"/>.</summary>
    public event Action? Changed;

    /// <summary>The last scan started (tests wait for it).</summary>
    internal Task LastScan { get; private set; } = Task.CompletedTask;

    /// <summary>Starts with the current settings.</summary>
    public Task StartAsync() => Apply(_settings?.Current.IndexedFolders ?? []);

    /// <summary>Uses these folders: rescans and watches them, when they differ from the current ones.</summary>
    public Task Apply(IReadOnlyList<IndexedFolder> roots)
    {
        var key = string.Join("\n", roots.Select(r => $"{ShortcutFolders.Root(r.Path.Trim())}\t{r.Badge?.Trim()}"));
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            if (key == _rootsKey && _roots.Count == roots.Count) return LastScan;
            _rootsKey = key;
            _roots = roots.Select(r => new IndexedFolder { Path = r.Path, Badge = r.Badge }).ToList();
        }
        Log.Info($"shortcuts: {roots.Count} folder(s): {string.Join(", ", roots.Select(r => r.Path))}");
        return RescanAsync();
    }

    /// <summary>On each launcher open: a folder that didn't exist before (or no longer does) is picked up. Local folders
    /// only; one existence check each.</summary>
    public Task CheckRootsAsync()
    {
        var roots = _roots;
        if (roots.Count == 0) return Task.CompletedTask;
        return Task.Run(() =>
        {
            var usable = UsableRoots(roots);
            bool differs;
            lock (_gate) differs = !usable.SetEquals(_watched);
            return differs ? RescanAsync() : Task.CompletedTask;
        });
    }

    /// <summary>Scans the folders again (after a change), then watches the ones that exist.</summary>
    public Task RescanAsync()
    {
        int generation;
        IReadOnlyList<IndexedFolder> roots;
        lock (_gate)
        {
            if (_disposed) return Task.CompletedTask;
            generation = ++_generation;
            roots = _roots;
        }
        // Reading .lnk files is COM: on the shared shell STA worker, like icons; never the UI thread.
        var scan = roots.Count == 0
            ? Task.FromResult<IReadOnlyList<Shortcut>>([])
            : _worker is not null ? _worker.Invoke(() => _reader.Scan(roots)) : Task.Run(() => _reader.Scan(roots));
        var task = scan.ContinueWith(t =>
        {
            if (t.Exception is { } error)
            {
                Log.Error("shortcuts: scan failed", error.GetBaseException());
                return;
            }
            bool changed;
            lock (_gate)
            {
                if (generation != _generation || _disposed) return;
                changed = !t.Result.SequenceEqual(_items);
                _items = t.Result;
                Watch(roots);
            }
            if (changed)
            {
                Log.Info($"shortcuts: {t.Result.Count} item(s)");
                Changed?.Invoke();
            }
        }, TaskScheduler.Default);
        lock (_gate) LastScan = task;
        return task;
    }

    private HashSet<string> UsableRoots(IReadOnlyList<IndexedFolder> roots) => roots
        .Select(r => r.Path.Trim())
        .Where(p => p.Length > 0 && ShortcutFolders.IsUsableRoot(p, _probe))
        .Select(ShortcutFolders.Root)
        .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Watchers for the folders that exist; called under the lock after a scan.</summary>
    private void Watch(IReadOnlyList<IndexedFolder> roots)
    {
        var usable = UsableRoots(roots);
        if (usable.SetEquals(_watched)) return;
        foreach (var old in _watchers) old.Dispose();
        _watchers = [];
        foreach (var root in usable)
        {
            try
            {
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Attributes,
                };
                FileSystemEventHandler changed = (_, _) => Poke();
                watcher.Changed += changed;
                watcher.Created += changed;
                watcher.Deleted += changed;
                watcher.Renamed += (_, _) => Poke();
                // A lost buffer or a folder that went away: scan again (that also re-creates the watchers).
                watcher.Error += (_, e) =>
                {
                    Log.Info($"shortcuts: watcher on {root}: {e.GetException().Message}");
                    lock (_gate) _watched.Clear();
                    Poke();
                };
                watcher.EnableRaisingEvents = true;
                _watchers.Add(watcher);
            }
            catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
            {
                Log.Info($"shortcuts: can't watch {root}: {e.Message}");
            }
        }
        _watched = usable;
    }

    private void Poke()
    {
        lock (_gate)
        {
            if (!_disposed) _debounce.Change(_debounceMs, Timeout.Infinite);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers = [];
        }
        _debounce.Dispose();
    }
}
