using System.Text.Json;

namespace GlazeLauncher;

/// <summary>
/// Loads and saves <see cref="LauncherSettings"/>. A missing file is written with defaults, a broken one is
/// logged and left alone (the last good settings stay in use), saves are atomic, and hand edits are picked
/// up through a file watcher (no polling).
/// </summary>
internal sealed class SettingsStore : IDisposable
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        // Readable for hand editing ("Alt+Space", not "Alt+Space"); the file is never embedded in HTML.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly object _gate = new();
    private readonly string _path;
    private FileSystemWatcher? _watcher;
    private Timer? _debounce;
    private string? _lastText;
    private bool _fileBroken;

    public SettingsStore(string? path = null) => _path = path ?? Paths.File("settings.json");

    public string FilePath => _path;

    /// <summary>What the settings window says when <see cref="Update"/> refused to save.</summary>
    public const string NotSavedText = "Not saved: settings.json has a JSON error or can't be written just now. Fix it first (Edit settings.json ›).";

    public LauncherSettings Current { get; private set; } = new();

    /// <summary>True while the file on disk has a JSON error; <see cref="Update"/> refuses to save then.</summary>
    public bool IsBroken { get { lock (_gate) return _fileBroken; } }

    /// <summary>Raised after the settings changed (a reload or <see cref="Update"/>), always with <see cref="Current"/>,
    /// one at a time and in order: an event for settings that were replaced meanwhile is skipped. On the thread that made
    /// the change (a timer thread for hand edits); handlers that touch the UI marshal to it themselves, without waiting
    /// (<c>BeginInvoke</c>): they run under a lock, so a handler blocking on the UI thread while it saves would deadlock.</summary>
    public event Action<LauncherSettings>? Changed;

    private readonly object _raiseGate = new();
    private long _version, _raisedVersion;

    /// <summary>Test seam: replaces the temp file over settings.json (File.Move by default).</summary>
    internal Action<string, string> MoveFile { get; init; } = (from, to) => File.Move(from, to, overwrite: true);

    private void RaiseChanged()
    {
        lock (_raiseGate)
        {
            LauncherSettings current;
            long version;
            lock (_gate) (current, version) = (Current, _version);
            if (version <= _raisedVersion) return;
            _raisedVersion = version;
            foreach (var handler in Changed?.GetInvocationList().Cast<Action<LauncherSettings>>() ?? [])
            {
                // A handler changed the settings again (raised re-entrantly, to everyone): the rest already have newer ones.
                lock (_gate) if (_version != version) return;
                handler(current);
            }
        }
    }

    public void Load()
    {
        if (!File.Exists(_path))
        {
            Log.Info($"settings: {_path} not found, writing defaults");
            Save(Current);
            return;
        }
        Reload(raise: false);
    }

    /// <summary>Starts watching the file for hand edits (once; a second call does nothing).</summary>
    public void Watch()
    {
        if (_watcher is not null) return;
        var dir = Path.GetDirectoryName(_path)!;
        _debounce = new Timer(_ => Reload(raise: true), null, Timeout.Infinite, Timeout.Infinite);
        _watcher = new FileSystemWatcher(dir, Path.GetFileName(_path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
        };
        FileSystemEventHandler changed = (_, _) => _debounce.Change(300, Timeout.Infinite);
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Renamed += (_, _) => _debounce.Change(300, Timeout.Infinite);
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Changes a copy of the settings, saves it and makes it current. Refused (false) while the file
    /// on disk is broken, so a hand edit in progress is never overwritten, and when the file can't be written (then
    /// nothing changes, in memory either).</summary>
    public bool Update(Action<LauncherSettings> change)
    {
        LauncherSettings next;
        lock (_gate)
        {
            if (_fileBroken)
            {
                Log.Info("settings: not saving, because settings.json has a JSON error; fix it first");
                return false;
            }
            next = JsonSerializer.Deserialize<LauncherSettings>(JsonSerializer.Serialize(Current, Json), Json) ?? new();
            change(next);
        }
        if (!Save(next)) return false;
        RaiseChanged();
        return true;
    }

    private void Reload(bool raise)
    {
        string text;
        try { text = File.ReadAllText(_path); }
        catch (FileNotFoundException) { return; }
        catch (Exception e)
        {
            Log.Info($"settings: read failed: {e.Message}");
            return;
        }

        LauncherSettings loaded;
        lock (_gate)
        {
            if (text == _lastText) return; // our own write, or an edit that changed nothing
            try
            {
                loaded = Normalize(JsonSerializer.Deserialize<LauncherSettings>(text, Json) ?? new());
            }
            catch (JsonException e)
            {
                // Keep the last good settings and leave the file for the user to fix.
                Log.Info($"settings: {_path} is not valid JSON ({e.Message}); keeping the previous settings");
                _fileBroken = true;
                return;
            }
            _fileBroken = false;
            _lastText = text;
            Current = loaded;
            _version++;
        }

        if (loaded.Version > LauncherSettings.CurrentVersion)
            Log.Info($"settings: version {loaded.Version} is newer than this build ({LauncherSettings.CurrentVersion}); unknown keys are kept");
        Log.Info($"settings: loaded ({loaded.Aliases.Count} aliases, {loaded.IndexedFolders.Count} indexed folders, {loaded.OpenWith.Count} open-with apps, hotkey {loaded.Hotkey})");
        if (raise) RaiseChanged();
    }

    private const int SaveAttempts = 3;

    /// <summary>Writes the settings and makes them current; false (logged) when the file can't be replaced, e.g. while
    /// another program (an antivirus scan, a sync client) briefly holds it. Tried three times, 50 ms apart.</summary>
    private bool Save(LauncherSettings settings)
    {
        var text = JsonSerializer.Serialize(settings, Json);
        lock (_gate)
        {
            var tmp = _path + ".tmp";
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    File.WriteAllText(tmp, text);
                    MoveFile(tmp, _path);
                    _lastText = text;
                    Current = settings;
                    _version++;
                    return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    if (attempt < SaveAttempts) { Thread.Sleep(50); continue; }
                    Log.Error("settings save", e);
                    try { File.Delete(tmp); } catch (Exception) { /* best effort */ }
                    return false;
                }
            }
        }
    }

    /// <summary>Fills nulls a hand edit may leave (e.g. <c>"aliases": null</c>) and makes alias lookups case-insensitive.</summary>
    private static LauncherSettings Normalize(LauncherSettings s)
    {
        s.Hotkey ??= "Alt+Space";
        s.CheatSheetHotkey = s.CheatSheetHotkey?.Trim() ?? "";
        s.GlazeSignalMode = s.GlazeSignalMode?.Trim() ?? LauncherSettings.DefaultGlazeSignalMode;
        s.WorkspaceOrder = string.Equals(s.WorkspaceOrder?.Trim(), WorkspaceGroups.LeftToRightOrder, StringComparison.OrdinalIgnoreCase)
            ? WorkspaceGroups.LeftToRightOrder : WorkspaceGroups.PrimaryFirst;
        var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (alias, target) in s.Aliases ?? [])
        {
            if (!string.IsNullOrWhiteSpace(alias) && !string.IsNullOrWhiteSpace(target)) aliases[alias.Trim()] = target;
        }
        s.Aliases = aliases;
        s.IndexedFolders = IndexedFolder.Clean(s.IndexedFolders);
        s.ReviewLinks = ReviewLink.Clean(s.ReviewLinks);
        s.Projects ??= new();
        s.OpenWith = (s.OpenWith ?? []).Where(r => r is not null && !string.IsNullOrWhiteSpace(r.Exe)).ToList();
        foreach (var rule in s.OpenWith)
        {
            rule.Exe = rule.Exe.Trim();
            if (string.IsNullOrWhiteSpace(rule.Name)) rule.Name = Path.GetFileNameWithoutExtension(rule.Exe);
            rule.Arguments ??= OpenWithRule.DefaultArguments;
            rule.Extensions = (rule.Extensions ?? []).Select(OpenWithRule.NormalizeExtension).OfType<string>().Distinct().ToList();
        }
        s.WindowWidth = Math.Clamp(s.WindowWidth, LauncherSettings.MinWindowWidth, LauncherSettings.MaxWindowWidth);
        var home = s.Home ??= new();
        home.Recent = Math.Clamp(home.Recent, 0, HomeSettings.MaxRows);
        home.RecentlyOpened = Math.Clamp(home.RecentlyOpened, 0, HomeSettings.MaxRows);
        home.OpenWindows = Math.Clamp(home.OpenWindows, 0, HomeSettings.MaxOpenWindows);
        home.RecentSearches = Math.Clamp(home.RecentSearches, 0, HomeSettings.MaxRows);
        home.HiddenRecent = (home.HiddenRecent ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).TakeLast(HomeSettings.MaxHidden).ToList();
        home.Pinned = (home.Pinned ?? []).Where(p => p is not null && !string.IsNullOrWhiteSpace(p.Key))
            .DistinctBy(p => p.Key, StringComparer.Ordinal).Take(HomeSettings.MaxPinned).ToList();
        foreach (var pin in home.Pinned) pin.Title ??= "";
        home.HintDays = (home.HintDays ?? []).Where(p => GlazeLauncher.Hints.All.ContainsKey(p.Key) && p.Value > 0)
            .ToDictionary(p => p.Key, p => p.Value);
        home.SeenHints = (home.SeenHints ?? []).Where(GlazeLauncher.Hints.All.ContainsKey).Distinct().ToList();
        var search = s.Search ??= new();
        search.Providers ??= new();
        var sizes = search.SectionSizes ??= new();
        foreach (var (get, set) in SectionSizes.ByKind.Values) set(sizes, Math.Clamp(get(sizes), 0, SectionSizes.Max));
        search.SectionOrder = SectionOrder.Clean(search.SectionOrder);
        search.FileMinLetters = Math.Clamp(search.FileMinLetters, 1, SearchSettings.MaxFileMinLetters);
        search.RecentSearchesKeep = Math.Clamp(search.RecentSearchesKeep, 1, SearchHistory.MaxKeep);
        search.BuildFolders = BuildFolderRule.Clean(search.BuildFolders);
        search.RankAdjustments = RankAdjustments.Clean(search.RankAdjustments);
        // A template that isn't usable is kept as written (the user can fix it); the search falls back to the default.
        search.WebSearchUrl = search.WebSearchUrl?.Trim() is { Length: > 0 } webUrl ? webUrl : WebSearchProvider.DefaultUrl;
        var folders = s.Folders ??= new();
        folders.OpenIn = string.Equals(folders.OpenIn?.Trim(), FolderSettings.Tab, StringComparison.OrdinalIgnoreCase)
            ? FolderSettings.Tab : FolderSettings.Window;
        s.BrowserTabs ??= new();
        var favorites = s.Favorites ??= new();
        favorites.Folders = FavoriteSettings.CleanFolders(favorites.Folders);
        s.Navigation ??= new();
        s.Accessibility ??= new();
        s.Actions ??= new();
        var shell = s.Shell ??= new();
        shell.Default = ShellSettings.All.FirstOrDefault(v => string.Equals(v, shell.Default?.Trim(), StringComparison.OrdinalIgnoreCase)) ?? ShellSettings.Auto;
        var windowActions = s.WindowActions ??= new();
        windowActions.RestartTimeoutSeconds = Math.Clamp(windowActions.RestartTimeoutSeconds,
            WindowActionSettings.MinTimeoutSeconds, WindowActionSettings.MaxTimeoutSeconds);
        var processes = s.Processes ??= new();
        processes.RefreshSeconds = Math.Clamp(processes.RefreshSeconds, 0, ProcessSettings.MaxRefreshSeconds);
        s.FrontWindow ??= new();
        (s.Preview ??= new()).Clean();
        var border = s.FocusBorder ??= new();
        border.Color = border.Color?.Trim() ?? "";
        border.Width = Math.Clamp(border.Width, FocusBorderSettings.MinWidth, FocusBorderSettings.MaxWidth);
        border.CornerRadius = Math.Clamp(border.CornerRadius, 0, FocusBorderSettings.MaxRadius);
        (s.PresentMode ??= new()).Clean();
        var clipboard = s.Clipboard ??= new();
        clipboard.MaxSizeMB = Math.Clamp(clipboard.MaxSizeMB, ClipboardSettings.MinSizeMB, ClipboardSettings.MaxSizeLimitMB);
        clipboard.KeepEntries = Math.Clamp(clipboard.KeepEntries, 0, ClipboardSettings.KeepEntriesLimit);
        clipboard.KeepDays = Math.Clamp(clipboard.KeepDays, 0, ClipboardSettings.KeepDaysLimit);
        clipboard.ExcludedApps = ClipboardSettings.CleanApps(clipboard.ExcludedApps);
        // The text-only history's keys (100 entries, 7 days, memory only) don't carry over: the new defaults apply.
        foreach (var key in ClipboardSettings.RetiredKeys) clipboard.Unknown?.Remove(key);
        // Written by mistake until 2026-12-07 (a computed value, never read).
        s.PresentMode?.Unknown?.Remove("scale");
        var fileIndex = s.FileIndex ??= new();
        fileIndex.ExePath = string.IsNullOrWhiteSpace(fileIndex.ExePath) ? null : fileIndex.ExePath.Trim().Trim('"');
        var plugins = new Dictionary<string, PluginSettings>(StringComparer.Ordinal);
        foreach (var (id, plugin) in s.Plugins ?? [])
        {
            if (string.IsNullOrWhiteSpace(id)) continue;
            var p = plugin ?? new();
            var searches = new Dictionary<string, PluginSearchSettings>(StringComparer.Ordinal);
            foreach (var (searchId, searchSettings) in p.Searches ?? [])
            {
                if (searchSettings is null || string.IsNullOrWhiteSpace(searchId)) continue;
                if (searchSettings.SectionSize is { } size) searchSettings.SectionSize = Math.Clamp(size, 0, SectionSizes.Max);
                if (searchSettings.Prefix is { } prefix) searchSettings.Prefix = prefix.Trim() is { Length: <= 1 } one ? one : prefix.Trim()[..1];
                searches[searchId.Trim()] = searchSettings;
            }
            p.Searches = searches;
            plugins[id.Trim()] = p;
        }
        s.Plugins = plugins;
        return s;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _debounce?.Dispose();
    }
}
