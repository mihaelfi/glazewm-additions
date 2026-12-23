using System.Text.Json;

namespace GlazeLauncher;

/// <summary>What was picked: the item, the group it belongs to (an app's windows, a site's tabs), its kind and the
/// workspace it counts for.</summary>
internal readonly record struct Pick(string ItemKey, string? GroupKey, ResultKind Kind, string? Workspace);

/// <summary>Where a pick was made, from the window: the query as typed, the scope, the rank it was shown at among the
/// selectable rows (1 = first, 0 = unknown), how many results there were, and the typing trace
/// (<see cref="TypingTrace"/>).</summary>
internal readonly record struct PickContext(string Query, SearchScope Scope, int Rank, int Candidates, int? TopAt = null, int TopChanges = 0, PickEvidence? Evidence = null)
{
    /// <summary>The search box's text as typed (with <c>*</c> and <c>@N</c>; the scope's prefix is the chip), for recent
    /// searches; never stored in the ranking files.</summary>
    public string? Box { get; init; }
}

/// <summary>
/// What the user picked, kept in memory and stored in <c>%LOCALAPPDATA%\GlazeLauncher\ranking.db</c>
/// (<see cref="RankingDb"/>): a decaying score per item, per group and per workspace (half-life by kind,
/// <see cref="Ranking.HalfLifeDays"/>), the query → choice pairs (what was picked for which typed text), and a local pick
/// log for measuring. Ranking reads only memory; changes are written in the background 1.5 s after the last one.
/// The first <see cref="Load"/> imports the older <c>usage.json</c> and leaves that file as it was.
/// </summary>
internal sealed class UsageStore : IDisposable
{
    private sealed class Entry
    {
        public double Score;
        public long Last;
        public ResultKind Kind;
        public double HalfLife;
        public int Picks;
        public string? Group;
    }

    private sealed class Pair
    {
        public required string Query;
        public long Item;
        public ResultKind Kind;
        public double Score;
        public long Last;
        public int Picks;
        public bool Pinned;
        /// <summary>Its place in <see cref="_pairs"/>' order when the index was last built (<see cref="PairIndex"/>).</summary>
        public int Order;
    }

    private readonly string _jsonPath;
    private readonly RankingDb _db;
    private readonly Func<DateTime> _now;
    private readonly Lock _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Query, long Item), Pair> _pairs = [];
    // The pairs by the start of their text (PairIndex), built from _pairs when needed and dropped when a pair is added or
    // removed or a pin changes (PairsChanged).
    private PairIndex? _index;
    private readonly HashSet<string> _dirtyScores = new(StringComparer.Ordinal);
    private readonly HashSet<(string Query, long Item)> _dirtyPairs = [];
    private readonly List<PickRow> _pendingPicks = [];
    private bool _clearPairs, _clearHistory;
    private readonly Lock _writer = new();
    private int _failures;
    private bool _closing;
    public bool SaveFailed => Volatile.Read(ref _failures) != 0;
    public event Action? SaveStatusChanged;
    public Func<bool> Diagnostics { get; set; } = static () => false;
    public void BreakSequence() { lock (_gate) _lastPick = null; }
    private bool _loaded;
    private long _salt = Random.Shared.NextInt64();
    private (long Item, long Ticks)? _lastPick;
    private Dictionary<ResultKind, double>? _typical;
    private long _typicalTicks;
    private DateTime _lastPrune;
    private Timer? _saveTimer;

    /// <param name="path">The older <c>usage.json</c> to import once (default: the data folder's).</param>
    /// <param name="databasePath">Default: <c>ranking.db</c> in the data folder, or next to <paramref name="path"/>
    /// (tests) as <c>&lt;name&gt;.ranking.db</c>.</param>
    /// <param name="clock">UTC now (tests move it).</param>
    public UsageStore(string? path = null, string? databasePath = null, Func<DateTime>? clock = null)
    {
        _jsonPath = path ?? Paths.File("usage.json");
        _db = new RankingDb(databasePath ?? (path is null
            ? Paths.File("ranking.db")
            : Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".ranking.db")));
        _now = clock ?? (() => DateTime.UtcNow);
    }

    /// <summary>"Learn from what I pick" (<c>search.learnFromPicks</c>): query pairs and rank-based credit. Off, picks
    /// count 1 each as before. Optional diagnostics require learning too.</summary>
    public Func<bool> Learning { get; set; } = static () => true;

    public string DatabasePath => _db.DatabasePath;

    // ------------------------------------------------------------ loading and migration

    /// <summary>Opens the database (importing <c>usage.json</c> the first time) and reads it into memory. Without it the
    /// store works in memory only (tests, or a database that can't be opened: logged).</summary>
    public void Load()
    {
        try
        {
            _db.Open();
            var now = _now();
            var changes = new RankingChanges();
            if (_db.Meta("salt") is { } salt && long.TryParse(salt, out long s)) _salt = s;
            else changes.Meta["salt"] = _salt.ToString();
            bool migrate = _db.Meta("migratedFrom") is null;
            int imported = migrate ? Import(changes, now) : 0;
            lock (_gate)
            {
                foreach (var row in _db.LoadScores())
                {
                    if (Ranking.Decayed(row.Score, row.Last, now, row.HalfLifeDays) < Ranking.ForgetBelow)
                    {
                        changes.DeletedScores.Add(row.Key);
                        continue;
                    }
                    if (!_entries.ContainsKey(row.Key))
                        _entries[row.Key] = new Entry
                        {
                            Score = row.Score, Last = row.Last, Kind = row.Kind, HalfLife = row.HalfLifeDays, Picks = row.Picks, Group = row.Group,
                        };
                }
                foreach (var row in _db.LoadPairs())
                {
                    if (!row.Pinned && Ranking.Decayed(row.Score, row.Last, now, Ranking.QueryHalfLifeDays) < Ranking.ForgetBelow)
                    {
                        changes.DeletedPairs.Add((row.Query, row.Item));
                        continue;
                    }
                    _pairs[(row.Query, row.Item)] = new Pair
                    {
                        Query = row.Query, Item = row.Item, Kind = row.Kind, Score = row.Score, Last = row.Last, Picks = row.Picks, Pinned = row.Pinned,
                    };
                }
                foreach (var id in CapPairs(now)) changes.DeletedPairs.Add(id);
                PairsChanged();
                _lastPick = null; // Sequences never cross sessions.
                _typical = null;
                _loaded = true;
            }
            _db.Write(changes);
            int pruned = _db.PruneLog(now);
            _lastPrune = now;
            Log.Info($"usage: {_entries.Count} scores, {_pairs.Count} query pairs" + (migrate ? $", {imported} imported from usage.json (left as it was)" : "")
                + (pruned > 0 ? $", {pruned} old picks dropped" : ""));
        }
        catch (Exception e)
        {
            _loaded = false;
            Interlocked.Increment(ref _failures);
            Log.Error("usage load (ranking.db); learning in memory only", e);
            _db.Dispose();
        }
    }

    private sealed class LegacyEntry
    {
        public double Score { get; set; }
        public DateTime Last { get; set; }
    }

    /// <summary>The scores in <c>usage.json</c> (10-day half-life, global and <c>ws:N|key</c>) become rows with their kind's
    /// half-life; scores that had faded are left out. Marks the database migrated even without the file.</summary>
    private int Import(RankingChanges changes, DateTime now)
    {
        int count = 0;
        string source = "none";
        if (File.Exists(_jsonPath))
        {
            var info = new FileInfo(_jsonPath);
            source = $"{Path.GetFileName(_jsonPath)} {info.Length} bytes {info.LastWriteTimeUtc:O}";
            Dictionary<string, LegacyEntry>? legacy = null;
            try { legacy = JsonSerializer.Deserialize<Dictionary<string, LegacyEntry>>(File.ReadAllText(_jsonPath)); }
            catch (Exception e) { Log.Error("usage.json import", e); }
            lock (_gate)
            {
                foreach (var (key, old) in legacy ?? [])
                {
                    if (key.Length == 0) continue;
                    var last = (old.Last.Kind == DateTimeKind.Local ? old.Last.ToUniversalTime() : old.Last).Ticks;
                    if (Ranking.Decayed(old.Score, last, now, 10) < Ranking.ForgetBelow) continue;
                    var owner = WorkspaceOwner(key) ?? key;
                    var kind = Ranking.KindOf(owner);
                    var entry = new Entry
                    {
                        Score = old.Score, Last = last, Kind = kind, HalfLife = Ranking.HalfLifeFor(owner, kind),
                        Picks = Math.Max(1, (int)Math.Ceiling(old.Score)),
                    };
                    _entries[key] = entry;
                    changes.Scores.Add(Row(key, entry));
                    count++;
                }
            }
        }
        changes.Meta["migratedFrom"] = source;
        return count;
    }

    /// <summary>The key a <c>ws:N|key</c> row belongs to; null for other rows.</summary>
    private static string? WorkspaceOwner(string key)
    {
        if (!key.StartsWith("ws:", StringComparison.Ordinal)) return null;
        int bar = key.IndexOf('|');
        return bar < 0 ? null : key[(bar + 1)..];
    }

    // ------------------------------------------------------------ recording

    /// <summary>One use of <paramref name="key"/> (kind from its prefix), counted like a pick shown first.</summary>
    public void Record(string key, string? workspace) => Record(new Pick(key, null, Ranking.KindOf(key), workspace), null);

    /// <summary>
    /// A pick: adds to the item's, its group's and its workspace row's scores (more when it wasn't shown first, while
    /// learning), to the pair for the typed text (while learning), and optionally records a diagnostic event without the text. Picks of a clipboard
    /// entry, a calculation or an environment variable, or made in their scopes, are neither learned for the text nor logged.
    /// </summary>
    public void Record(Pick pick, PickContext? where)
    {
        if (pick.ItemKey.Length == 0) return;
        var now = _now();
        bool learn = Learning();
        double credit = learn && where is { Rank: > 1 } ? Ranking.LowerCredit : Ranking.TopCredit;
        bool open = learn && where is { } w && !Ranking.IsPrivate(pick.Kind) && !Ranking.IsPrivate(w.Scope);
        lock (_gate)
        {
            Bump(pick.ItemKey, pick.Kind, Ranking.HalfLifeFor(pick.ItemKey, pick.Kind), credit, now, pick.GroupKey);
            if (pick.GroupKey is { Length: > 0 } group) Bump(group, pick.Kind, Ranking.GroupHalfLifeDays, credit, now, null);
            var stable = StableKey(pick.ItemKey, pick.GroupKey);
            if (pick.Workspace is not null) Bump(WsKey(pick.Workspace, stable), pick.Kind, Ranking.HalfLifeFor(stable, pick.Kind), credit, now, null);

            long item = Ranking.Hash(_salt, pick.ItemKey);
            if (open && where is { } at)
            {
                var query = ExactKey(at.Query);
                if (query.Length > 0)
                {
                    var pair = PairFor(query, item, pick.Kind);
                    pair.Score = Ranking.Decayed(pair.Score, pair.Last, now, Ranking.QueryHalfLifeDays) + credit;
                    pair.Last = now.Ticks;
                    pair.Picks++;
                    _dirtyPairs.Add((query, item));
                }
                if (Diagnostics())
                {
                    var local = now.ToLocalTime();
                    _pendingPicks.Add(new PickRow(now.Ticks, "", item, pick.Kind, at.Rank, at.Candidates, _lastPick?.Item,
                        _lastPick is { } previous ? (int)Math.Min(int.MaxValue, (now.Ticks - previous.Ticks) / TimeSpan.TicksPerSecond) : null,
                        local.Hour, (int)local.DayOfWeek, (at.Query ?? "").Trim().Length, at.TopAt, at.TopChanges, learn, at.Evidence));
                    _lastPick = (item, now.Ticks);
                }
                else _lastPick = null;
            }
            else _lastPick = null;
            _typical = null;
        }
        ScheduleSave();
    }

    private Pair PairFor(string query, long item, ResultKind kind)
    {
        if (!_pairs.TryGetValue((query, item), out var pair))
        {
            _pairs[(query, item)] = pair = new Pair { Query = query, Item = item, Kind = kind, Last = _now().Ticks };
            PairsChanged();
        }
        return pair;
    }

    /// <summary>Called under the lock whenever a pair is added or removed or a pin changes: the index is built again when
    /// next needed.</summary>
    private void PairsChanged() => _index = null;

    /// <summary>The pairs that can count for <paramref name="text"/> (non-empty), in <see cref="_pairs"/>' order; under the lock.</summary>
    private Pair[] PairsFor(string text) => Index().For(text);

    private PairIndex Index() => _index ??= new PairIndex(_pairs.Values);

    /// <summary>
    /// The pairs by the start of their text. A pair counts for a typed text only when one text starts the other
    /// (<see cref="Ranking.QueryWeightFor"/>), so for one typed letter only the pairs with that first letter can, and for
    /// more only those with the same first two letters plus the one-letter pairs of its first letter. Every list keeps the
    /// order of the pairs it was built from (<see cref="Pair.Order"/>), so the weights add up exactly as in a scan.
    /// </summary>
    private sealed class PairIndex
    {
        private readonly Dictionary<char, Pair[]> _first;
        private readonly Dictionary<int, Pair[]> _firstTwo;
        private readonly Dictionary<char, Pair[]> _oneLetter;
        private readonly Dictionary<int, Pair[]> _merged = [];

        /// <summary>The pinned item per text; the last pinned pair in order wins, as in a scan.</summary>
        public Dictionary<string, long> Pinned { get; } = new(StringComparer.Ordinal);

        public PairIndex(IEnumerable<Pair> pairs)
        {
            var first = new Dictionary<char, List<Pair>>();
            var firstTwo = new Dictionary<int, List<Pair>>();
            var oneLetter = new Dictionary<char, List<Pair>>();
            int order = 0;
            foreach (var pair in pairs)
            {
                var q = pair.Query;
                if (q.Length == 0) continue;
                pair.Order = order++;
                Add(first, q[0], pair);
                if (q.Length == 1) Add(oneLetter, q[0], pair);
                else Add(firstTwo, Key(q), pair);
                if (pair.Pinned) Pinned[q] = pair.Item;
            }
            _first = first.ToDictionary(e => e.Key, e => e.Value.ToArray());
            _firstTwo = firstTwo.ToDictionary(e => e.Key, e => e.Value.ToArray());
            _oneLetter = oneLetter.ToDictionary(e => e.Key, e => e.Value.ToArray());

            static void Add<TKey>(Dictionary<TKey, List<Pair>> lists, TKey key, Pair pair) where TKey : notnull
            {
                if (!lists.TryGetValue(key, out var list)) lists[key] = list = [];
                list.Add(pair);
            }
        }

        private static int Key(string text) => text[0] << 16 | text[1];

        public Pair[] For(string text)
        {
            if (text.Length == 1) return _first.GetValueOrDefault(text[0]) ?? [];
            int key = Key(text);
            var two = _firstTwo.GetValueOrDefault(key) ?? [];
            var one = _oneLetter.GetValueOrDefault(text[0]) ?? [];
            if (one.Length == 0) return two;
            if (two.Length == 0) return one;
            if (_merged.TryGetValue(key, out var merged)) return merged;
            merged = new Pair[two.Length + one.Length];
            for (int i = 0, a = 0, b = 0; i < merged.Length; i++)
                merged[i] = b == one.Length || a < two.Length && two[a].Order < one[b].Order ? two[a++] : one[b++];
            return _merged[key] = merged;
        }
    }

    /// <summary>Past <see cref="Ranking.MaxPairs"/>, drops the weakest pairs that aren't pinned (lowest decayed score, then the
    /// oldest) and returns them for deleting from the database; under the lock.</summary>
    private List<(string Query, long Item)> CapPairs(DateTime now)
    {
        var dropped = new List<(string Query, long Item)>();
        int excess = _pairs.Count - Ranking.MaxPairs;
        if (excess <= 0) return dropped;
        var weakest = _pairs.Values.Where(p => !p.Pinned)
            .Select(p => (Pair: p, Score: Ranking.Decayed(p.Score, p.Last, now, Ranking.QueryHalfLifeDays)))
            .OrderBy(x => x.Score).ThenBy(x => x.Pair.Last).ThenBy(x => x.Pair.Query, StringComparer.Ordinal).ThenBy(x => x.Pair.Item)
            .Take(excess).Select(x => x.Pair).ToList();
        foreach (var pair in weakest)
        {
            _pairs.Remove((pair.Query, pair.Item));
            _dirtyPairs.Remove((pair.Query, pair.Item));
            dropped.Add((pair.Query, pair.Item));
        }
        if (dropped.Count > 0) PairsChanged();
        return dropped;
    }

    /// <summary>Called under the lock.</summary>
    private void Bump(string key, ResultKind kind, double halfLife, double credit, DateTime now, string? group)
    {
        if (!_entries.TryGetValue(key, out var e)) _entries[key] = e = new Entry { Last = now.Ticks };
        e.Score = Ranking.Decayed(e.Score, e.Last, now, e.HalfLife > 0 ? e.HalfLife : halfLife) + credit;
        e.Last = now.Ticks;
        e.Kind = kind;
        e.HalfLife = halfLife;
        e.Picks++;
        if (group is not null) e.Group = group;
        _dirtyScores.Add(key);
    }

    /// <summary>The key workspace rows use: the group (an app's windows) when there is one, else the item.</summary>
    private static string StableKey(string item, string? group) => group is { Length: > 0 } ? group : item;

    private static string WsKey(string workspace, string key) => $"ws:{workspace}|{key}";

    // ------------------------------------------------------------ reading

    public double Global(string key) => Get(key);

    /// <summary>The score on one workspace. Runs for every result on every keystroke, so the "ws:N|key" name is built on
    /// the stack, not as a new string.</summary>
    public double ForWorkspace(string? workspace, string key) => ForWorkspace(workspace, key, _now());

    private double ForWorkspace(string? workspace, string key, DateTime now)
    {
        if (workspace is null) return 0;
        int length = 3 + workspace.Length + 1 + key.Length;
        if (length > 512 || !_entries.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup)) return Get(WsKey(workspace, key), now);
        Span<char> name = stackalloc char[length];
        "ws:".CopyTo(name);
        workspace.CopyTo(name[3..]);
        name[3 + workspace.Length] = '|';
        key.CopyTo(name[(4 + workspace.Length)..]);
        return lookup.TryGetValue(name, out var e) ? Decayed(e, now) : 0;
    }

    /// <summary>How many scores are kept (tests).</summary>
    internal int Count { get { lock (_gate) return _entries.Count; } }

    /// <summary>How many query pairs and pins are kept.</summary>
    public (int Pairs, int Pins) LearnedCounts
    {
        get { lock (_gate) return (_pairs.Count, _pairs.Values.Count(p => p.Pinned)); }
    }

    // Old versions stored exactly 12 UTF-16 units for many different queries.
    // They cannot safely win. Let the owner inspect and retire these pins explicitly.
    public string[] AmbiguousPins()
    {
        lock (_gate) return _pairs.Values.Where(p => p.Pinned && p.Query.Length == Ranking.MaxQueryLength)
            .Select(p => p.Query).Distinct().Order().ToArray();
    }

    public void RetireAmbiguousPins()
    {
        lock (_gate)
        {
            foreach (var p in _pairs.Values.Where(p => p.Pinned && p.Query.Length == Ranking.MaxQueryLength).ToArray())
                RemovePair(p);
        }
        ScheduleSave();
    }

    /// <summary>Most-used keys for a workspace (falling back to global), best first.</summary>
    public IEnumerable<(string Key, double Score)> Top(string? workspace, int count)
    {
        var now = _now();
        var prefix = workspace is null ? null : $"ws:{workspace}|";
        List<(string Key, double Score)> scored;
        lock (_gate)
            scored = _entries.Keys
                .Where(k => !k.StartsWith("ws:", StringComparison.Ordinal))
                .Select(k => (Key: k, Score: Get(k, now) * 0.4 + (prefix is null ? 0 : Get(prefix + k, now))))
                .Where(x => x.Score > 0.05)
                .ToList();
        return scored.OrderByDescending(x => x.Score).Take(count);
    }

    private double Get(string key) => Get(key, _now());

    private double Get(string key, DateTime now) => _entries.TryGetValue(key, out var e) ? Decayed(e, now) : 0;

    private static double Decayed(Entry e, DateTime now) => Ranking.Decayed(e.Score, e.Last, now, e.HalfLife > 0 ? e.HalfLife : 30);

    /// <summary>The salted hash the query pairs and the log store an item key as.</summary>
    public long HashOf(string itemKey) => Ranking.Hash(_salt, itemKey);

    /// <summary>
    /// What the query pairs say for <paramref name="text"/>, worked out once per keystroke: each item's summed weight
    /// (<see cref="Ranking.QueryWeightFor"/>), the latched item (≥ <see cref="Ranking.LatchPicks"/> picks for exactly this
    /// text, still ≥ <see cref="Ranking.LatchMinScore"/>, the strongest such pair) and the pinned one. Not learning: only
    /// the pin.
    /// </summary>
    public QueryView ForQuery(string text, bool learn) => Lookup(ExactKey(text), learn);

    // Previous releases used a plain 12-character prefix as an exact identity. Keep those
    // rows only as weak prefix evidence. New keys disambiguate without storing the rest.
    private string ExactKey(string text)
    {
        string normalized = text.Trim().ToLowerInvariant();
        if (normalized.Length < Ranking.MaxQueryLength) return normalized;
        var prefix = normalized[..Ranking.MaxQueryLength];
        if (char.IsHighSurrogate(prefix[^1])) prefix = prefix[..^1] + "\uFFFD";
        return prefix + "\u001f" + HashOf(normalized).ToString("X16");
    }

    private static string DisplayKey(string key) =>
        key.Length > Ranking.MaxQueryLength ? key[..Ranking.MaxQueryLength] + "…" : key;

    private QueryView Lookup(string t, bool learn)
    {
        if (t.Length == 0) return QueryView.Empty;
        var now = _now();
        Dictionary<long, double>? scores = null;
        long? latched = null, pinned = null;
        double latchScore = 0;
        lock (_gate)
        {
            if (_pairs.Count == 0) return QueryView.Empty;
            var candidates = PairsFor(t);
            // A pair is pinned for exactly its own text; the last one in _pairs' order wins, as when every pair was scanned.
            if (_index!.Pinned.TryGetValue(t, out long pin)) pinned = pin;
            if (!learn) return pinned is null ? QueryView.Empty : new QueryView(t, null, null, pinned);
            foreach (var pair in candidates)
            {
                double w = Ranking.QueryWeightFor(t, pair.Query);
                if (w == 0) continue;
                bool exact = pair.Query.Length == t.Length;
                double s = Ranking.Decayed(pair.Score, pair.Last, now, Ranking.QueryHalfLifeDays);
                scores ??= [];
                scores[pair.Item] = scores.GetValueOrDefault(pair.Item) + w * s;
                if (exact && pair.Picks >= Ranking.LatchPicks && s >= Ranking.LatchMinScore && s > latchScore)
                    (latched, latchScore) = (pair.Item, s);
            }
        }
        return scores is null && pinned is null ? QueryView.Empty : new QueryView(t, scores, latched, pinned);
    }

    /// <summary>UTC now by the store's clock: a search reads it once for all its results' <see cref="Boost"/>.</summary>
    public DateTime Now() => _now();

    /// <summary>
    /// The usage boost of one result (<see cref="Ranking.MaxBoost"/> at most). Learning:
    /// 12·s(S/Kp) + 6·s(W/Kp) + 25·s(A/3) with S = item + ½·group, W its workspace score, Kp the kind's typical score
    /// (<see cref="Typical"/>) and A the query pairs' weight. Not learning: the older min(4·S, 12) + min(8·W, 24).
    /// </summary>
    public double Boost(string itemKey, string? groupKey, ResultKind kind, string? workspace, QueryView view, long hash, bool learn) =>
        Boost(itemKey, groupKey, kind, workspace, view, hash, learn, _now());

    /// <summary><see cref="Boost(string, string?, ResultKind, string?, QueryView, long, bool)"/> at <paramref name="now"/>.</summary>
    public double Boost(string itemKey, string? groupKey, ResultKind kind, string? workspace, QueryView view, long hash, bool learn, DateTime now) =>
        Boost(itemKey, groupKey, kind, workspace, view, hash, learn, now, out _);

    // Both rules see the same usage snapshot, with no second database or workspace lookup.
    internal double Boost(string itemKey, string? groupKey, ResultKind kind, string? workspace, QueryView view, long hash,
        bool learn, DateTime now, out double legacy)
    {
        double s = Get(itemKey, now) + (groupKey is { Length: > 0 } g ? 0.5 * Get(g, now) : 0);
        double w = ForWorkspace(workspace, StableKey(itemKey, groupKey), now);
        legacy = Math.Min(s * 4, 12) + Math.Min(w * 8, 24);
        if (!learn) return legacy;
        double kp = Typical(kind, now);
        double a = view.Weight(hash);
        return Math.Min(Ranking.MaxBoost, Ranking.ItemWeight * Ranking.Saturate(s / kp) + Ranking.WorkspaceWeight * Ranking.Saturate(w / kp)
            + Ranking.QueryWeight * Ranking.Saturate(a / Ranking.QueryScale));
    }

    /// <summary>Kp: a normal amount of use for a kind, the median of its <see cref="Ranking.TypicalOf"/> best item scores
    /// (item + ½·group), at least 1. So a kind used all the time (tabs) gets no more out of it than one used now and then
    /// (apps). Worked out again after a pick, and every 10 minutes as scores fade.</summary>
    public double Typical(ResultKind kind) => Typical(kind, _now());

    private double Typical(ResultKind kind, DateTime now)
    {
        var typical = _typical;
        if (typical is null || now.Ticks - _typicalTicks > TimeSpan.TicksPerMinute * 10)
        {
            lock (_gate)
            {
                var byKind = new Dictionary<ResultKind, List<double>>();
                foreach (var (key, e) in _entries)
                {
                    if (key.StartsWith("ws:", StringComparison.Ordinal) || Ranking.IsGroupKey(key)) continue;
                    double s = Decayed(e, now) + (e.Group is { } g ? 0.5 * Get(g, now) : 0);
                    if (!byKind.TryGetValue(e.Kind, out var list)) byKind[e.Kind] = list = [];
                    list.Add(s);
                }
                typical = [];
                foreach (var (k, list) in byKind)
                {
                    list.Sort((a, b) => b.CompareTo(a));
                    int n = Math.Min(list.Count, Ranking.TypicalOf);
                    double median = n % 2 == 1 ? list[n / 2] : (list[n / 2 - 1] + list[n / 2]) / 2;
                    typical[k] = Math.Max(1, median);
                }
                _typical = typical;
                _typicalTicks = now.Ticks;
            }
        }
        return typical.GetValueOrDefault(kind, 1);
    }

    // ------------------------------------------------------------ explaining and controlling

    /// <summary>One line on why a result is where it is ("Picked 9× for 'ch' · last 2 h ago"); null when usage plays no part.</summary>
    public string? Explain(string itemKey, string? groupKey, string text, bool learn)
    {
        var now = _now();
        var t = ExactKey(text);
        long item = HashOf(itemKey);
        long? latched = learn && t.Length > 0 ? Lookup(t, true).Latched : null;
        lock (_gate)
        {
            if (t.Length > 0)
            {
                Pair? exact = _pairs.GetValueOrDefault((t, item));
                if (exact is { Pinned: true }) return $"Pinned first for '{DisplayKey(t)}'";
                if (learn)
                {
                    if (exact is not null && latched == item)
                        return $"First for '{DisplayKey(t)}': picked {exact.Picks}× · last {Ago(exact.Last, now)}";
                    if (exact is not null) return $"Picked {exact.Picks}× for '{DisplayKey(t)}' · last {Ago(exact.Last, now)}";
                    var related = PairsFor(t).Where(p => p.Item == item && Ranking.QueryWeightFor(t, p.Query) > 0)
                        .OrderByDescending(p => p.Picks).ThenByDescending(p => p.Last).FirstOrDefault();
                    if (related is not null) return $"Picked {related.Picks}× for '{DisplayKey(related.Query)}' · last {Ago(related.Last, now)}";
                }
            }
            if (_entries.GetValueOrDefault(itemKey) is { } e && Decayed(e, now) >= Ranking.ForgetBelow)
                return $"Opened {e.Picks}× · last {Ago(e.Last, now)}";
            if (groupKey is { Length: > 0 } g && _entries.GetValueOrDefault(g) is { } ge && Decayed(ge, now) >= Ranking.ForgetBelow)
                return $"Its app or site opened {ge.Picks}× · last {Ago(ge.Last, now)}";
        }
        return null;
    }

    internal static string Ago(long ticks, DateTime now)
    {
        var span = now - new DateTime(ticks, DateTimeKind.Utc);
        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        if (span < TimeSpan.FromDays(2)) return "yesterday";
        return $"{(int)span.TotalDays} days ago";
    }

    public bool IsPinned(string text, string itemKey)
    {
        var t = ExactKey(text);
        lock (_gate) return t.Length > 0 && _pairs.GetValueOrDefault((t, HashOf(itemKey))) is { Pinned: true };
    }

    /// <summary>Whether any pair lifts the item while <paramref name="text"/> is typed (what "Forget for" removes).</summary>
    public bool HasQueryMemory(string text, string itemKey)
    {
        var t = ExactKey(text);
        long item = HashOf(itemKey);
        lock (_gate) return t.Length > 0 && PairsFor(t).Any(p => p.Item == item && Ranking.QueryWeightFor(t, p.Query) > 0);
    }

    public bool HasUsage(string itemKey)
    {
        long item = HashOf(itemKey);
        lock (_gate) return _entries.ContainsKey(itemKey) || _pairs.Values.Any(p => p.Item == item);
    }

    /// <summary>Puts the item first for exactly this text until unpinned; another pin for the same text replaces it.</summary>
    public void Pin(string text, string itemKey, ResultKind kind)
    {
        var t = ExactKey(text);
        if (t.Length == 0) return;
        long item = HashOf(itemKey);
        lock (_gate)
        {
            foreach (var other in _pairs.Values.Where(p => p.Query == t && p.Pinned && p.Item != item))
            {
                other.Pinned = false;
                _dirtyPairs.Add((other.Query, other.Item));
            }
            PairFor(t, item, kind).Pinned = true;
            _dirtyPairs.Add((t, item));
            PairsChanged();
        }
        ScheduleSave();
    }

    public void Unpin(string text, string itemKey)
    {
        var t = ExactKey(text);
        lock (_gate)
        {
            if (_pairs.GetValueOrDefault((t, HashOf(itemKey))) is not { Pinned: true } pair) return;
            pair.Pinned = false;
            _dirtyPairs.Add((pair.Query, pair.Item));
            PairsChanged();
        }
        ScheduleSave();
    }

    /// <summary>Removes every pair that lifts the item while <paramref name="text"/> is typed (the same text, longer ones
    /// it starts, shorter ones that start it), its pin included.</summary>
    public void ForgetForQuery(string text, string itemKey)
    {
        var t = ExactKey(text);
        if (t.Length == 0) return;
        long item = HashOf(itemKey);
        lock (_gate)
        {
            foreach (var pair in PairsFor(t).Where(p => p.Item == item && Ranking.QueryWeightFor(t, p.Query) > 0).ToList())
                RemovePair(pair);
        }
        ScheduleSave();
    }

    /// <summary>Removes the item's score, its workspace rows (when it has no group: a group's rows belong to the whole app
    /// or site) and all its pairs.</summary>
    public void ForgetUsage(string itemKey, string? groupKey)
    {
        long item = HashOf(itemKey);
        lock (_gate)
        {
            RemoveScore(itemKey);
            if (groupKey is not { Length: > 0 })
            {
                var suffix = "|" + itemKey;
                foreach (var key in _entries.Keys.Where(k => k.StartsWith("ws:", StringComparison.Ordinal) && k.EndsWith(suffix, StringComparison.Ordinal)).ToList())
                    RemoveScore(key);
            }
            foreach (var pair in _pairs.Values.Where(p => p.Item == item).ToList()) RemovePair(pair);
            _typical = null;
        }
        ScheduleSave();
    }

    /// <summary>"Remove from Recent": the score behind the home screen's Recent rows (<paramref name="usageKey"/>, and its
    /// per-workspace rows), so it leaves Recent until it's used again. What was learned for typed text and pins stay.</summary>
    public void ForgetRecent(string usageKey)
    {
        lock (_gate)
        {
            RemoveScore(usageKey);
            var suffix = "|" + usageKey;
            foreach (var key in _entries.Keys.Where(k => k.StartsWith("ws:", StringComparison.Ordinal) && k.EndsWith(suffix, StringComparison.Ordinal)).ToList())
                RemoveScore(key);
            _typical = null;
        }
        ScheduleSave();
    }

    /// <summary>Clear learned query pairs, optionally keeping explicit pins. Item scores (the home screen's Recent) and the log stay.</summary>
    public void ResetLearned(bool preservePins = false)
    {
        lock (_gate)
        {
            var pins = preservePins ? _pairs.Values.Where(p => p.Pinned).ToArray() : [];
            _pairs.Clear();
            _dirtyPairs.Clear();
            _clearPairs = true;
            foreach (var pin in pins)
            {
                PairFor(pin.Query, pin.Item, pin.Kind).Pinned = true;
                _dirtyPairs.Add((pin.Query, pin.Item));
            }
            PairsChanged();
        }
        ScheduleSave();
        Log.Info("usage: learned ordering reset");
    }

    // Explicit separate command. Drop pending writes as well as persisted data.
    public void ClearHistory()
    {
        lock (_gate)
        {
            _entries.Clear();
            _pairs.Clear();
            _dirtyScores.Clear();
            _dirtyPairs.Clear();
            _pendingPicks.Clear();
            _lastPick = null;
            _typical = null;
            _clearHistory = _clearPairs = true;
            PairsChanged();
        }
        ScheduleSave();
    }

    private void RemoveScore(string key)
    {
        if (_entries.Remove(key)) _dirtyScores.Add(key);
    }

    private void RemovePair(Pair pair)
    {
        _pairs.Remove((pair.Query, pair.Item));
        _dirtyPairs.Add((pair.Query, pair.Item));
        PairsChanged();
    }

    // ------------------------------------------------------------ saving

    private void ScheduleSave()
    {
        if (!_loaded) return;
        _saveTimer ??= new Timer(_ => Flush(), null, Timeout.Infinite, Timeout.Infinite);
        _saveTimer.Change(1500, Timeout.Infinite);
    }

    /// <summary>Writes what changed now and folds the database's log back into it (on quit, before shut down).</summary>
    public void Save()
    {
        Flush();
        try
        {
            if (_db.IsOpen) _db.Checkpoint();
        }
        catch (Exception e) { Log.Error("usage checkpoint (ranking.db)", e); }
    }

    /// <summary>Writes what changed and closes the database.</summary>
    public void Dispose()
    {
        lock (_writer)
        {
            _closing = true;
            _saveTimer?.Dispose();
            FlushCore();
            _loaded = false;
            _db.Dispose();
        }
    }

    private static ScoreRow Row(string key, Entry e) => new(key, e.Kind, e.HalfLife, e.Score, e.Last, e.Picks, e.Group);

    private void Flush()
    {
        lock (_writer) FlushCore();
    }

    private void FlushCore()
    {
        if (!_loaded || !_db.IsOpen) return;
        var now = _now();
        var changes = new RankingChanges();
        lock (_gate)
        {
            foreach (var key in _dirtyScores)
            {
                if (_entries.TryGetValue(key, out var e) && Decayed(e, now) >= Ranking.ForgetBelow) changes.Scores.Add(Row(key, e));
                else changes.DeletedScores.Add(key);
            }
            changes.ClearHistory = _clearHistory;
            _clearHistory = false;
            changes.ClearPairs = _clearPairs;
            changes.DeletedPairs.AddRange(CapPairs(now));
            foreach (var id in _dirtyPairs)
            {
                if (_pairs.TryGetValue(id, out var p))
                    changes.Pairs.Add(new PairRow(p.Query, p.Item, p.Kind, p.Score, p.Last, p.Picks, p.Pinned));
                else if (!_clearPairs) changes.DeletedPairs.Add(id);
            }
            changes.Picks.AddRange(_pendingPicks);
            _dirtyScores.Clear();
            _dirtyPairs.Clear();
            _pendingPicks.Clear();
            _clearPairs = false;
        }
        try
        {
            _db.Write(changes);
        }
        catch (Exception e)
        {
            // Requeue identities, never old values. A concurrent reset or erase wins over this batch.
            lock (_gate)
            {
                if (!_clearHistory)
                {
                    _clearHistory |= changes.ClearHistory;
                    foreach (var row in changes.Scores) _dirtyScores.Add(row.Key);
                    _dirtyScores.UnionWith(changes.DeletedScores);
                    if (!_clearPairs)
                    {
                        _clearPairs |= changes.ClearPairs;
                        foreach (var row in changes.Pairs) _dirtyPairs.Add((row.Query, row.Item));
                        _dirtyPairs.UnionWith(changes.DeletedPairs);
                    }
                    _pendingPicks.InsertRange(0, changes.Picks);
                }
            }
            int failures = Interlocked.Increment(ref _failures);
            if (failures == 1) SaveStatusChanged?.Invoke();
            if (!_closing && failures <= 4) _saveTimer?.Change(1500 << (failures - 1), Timeout.Infinite);
            Log.Error("usage save (ranking.db)", e);
            return;
        }
        if (Interlocked.Exchange(ref _failures, 0) != 0) SaveStatusChanged?.Invoke();
        // A prune failure must never replay a committed pick.
        try
        {
            if (now - _lastPrune > TimeSpan.FromDays(1))
            {
                _db.PruneLog(now);
                _lastPrune = now;
            }
        }
        catch (Exception e) { Log.Error("usage maintenance (ranking.db)", e); }
    }

    /// <summary>The whole pick log, oldest first (for the report), after writing what's pending.</summary>
    public List<PickRow> ReadPicks()
    {
        Flush();
        try { return _db.IsOpen ? _db.ReadPicks() : []; }
        catch (Exception e)
        {
            Log.Error("pick log read", e);
            return [];
        }
    }

    /// <summary>The pick log lines not yet written (tests).</summary>
    internal IReadOnlyList<PickRow> PendingPicks { get { lock (_gate) return [.. _pendingPicks]; } }

    /// <summary>Every pair in the store's own order (tests: the index must give what a scan of these gives).</summary>
    internal List<(string Query, long Item, double Score, long Last, int Picks, bool Pinned)> PairSnapshot()
    {
        lock (_gate) return _pairs.Values.Select(p => (p.Query, p.Item, p.Score, p.Last, p.Picks, p.Pinned)).ToList();
    }
}

/// <summary>The query pairs' answer for one typed text (<see cref="UsageStore.ForQuery"/>): summed weight per item hash,
/// the latched item and the pinned one.</summary>
internal sealed class QueryView(string text, Dictionary<long, double>? weights, long? latched, long? pinned)
{
    public static readonly QueryView Empty = new("", null, null, null);

    public string Text => text;
    public long? Latched => latched;
    public long? Pinned => pinned;
    public bool IsEmpty => weights is null && pinned is null;

    /// <summary>The summed weight per item hash (tests).</summary>
    internal IReadOnlyDictionary<long, double>? Weights => weights;

    public double Weight(long hash) => weights is not null && weights.TryGetValue(hash, out var w) ? w : 0;

    /// <summary>2 pinned, 1 latched, else 0: compared before the match tier.</summary>
    public int Lead(long hash) => hash == pinned ? 2 : hash == latched ? 1 : 0;
}
