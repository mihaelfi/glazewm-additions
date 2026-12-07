using System.Text.Json;

namespace GlazeLauncher;

/// <summary>
/// Frecency per item, globally and per workspace, stored in %LOCALAPPDATA%\GlazeLauncher\usage.json.
/// Each use adds 1 to a score that halves every <see cref="HalfLifeDays"/> days.
/// </summary>
internal sealed class UsageStore(string? path = null)
{
    private const double HalfLifeDays = 10;
    private readonly string _filePath = path ?? Paths.File("usage.json");

    private sealed class Entry
    {
        public double Score { get; set; }
        public DateTime Last { get; set; }
    }

    private Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private Timer? _saveTimer;

    public void Load()
    {
        try
        {
            if (File.Exists(_filePath))
                _entries = JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(_filePath)) ?? new();
        }
        catch (Exception e) { Log.Error("usage load", e); }
    }

    public void Record(string key, string? workspace)
    {
        var now = DateTime.UtcNow;
        Bump(key, now);
        if (workspace is not null) Bump(WsKey(workspace, key), now);
        ScheduleSave();
    }

    public double Global(string key) => Get(key);

    /// <summary>The score on one workspace. Runs for every result on every keystroke, so the "ws:N|key" name is built on
    /// the stack, not as a new string.</summary>
    public double ForWorkspace(string? workspace, string key)
    {
        if (workspace is null) return 0;
        int length = 3 + workspace.Length + 1 + key.Length;
        if (length > 512 || !_entries.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup)) return Get(WsKey(workspace, key));
        Span<char> name = stackalloc char[length];
        "ws:".CopyTo(name);
        workspace.CopyTo(name[3..]);
        name[3 + workspace.Length] = '|';
        key.CopyTo(name[(4 + workspace.Length)..]);
        return lookup.TryGetValue(name, out var e) ? Decayed(e) : 0;
    }

    /// <summary>How many items have a score (tests).</summary>
    internal int Count { get { lock (_entries) return _entries.Count; } }

    /// <summary>Most-used keys for a workspace (falling back to global), best first.</summary>
    public IEnumerable<(string Key, double Score)> Top(string? workspace, int count)
    {
        var prefix = workspace is null ? null : $"ws:{workspace}|";
        return _entries.Keys
            .Where(k => !k.StartsWith("ws:", StringComparison.Ordinal))
            .Select(k => (Key: k, Score: Get(k) * 0.4 + (prefix is null ? 0 : Get(prefix + k))))
            .Where(x => x.Score > 0.05)
            .OrderByDescending(x => x.Score)
            .Take(count);
    }

    private static string WsKey(string workspace, string key) => $"ws:{workspace}|{key}";

    private double Get(string key) => _entries.TryGetValue(key, out var e) ? Decayed(e) : 0;

    private static double Decayed(Entry e)
    {
        var days = (DateTime.UtcNow - e.Last).TotalDays;
        return e.Score * Math.Pow(0.5, days / HalfLifeDays);
    }

    private void Bump(string key, DateTime now)
    {
        var current = Get(key);
        lock (_entries) _entries[key] = new Entry { Score = current + 1, Last = now };
    }

    private void ScheduleSave()
    {
        _saveTimer ??= new Timer(_ => Save(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(1500, Timeout.Infinite);
    }

    /// <summary>A score below this is too small to rank anything (a single use, about 66 days ago): not saved.</summary>
    internal const double ForgetBelow = 0.01;

    /// <summary>Saves the scores, leaving out the ones that have faded away, so the file doesn't grow with every file
    /// ever opened.</summary>
    public void Save()
    {
        try
        {
            Dictionary<string, Entry> snapshot;
            lock (_entries)
            {
                foreach (var key in _entries.Keys.Where(key => Get(key) < ForgetBelow).ToList()) _entries.Remove(key);
                snapshot = new(_entries);
            }
            var tmp = _filePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(snapshot));
            File.Move(tmp, _filePath, overwrite: true);
        }
        catch (Exception e) { Log.Error("usage save", e); }
    }
}
