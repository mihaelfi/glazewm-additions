using Microsoft.Data.Sqlite;

namespace GlazeLauncher;

/// <summary>A search the user typed and opened a result from.</summary>
/// <param name="Text">The search box's text as typed (without the scope's prefix, which became the chip).</param>
/// <param name="Scope">The scope it was typed in, by <see cref="SearchHistory.ScopeToken"/>.</param>
/// <param name="Last">When it was last used (UTC).</param>
/// <param name="Count">How many times it opened something.</param>
/// <param name="ResultId">The result it opened last time (<see cref="ResultItem.Id"/>), for Open again.</param>
/// <param name="ResultTitle">That result's title, shown on the row.</param>
internal sealed record RecentSearch(long Id, string Text, string Scope, DateTime Last, int Count, string? ResultId, string? ResultTitle);

/// <summary>
/// Recent searches (<see cref="RecentSearchProvider"/>, the <c>;</c> scope): kept in memory, newest first, and in
/// <c>search-history.db</c> in the data folder (SQLite; readable by this account only, deleted rows overwritten). The same
/// text in the same scope (case and spacing aside) is one entry: using it again moves it to the top. Only the newest
/// <c>search.recentSearchesKeep</c> are kept. Reads are from memory; writes go to the database in the background, in order.
/// </summary>
internal sealed class SearchHistory : IDisposable
{
    public const int DefaultKeep = 200, MaxKeep = 1000;
    public const int MaxTextLength = 500, MaxTitleLength = 200;
    public const string FileName = "search-history.db";

    private readonly string? _path;
    private readonly Func<int> _keep;
    private readonly Func<DateTime> _now;
    private readonly Lock _gate = new();
    private readonly Lock _writeGate = new();
    private List<RecentSearch> _entries = [];
    private long _nextId = 1;
    private Task _writes = Task.CompletedTask;
    private SqliteConnection? _db;

    /// <param name="path">The database; null keeps the history in memory only (tests).</param>
    /// <param name="keep">How many to keep (<see cref="SearchSettings.RecentSearchesKeep"/>).</param>
    public SearchHistory(string? path, Func<int>? keep = null, Func<DateTime>? now = null)
    {
        _path = path;
        _keep = keep ?? (() => DefaultKeep);
        _now = now ?? (() => DateTime.UtcNow);
    }

    /// <summary>The entries, newest first (a snapshot: never changes after it's read).</summary>
    public IReadOnlyList<RecentSearch> Entries => Volatile.Read(ref _entries);

    /// <summary>After any change (any thread).</summary>
    public event Action? Changed;

    /// <summary>The scope as stored: a built-in scope by name; a plugin search's by its key, which outlives the process's
    /// numbering (<paramref name="pluginKey"/>: "plugin id:search id").</summary>
    public static string ScopeToken(SearchScope scope, string? pluginKey = null) =>
        PluginKinds.IsPlugin(scope) ? pluginKey is { Length: > 0 } key ? SectionOrder.ForPlugin(key) : nameof(SearchScope.All) : scope.ToString();

    /// <summary>The text an entry is the same by: trimmed, runs of spaces as one, lower case.</summary>
    public static string Normalize(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToLowerInvariant();

    /// <summary>Reads the database (creating it the first time). Failing to open it leaves the history in memory only.</summary>
    public void Load()
    {
        if (_path is null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            bool created = !File.Exists(_path);
            var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
            db.Open();
            if (created) PrivateAcl.Apply(_path, directory: false);
            Exec(db, """
                PRAGMA journal_mode = WAL;
                PRAGMA synchronous = NORMAL;
                PRAGMA secure_delete = ON;
                CREATE TABLE IF NOT EXISTS searches(
                  id INTEGER PRIMARY KEY,
                  text TEXT NOT NULL,
                  scope TEXT NOT NULL,
                  last INTEGER NOT NULL,
                  count INTEGER NOT NULL,
                  result_id TEXT,
                  result_title TEXT);
                PRAGMA user_version = 1;
                """);
            var rows = new List<RecentSearch>();
            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "SELECT id, text, scope, last, count, result_id, result_title FROM searches ORDER BY last DESC, id DESC";
                using var r = cmd.ExecuteReader();
                while (r.Read())
                    rows.Add(new RecentSearch(r.GetInt64(0), r.GetString(1), r.GetString(2), new DateTime(r.GetInt64(3), DateTimeKind.Utc),
                        r.GetInt32(4), r.IsDBNull(5) ? null : r.GetString(5), r.IsDBNull(6) ? null : r.GetString(6)));
            }
            _db = db;
            lock (_gate)
            {
                // Recorded before the load (none, normally) stay on top; a repeat in the file goes.
                var seen = _entries.Select(KeyOf).ToHashSet(StringComparer.Ordinal);
                var merged = new List<RecentSearch>(_entries);
                var dropped = new List<long>();
                foreach (var row in rows)
                {
                    if (seen.Add(KeyOf(row))) merged.Add(row);
                    else dropped.Add(row.Id);
                }
                _nextId = Math.Max(_nextId, rows.Count == 0 ? 1 : rows.Max(r => r.Id) + 1);
                dropped.AddRange(Trim(merged));
                Volatile.Write(ref _entries, merged);
                if (dropped.Count > 0) Enqueue(c => DeleteRows(c, dropped));
            }
            Log.Info($"search history: {rows.Count} recent searches");
        }
        catch (Exception e)
        {
            Log.Error("search history: couldn't open the database; keeping it in memory only", e);
            _db?.Dispose();
            _db = null;
        }
    }

    private static string KeyOf(RecentSearch entry) => Normalize(entry.Text) + "\n" + entry.Scope;

    /// <summary>Remembers a search that opened <paramref name="resultTitle"/>: a new entry on top, or the same search
    /// moved there. Null (nothing kept) for an empty text.</summary>
    public RecentSearch? Record(string text, string scope, string? resultId, string? resultTitle)
    {
        text = text.Trim();
        if (text.Length > MaxTextLength) text = text[..MaxTextLength];
        if (Normalize(text).Length == 0) return null;
        if (resultTitle is { Length: > MaxTitleLength }) resultTitle = resultTitle[..MaxTitleLength];
        RecentSearch entry;
        lock (_gate)
        {
            var list = new List<RecentSearch>(_entries.Count + 1);
            var key = Normalize(text) + "\n" + scope;
            var old = _entries.FirstOrDefault(e => KeyOf(e) == key);
            entry = new RecentSearch(old?.Id ?? _nextId++, text, scope, _now(), (old?.Count ?? 0) + 1, resultId, resultTitle);
            list.Add(entry);
            list.AddRange(_entries.Where(e => !ReferenceEquals(e, old)));
            var dropped = Trim(list);
            Volatile.Write(ref _entries, list);
            var saved = entry;
            Enqueue(c =>
            {
                Upsert(c, saved);
                if (dropped.Count > 0) DeleteRows(c, dropped);
            });
        }
        Changed?.Invoke();
        return entry;
    }

    /// <summary>Forgets one entry; false when it wasn't there.</summary>
    public bool Delete(long id)
    {
        lock (_gate)
        {
            if (!_entries.Any(e => e.Id == id)) return false;
            Volatile.Write(ref _entries, _entries.Where(e => e.Id != id).ToList());
            Enqueue(c => DeleteRows(c, [id]));
        }
        Changed?.Invoke();
        return true;
    }

    /// <summary>Forgets every entry; returns how many there were.</summary>
    public int Clear()
    {
        int count;
        lock (_gate)
        {
            count = _entries.Count;
            Volatile.Write(ref _entries, []);
            Enqueue(c =>
            {
                Exec(c, "DELETE FROM searches");
                Checkpoint(c);
            });
        }
        if (count > 0) Changed?.Invoke();
        return count;
    }

    /// <summary>The writes queued so far have finished (tests, shutdown).</summary>
    public Task Flush()
    {
        lock (_writeGate) return _writes;
    }

    /// <summary>The entries past the limit, taken off <paramref name="list"/> (newest first); their IDs.</summary>
    private List<long> Trim(List<RecentSearch> list)
    {
        int keep = Math.Clamp(_keep(), 1, MaxKeep);
        if (list.Count <= keep) return [];
        var dropped = list.Skip(keep).Select(e => e.Id).ToList();
        list.RemoveRange(keep, list.Count - keep);
        return dropped;
    }

    private void Enqueue(Action<SqliteConnection> write)
    {
        if (_path is null) return;
        lock (_writeGate)
        {
            _writes = _writes.ContinueWith(_ =>
            {
                try
                {
                    if (_db is { } db) write(db);
                }
                catch (Exception e) { Log.Error("search history: write failed", e); }
            }, TaskScheduler.Default);
        }
    }

    private static void Upsert(SqliteConnection db, RecentSearch e)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            INSERT INTO searches(id, text, scope, last, count, result_id, result_title) VALUES($id, $text, $scope, $last, $count, $rid, $rtitle)
            ON CONFLICT(id) DO UPDATE SET text = $text, scope = $scope, last = $last, count = $count, result_id = $rid, result_title = $rtitle
            """;
        cmd.Parameters.AddWithValue("$id", e.Id);
        cmd.Parameters.AddWithValue("$text", e.Text);
        cmd.Parameters.AddWithValue("$scope", e.Scope);
        cmd.Parameters.AddWithValue("$last", e.Last.Ticks);
        cmd.Parameters.AddWithValue("$count", e.Count);
        cmd.Parameters.AddWithValue("$rid", (object?)e.ResultId ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$rtitle", (object?)e.ResultTitle ?? DBNull.Value);
        cmd.ExecuteNonQuery();
    }

    private static void DeleteRows(SqliteConnection db, IReadOnlyList<long> ids)
    {
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM searches WHERE id = $id";
        var p = cmd.Parameters.Add("$id", SqliteType.Integer);
        foreach (var id in ids)
        {
            p.Value = id;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        Checkpoint(db);
    }

    /// <summary>Copies the WAL into the database and empties it, so deleted text doesn't stay in the <c>-wal</c> file
    /// (<c>secure_delete</c> zeroes the database's pages; the log keeps the old frames until a checkpoint).</summary>
    private static void Checkpoint(SqliteConnection db) => Exec(db, "PRAGMA wal_checkpoint(TRUNCATE)");

    private static void Exec(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        try { Flush().Wait(TimeSpan.FromSeconds(2)); }
        catch (Exception e) { Log.Error("search history: finishing writes", e); }
        lock (_writeGate)
        {
            _db?.Dispose();
            _db = null;
        }
    }
}
