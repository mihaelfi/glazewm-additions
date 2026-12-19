using Microsoft.Data.Sqlite;

namespace GlazeLauncher;

/// <summary>A stored usage score: an item, a group (an app's windows, a site's tabs) or a workspace row (<c>ws:N|key</c>).</summary>
internal sealed record ScoreRow(string Key, ResultKind Kind, double HalfLifeDays, double Score, long Last, int Picks, string? Group);

/// <summary>A query → choice pair: <paramref name="Item"/> is the salted hash of the item's key.</summary>
internal sealed record PairRow(string Query, long Item, ResultKind Kind, double Score, long Last, int Picks, bool Pinned);

/// <summary>One line of the pick log (for measuring the order, never for ranking).</summary>
/// <param name="Ticks">UTC.</param>
/// <param name="Query">The query as remembered (<see cref="Ranking.QueryKey"/>); empty on the home screen.</param>
/// <param name="Rank">Where the pick was shown among the selectable rows, 1 = first; 0 when unknown.</param>
/// <param name="Candidates">How many results the search had.</param>
/// <param name="QueryLength">The full query's length, before it was cut to <see cref="Ranking.MaxQueryLength"/>.</param>
/// <param name="TopAt">Characters typed when the pick became first and stayed first up to the pick; null if no sustained lead was recorded.</param>
/// <param name="TopChanges">How often the first result changed while typing.</param>
/// <param name="Learning">Whether "Learn from what I pick" was on.</param>
internal sealed record PickRow(long Ticks, string Query, long Item, ResultKind Kind, int Rank, int Candidates, long? PreviousItem,
    int? PreviousGapSeconds, int Hour, int Weekday, int QueryLength, int? TopAt, int TopChanges, bool Learning, PickEvidence? Evidence = null);

/// <summary>What one flush writes.</summary>
internal sealed class RankingChanges
{
    public List<ScoreRow> Scores { get; } = [];
    public List<string> DeletedScores { get; } = [];
    public List<PairRow> Pairs { get; } = [];
    public List<(string Query, long Item)> DeletedPairs { get; } = [];
    /// <summary>Delete every pair before writing <see cref="Pairs"/> (Reset learned ordering).</summary>
    public bool ClearPairs { get; set; }
    public bool ClearHistory { get; set; }
    public List<PickRow> Picks { get; } = [];
    public Dictionary<string, string> Meta { get; } = new(StringComparer.Ordinal);

    public bool IsEmpty => Scores.Count == 0 && DeletedScores.Count == 0 && Pairs.Count == 0 && DeletedPairs.Count == 0
        && !ClearPairs && !ClearHistory && Picks.Count == 0 && Meta.Count == 0;
}

/// <summary>
/// <c>ranking.db</c> (SQLite, WAL): usage scores, query → choice pairs and the pick log, for <see cref="UsageStore"/>, which
/// keeps everything in memory and only reads this at start and writes it in the background. One connection, one lock.
/// </summary>
internal sealed class RankingDb(string path) : IDisposable
{
    public const int SchemaVersion = 2;
    private readonly Lock _gate = new();
    private SqliteConnection? _db;

    public string DatabasePath => path;

    public void Open()
    {
        lock (_gate)
        {
            if (_db is not null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            bool created = !File.Exists(path);
            var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            db.Open();
            _db = db;
            if (created) PrivateAcl.Apply(path, directory: false);
            Exec("PRAGMA journal_mode = WAL");
            Exec("PRAGMA synchronous = NORMAL");
            if (Scalar("PRAGMA user_version") < 1)
            {
                using var tx = db.BeginTransaction();
                Exec("""
                    CREATE TABLE IF NOT EXISTS meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
                    CREATE TABLE IF NOT EXISTS scores(
                      key TEXT PRIMARY KEY,
                      kind INTEGER NOT NULL,
                      half_life REAL NOT NULL,
                      score REAL NOT NULL,
                      last INTEGER NOT NULL,
                      picks INTEGER NOT NULL,
                      grp TEXT);
                    CREATE TABLE IF NOT EXISTS queries(
                      query TEXT NOT NULL,
                      item INTEGER NOT NULL,
                      kind INTEGER NOT NULL,
                      score REAL NOT NULL,
                      last INTEGER NOT NULL,
                      picks INTEGER NOT NULL,
                      pinned INTEGER NOT NULL DEFAULT 0,
                      PRIMARY KEY(query, item));
                    CREATE TABLE IF NOT EXISTS picks(
                      id INTEGER PRIMARY KEY,
                      ts INTEGER NOT NULL,
                      query TEXT NOT NULL,
                      item INTEGER NOT NULL,
                      kind INTEGER NOT NULL,
                      rank INTEGER NOT NULL,
                      candidates INTEGER NOT NULL,
                      prev_item INTEGER,
                      prev_gap_s INTEGER,
                      hour INTEGER NOT NULL,
                      weekday INTEGER NOT NULL,
                      query_len INTEGER NOT NULL,
                      top_at INTEGER,
                      top_changes INTEGER NOT NULL,
                      learning INTEGER NOT NULL);
                    CREATE INDEX IF NOT EXISTS picks_ts ON picks(ts);
                    """);
                Exec("PRAGMA user_version = 1");
                tx.Commit();
            }
            if (Scalar("PRAGMA user_version") < SchemaVersion)
            {
                using var tx = db.BeginTransaction();
                Exec("""
                    ALTER TABLE picks ADD COLUMN legacy_rank INTEGER;
                    ALTER TABLE picks ADD COLUMN edit_near INTEGER;
                    ALTER TABLE picks ADD COLUMN edit_lower INTEGER;
                    ALTER TABLE picks ADD COLUMN edit_hidden INTEGER;
                    ALTER TABLE picks ADD COLUMN edit_gone INTEGER;
                    ALTER TABLE picks ADD COLUMN refresh_near INTEGER;
                    ALTER TABLE picks ADD COLUMN refresh_lower INTEGER;
                    ALTER TABLE picks ADD COLUMN refresh_hidden INTEGER;
                    ALTER TABLE picks ADD COLUMN refresh_gone INTEGER;
                    """);
                Exec($"PRAGMA user_version = {SchemaVersion}");
                tx.Commit();
            }
        }
    }

    public bool IsOpen => _db is not null;

    private SqliteConnection Db => _db ?? throw new InvalidOperationException("ranking store is closed");

    private void Exec(string sql)
    {
        using var cmd = Db.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private long Scalar(string sql)
    {
        using var cmd = Db.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    public string? Meta(string key)
    {
        lock (_gate)
        {
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT value FROM meta WHERE key = $k";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    public List<ScoreRow> LoadScores()
    {
        lock (_gate)
        {
            var rows = new List<ScoreRow>();
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT key, kind, half_life, score, last, picks, grp FROM scores";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add(new ScoreRow(r.GetString(0), (ResultKind)r.GetInt32(1), r.GetDouble(2), r.GetDouble(3), r.GetInt64(4),
                    r.GetInt32(5), r.IsDBNull(6) ? null : r.GetString(6)));
            return rows;
        }
    }

    public List<PairRow> LoadPairs()
    {
        lock (_gate)
        {
            var rows = new List<PairRow>();
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT query, item, kind, score, last, picks, pinned FROM queries";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add(new PairRow(r.GetString(0), r.GetInt64(1), (ResultKind)r.GetInt32(2), r.GetDouble(3), r.GetInt64(4),
                    r.GetInt32(5), r.GetInt32(6) != 0));
            return rows;
        }
    }

    /// <summary>The newest pick (the "previous item" of the next one).</summary>
    public (long Item, long Ticks)? LastPick()
    {
        lock (_gate)
        {
            using var cmd = Db.CreateCommand();
            cmd.CommandText = "SELECT item, ts FROM picks ORDER BY id DESC LIMIT 1";
            using var r = cmd.ExecuteReader();
            return r.Read() ? (r.GetInt64(0), r.GetInt64(1)) : null;
        }
    }

    public List<PickRow> ReadPicks()
    {
        lock (_gate)
        {
            var rows = new List<PickRow>();
            using var cmd = Db.CreateCommand();
            cmd.CommandText = """
                SELECT ts, query, item, kind, rank, candidates, prev_item, prev_gap_s, hour, weekday, query_len, top_at,
                       top_changes, learning, legacy_rank, edit_near, edit_lower, edit_hidden, edit_gone,
                       refresh_near, refresh_lower, refresh_hidden, refresh_gone
                FROM picks ORDER BY id
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
                rows.Add(new PickRow(r.GetInt64(0), r.GetString(1), r.GetInt64(2), (ResultKind)r.GetInt32(3), r.GetInt32(4),
                    r.GetInt32(5), r.IsDBNull(6) ? null : r.GetInt64(6), r.IsDBNull(7) ? null : r.GetInt32(7), r.GetInt32(8),
                    r.GetInt32(9), r.GetInt32(10), r.IsDBNull(11) ? null : r.GetInt32(11), r.GetInt32(12), r.GetInt32(13) != 0,
                    r.IsDBNull(14) ? null : new PickEvidence(r.GetInt32(14),
                        new(r.GetInt32(15), r.GetInt32(16), r.GetInt32(17), r.GetInt32(18)),
                        new(r.GetInt32(19), r.GetInt32(20), r.GetInt32(21), r.GetInt32(22)))));
            return rows;
        }
    }

    /// <summary>Picks older than <see cref="Ranking.LogDays"/> days, and all but the newest <see cref="Ranking.LogRows"/>, go.</summary>
    public int PruneLog(DateTime now)
    {
        lock (_gate)
        {
            using var cmd = Db.CreateCommand();
            cmd.CommandText = """
                DELETE FROM picks WHERE ts < $cutoff;
                DELETE FROM picks WHERE id <= (SELECT id FROM picks ORDER BY id DESC LIMIT 1 OFFSET $keep);
                """;
            cmd.Parameters.AddWithValue("$cutoff", (now - TimeSpan.FromDays(Ranking.LogDays)).Ticks);
            cmd.Parameters.AddWithValue("$keep", Ranking.LogRows);
            int pruned = cmd.ExecuteNonQuery();
            Checkpoint();
            return pruned;
        }
    }

    /// <summary>Folds the write-ahead log back into ranking.db and empties it (as the clipboard store does): SQLite's own
    /// checkpoint waits for about 4 MB of log, and the connection stays open while the launcher runs.</summary>
    public void Checkpoint()
    {
        lock (_gate)
        {
            if (_db is not null) Exec("PRAGMA wal_checkpoint(TRUNCATE)");
        }
    }

    public void Write(RankingChanges changes)
    {
        if (changes.IsEmpty) return;
        lock (_gate)
        {
            using var tx = Db.BeginTransaction();
            if (changes.ClearHistory)
            {
                // Keep migration and salt metadata so a restart can't import the old usage file again.
                using var clear = Command(tx, "DELETE FROM picks; DELETE FROM scores; DELETE FROM queries;");
                clear.ExecuteNonQuery();
            }
            foreach (var (key, value) in changes.Meta)
            {
                using var cmd = Command(tx, "INSERT INTO meta(key, value) VALUES($k, $v) ON CONFLICT(key) DO UPDATE SET value = excluded.value");
                cmd.Parameters.AddWithValue("$k", key);
                cmd.Parameters.AddWithValue("$v", value);
                cmd.ExecuteNonQuery();
            }
            if (changes.Scores.Count > 0)
            {
                using var cmd = Command(tx, """
                    INSERT INTO scores(key, kind, half_life, score, last, picks, grp) VALUES($k, $kind, $h, $s, $l, $p, $g)
                    ON CONFLICT(key) DO UPDATE SET kind = excluded.kind, half_life = excluded.half_life, score = excluded.score,
                      last = excluded.last, picks = excluded.picks, grp = excluded.grp
                    """);
                var (k, kind, h, s, l, p, g) = (cmd.Parameters.Add("$k", SqliteType.Text), cmd.Parameters.Add("$kind", SqliteType.Integer),
                    cmd.Parameters.Add("$h", SqliteType.Real), cmd.Parameters.Add("$s", SqliteType.Real), cmd.Parameters.Add("$l", SqliteType.Integer),
                    cmd.Parameters.Add("$p", SqliteType.Integer), cmd.Parameters.Add("$g", SqliteType.Text));
                foreach (var row in changes.Scores)
                {
                    (k.Value, kind.Value, h.Value, s.Value, l.Value, p.Value, g.Value) =
                        (row.Key, (int)row.Kind, row.HalfLifeDays, row.Score, row.Last, row.Picks, (object?)row.Group ?? DBNull.Value);
                    cmd.ExecuteNonQuery();
                }
            }
            if (changes.DeletedScores.Count > 0)
            {
                using var cmd = Command(tx, "DELETE FROM scores WHERE key = $k");
                var k = cmd.Parameters.Add("$k", SqliteType.Text);
                foreach (var key in changes.DeletedScores)
                {
                    k.Value = key;
                    cmd.ExecuteNonQuery();
                }
            }
            if (changes.ClearPairs)
            {
                using var cmd = Command(tx, "DELETE FROM queries");
                cmd.ExecuteNonQuery();
            }
            if (changes.DeletedPairs.Count > 0)
            {
                using var cmd = Command(tx, "DELETE FROM queries WHERE query = $q AND item = $i");
                var (q, i) = (cmd.Parameters.Add("$q", SqliteType.Text), cmd.Parameters.Add("$i", SqliteType.Integer));
                foreach (var (query, item) in changes.DeletedPairs)
                {
                    (q.Value, i.Value) = (query, item);
                    cmd.ExecuteNonQuery();
                }
            }
            if (changes.Pairs.Count > 0)
            {
                using var cmd = Command(tx, """
                    INSERT INTO queries(query, item, kind, score, last, picks, pinned) VALUES($q, $i, $kind, $s, $l, $p, $pin)
                    ON CONFLICT(query, item) DO UPDATE SET kind = excluded.kind, score = excluded.score, last = excluded.last,
                      picks = excluded.picks, pinned = excluded.pinned
                    """);
                var (q, i, kind, s, l, p, pin) = (cmd.Parameters.Add("$q", SqliteType.Text), cmd.Parameters.Add("$i", SqliteType.Integer),
                    cmd.Parameters.Add("$kind", SqliteType.Integer), cmd.Parameters.Add("$s", SqliteType.Real),
                    cmd.Parameters.Add("$l", SqliteType.Integer), cmd.Parameters.Add("$p", SqliteType.Integer), cmd.Parameters.Add("$pin", SqliteType.Integer));
                foreach (var row in changes.Pairs)
                {
                    (q.Value, i.Value, kind.Value, s.Value, l.Value, p.Value, pin.Value) =
                        (row.Query, row.Item, (int)row.Kind, row.Score, row.Last, row.Picks, row.Pinned ? 1 : 0);
                    cmd.ExecuteNonQuery();
                }
            }
            if (changes.Picks.Count > 0)
            {
                using var cmd = Command(tx, """
                    INSERT INTO picks(ts, query, item, kind, rank, candidates, prev_item, prev_gap_s, hour, weekday, query_len, top_at,
                      top_changes, learning, legacy_rank, edit_near, edit_lower, edit_hidden, edit_gone,
                       refresh_near, refresh_lower, refresh_hidden, refresh_gone)
                    VALUES($ts, $q, $i, $kind, $rank, $c, $prev, $gap, $hour, $wd, $len, $top, $changes, $learn,
                      $legacy_rank, $edit_near, $edit_lower, $edit_hidden, $edit_gone, $refresh_near, $refresh_lower, $refresh_hidden, $refresh_gone)
                    """);
                var ps = new[] { "$ts", "$q", "$i", "$kind", "$rank", "$c", "$prev", "$gap", "$hour", "$wd", "$len", "$top", "$changes", "$learn",
                    "$legacy_rank", "$edit_near", "$edit_lower", "$edit_hidden", "$edit_gone", "$refresh_near", "$refresh_lower", "$refresh_hidden", "$refresh_gone" }
                    .Select(name => cmd.Parameters.Add(name, name == "$q" ? SqliteType.Text : SqliteType.Integer)).ToArray();
                foreach (var row in changes.Picks)
                {
                    var e = row.Evidence;
                    object?[] values = [row.Ticks, row.Query, row.Item, (int)row.Kind, row.Rank, row.Candidates, row.PreviousItem,
                        row.PreviousGapSeconds, row.Hour, row.Weekday, row.QueryLength, row.TopAt, row.TopChanges, row.Learning ? 1 : 0,
                        e?.LegacyRank, e?.Edits.Near, e?.Edits.Lower, e?.Edits.Hidden, e?.Edits.Gone,
                        e?.Refreshes.Near, e?.Refreshes.Lower, e?.Refreshes.Hidden, e?.Refreshes.Gone];
                    for (int n = 0; n < ps.Length; n++) ps[n].Value = values[n] ?? DBNull.Value;
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
    }

    private SqliteCommand Command(SqliteTransaction tx, string sql)
    {
        var cmd = Db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            try { Checkpoint(); }
            catch (Exception e) { Log.Error("ranking.db checkpoint", e); }
            _db?.Dispose();
            _db = null;
        }
    }
}
