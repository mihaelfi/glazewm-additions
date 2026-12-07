using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using Microsoft.Data.Sqlite;

namespace GlazeLauncher;

/// <summary>
/// The clipboard history on disk: <c>clipboard.db</c> (SQLite, WAL, incremental auto-vacuum) and PNG files in
/// <c>clipboard-images\</c>, named by content hash. One row per distinct content (a SHA-256 hash); copying it again gives
/// the row a new, higher id, so the id order is the recency order. Text is indexed by a contentless FTS5 trigram index
/// (substring search; the text isn't stored twice), with the id as its rowid. A text copy's HTML and RTF are in
/// <c>entry_formats</c> (Brotli-compressed, counted in the row's <c>bytes</c>); search never looks at them.
/// <para>Writes come from one thread only (<see cref="ClipboardHistory"/>'s writer). Searches and full-text reads use a
/// separate read-only connection (<see cref="Read"/>), which WAL lets run alongside a write.</para>
/// </summary>
internal sealed class ClipboardStore : IDisposable
{
    /// <summary>1: entries and the full-text index. 2: <c>entry_formats</c> (a text copy's HTML and RTF).</summary>
    public const int SchemaVersion = 2;
    /// <summary>Text kept in memory per entry (the cache and search hits); the rest is read when needed.</summary>
    public const int HeadLength = 8192;
    /// <summary>Rows deleted per statement batch when evicting.</summary>
    private const int EvictBatch = 200;

    /// <summary>The last one is the entry's <see cref="RichFormat"/> flags, from the formats table's index.</summary>
    internal const string Columns =
        "e.id, e.kind, substr(e.body, 1, 8192), e.chars, e.lines, e.bytes, e.copied, e.source, e.pinned, e.image_file, e.width, e.height, e.thumb, " +
        "(SELECT coalesce(sum(f.format), 0) FROM entry_formats f WHERE f.entry_id = e.id)";

    private SqliteConnection? _db;
    private SqliteConnection? _reader;
    private readonly Lock _readGate = new();
    private long _maxId;

    public ClipboardStore(string databasePath, string imageFolder)
    {
        DatabasePath = databasePath;
        ImageFolder = imageFolder;
    }

    public string DatabasePath { get; }
    public string ImageFolder { get; }
    public bool IsOpen => _db is not null;
    public long Count { get; private set; }
    public long Pinned { get; private set; }
    public long Images { get; private set; }
    public long ImageBytes { get; private set; }
    public long TextBytes { get; private set; }

    // ------------------------------------------------------------ opening and wiping

    public void Open()
    {
        if (_db is not null) return;
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        bool created = !File.Exists(DatabasePath);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DatabasePath, Pooling = false }.ToString());
        db.Open();
        _db = db;
        if (created) PrivateAcl.Apply(DatabasePath, directory: false);
        // auto_vacuum only takes on a database without tables, so it comes first.
        Exec("PRAGMA auto_vacuum = INCREMENTAL");
        Exec("PRAGMA journal_mode = WAL");
        Exec("PRAGMA synchronous = NORMAL");
        Exec("PRAGMA temp_store = MEMORY");
        if (Scalar("PRAGMA user_version") == 0)
        {
            Exec("""
                -- Small columns first, the text last: reading a row's metadata never walks a long text's overflow pages.
                CREATE TABLE IF NOT EXISTS entries(
                  id INTEGER PRIMARY KEY,
                  kind INTEGER NOT NULL,
                  chars INTEGER NOT NULL DEFAULT 0,
                  lines INTEGER NOT NULL DEFAULT 0,
                  bytes INTEGER NOT NULL DEFAULT 0,
                  copied INTEGER NOT NULL,
                  first_copied INTEGER NOT NULL,
                  pinned INTEGER NOT NULL DEFAULT 0,
                  width INTEGER NOT NULL DEFAULT 0,
                  height INTEGER NOT NULL DEFAULT 0,
                  source TEXT,
                  image_file TEXT,
                  hash BLOB NOT NULL UNIQUE,
                  thumb BLOB,
                  body TEXT);
                CREATE INDEX IF NOT EXISTS entries_pinned ON entries(pinned, id);
                CREATE INDEX IF NOT EXISTS entries_kind ON entries(kind, bytes);
                -- Trigrams with positions, so a word is found as a phrase (exact; without positions the index is half the size
                -- but returns false candidates that cost more time to weed out than they save).
                CREATE VIRTUAL TABLE IF NOT EXISTS entries_fts USING fts5(body, content='', contentless_delete=1,
                  tokenize='trigram');
                """);
            Exec("PRAGMA user_version = 1");
        }
        if (Scalar("PRAGMA user_version") < 2)
        {
            // A table of its own (not columns after the text): rows keep their layout, and the formats' blobs never sit
            // in the entries' pages. Existing rows stay as they are (plain text).
            using var tx = Db.BeginTransaction();
            Exec("""
                CREATE TABLE IF NOT EXISTS entry_formats(
                  id INTEGER PRIMARY KEY,
                  entry_id INTEGER NOT NULL,
                  format INTEGER NOT NULL,
                  compressed INTEGER NOT NULL,
                  raw_size INTEGER NOT NULL,
                  data BLOB NOT NULL,
                  UNIQUE(entry_id, format));
                """);
            Exec($"PRAGMA user_version = {SchemaVersion}");
            tx.Commit();
        }
        if (!Directory.Exists(ImageFolder))
        {
            Directory.CreateDirectory(ImageFolder);
            // Only when it's new: setting it walks every file inside.
            PrivateAcl.Apply(ImageFolder, directory: true);
        }
        _maxId = Scalar("SELECT coalesce(max(id), 0) FROM entries");
        Recount();
        SweepOrphanImages();
    }

    private void Recount()
    {
        // Both from indexes (entries_kind covers kind and bytes), not the table.
        (Count, Images, ImageBytes, TextBytes) = (0, 0, 0, 0);
        using (var cmd = Command("SELECT kind, count(*), total(bytes) FROM entries INDEXED BY entries_kind GROUP BY kind"))
        using (var r = cmd.ExecuteReader())
            while (r.Read())
            {
                long count = r.GetInt64(1), bytes = (long)r.GetDouble(2);
                Count += count;
                if (r.GetInt32(0) == (int)ClipboardKind.Image) { Images += count; ImageBytes += bytes; }
                else TextBytes += bytes;
            }
        Pinned = Scalar("SELECT count(*) FROM entries WHERE pinned = 1");
    }

    /// <summary>Closes both connections and deletes the database and every image file.</summary>
    public void Wipe()
    {
        Close();
        foreach (var suffix in new[] { "", "-wal", "-shm", "-journal" })
        {
            try { File.Delete(DatabasePath + suffix); }
            catch (IOException e) { Log.Info($"clipboard: {Path.GetFileName(DatabasePath + suffix)} not deleted ({e.Message})"); }
        }
        try { if (Directory.Exists(ImageFolder)) Directory.Delete(ImageFolder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info($"clipboard: images not all deleted ({e.Message})"); }
        (Count, Pinned, Images, ImageBytes, TextBytes, _maxId) = (0, 0, 0, 0, 0, 0);
    }

    public void Close()
    {
        lock (_readGate)
        {
            _reader?.Dispose();
            _reader = null;
        }
        _db?.Dispose();
        _db = null;
    }

    public void Dispose() => Close();

    public SqliteTransaction Begin() => Db.BeginTransaction();

    private SqliteConnection Db => _db ?? throw new InvalidOperationException("clipboard store is closed");

    // ------------------------------------------------------------ writing

    /// <summary>A new or bumped row: <paramref name="Replaced"/> is its id before the bump.</summary>
    public sealed record Stored(ClipboardEntry Entry, long? Replaced);

    public static byte[] HashOf(ClipboardKind kind, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData([(byte)kind]);
        sha.AppendData(bytes);
        return sha.GetHashAndReset();
    }

    /// <summary>A text copy, with its HTML and RTF (<paramref name="formats"/>) when it had them. Copying the same text
    /// again replaces the row's formats with the new copy's (none: it's plain now), so Paste gives what was copied last;
    /// with <paramref name="keepFormats"/> (the launcher's own plain copy of the entry) the row keeps them.</summary>
    public Stored AddText(string text, string? source, DateTime copied, RichFormats? formats = null, bool keepFormats = false) =>
        Upsert(ClipboardKind.Text, HashOf(ClipboardKind.Text, text), text, text, source, copied, formats: formats, keepFormats: keepFormats);

    public Stored AddFiles(IReadOnlyList<string> paths, string? source, DateTime copied)
    {
        var body = string.Join("\n", paths);
        return Upsert(ClipboardKind.Files, HashOf(ClipboardKind.Files, body), body, ClipboardEntry.FilesSearchText(body, source), source, copied);
    }

    /// <summary>Stores a processed image: its PNG file (named by its hash, written only when it's new) and its row.</summary>
    public Stored AddImage(ClipboardImage image, string? source, DateTime copied)
    {
        var name = Convert.ToHexStringLower(image.Hash) + ".png";
        if (FindByHash(image.Hash) is null)
        {
            Directory.CreateDirectory(ImageFolder);
            var path = Path.Combine(ImageFolder, name);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, image.Png);
            File.Move(tmp, path, overwrite: true);
        }
        return Upsert(ClipboardKind.Image, image.Hash, null,
            ClipboardEntry.ImageSearchText(image.Width, image.Height, source, copied), source, copied,
            bytes: image.Png.Length, imageFile: name, width: image.Width, height: image.Height, thumb: image.Thumbnail);
    }

    private (long Id, string? Source)? FindByHash(byte[] hash)
    {
        using var cmd = Command("SELECT id, source FROM entries WHERE hash = $h");
        cmd.Parameters.AddWithValue("$h", hash);
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt64(0), r.IsDBNull(1) ? null : r.GetString(1)) : null;
    }

    private Stored Upsert(ClipboardKind kind, byte[] hash, string? body, string ftsBody, string? source, DateTime copied,
        long? bytes = null, string? imageFile = null, int width = 0, int height = 0, byte[]? thumb = null, RichFormats? formats = null,
        bool keepFormats = false)
    {
        long id = ++_maxId;
        long ms = ToMs(copied);
        var existing = FindByHash(hash);
        if (existing is { } old)
        {
            using (var up = Command("UPDATE entries SET id = $id, copied = $t, source = coalesce($s, source) WHERE id = $old"))
            {
                up.Parameters.AddWithValue("$id", id);
                up.Parameters.AddWithValue("$t", ms);
                up.Parameters.AddWithValue("$s", (object?)source ?? DBNull.Value);
                up.Parameters.AddWithValue("$old", old.Id);
                up.ExecuteNonQuery();
            }
            if (kind == ClipboardKind.Text)
            {
                if (keepFormats) MoveFormats(old.Id, id);
                else ReplaceFormats(old.Id, id, body!, formats);
            }
            // An image's or a file list's search text has the date (and maybe a new source): index it again.
            if (kind != ClipboardKind.Text) ftsBody = kind == ClipboardKind.Image
                ? ClipboardEntry.ImageSearchText(width, height, source ?? old.Source, copied)
                : ClipboardEntry.FilesSearchText(body!, source ?? old.Source);
            FtsDelete(old.Id);
            FtsInsert(id, ftsBody);
            return new Stored(ReadEntry(Db, id)!, old.Id);
        }

        int chars = body?.Length ?? 0;
        int lines = body is null ? 0 : ClipboardEntry.CountLines(body);
        long size = (bytes ?? (body is null ? 0 : Encoding.UTF8.GetByteCount(body))) + (formats?.Bytes ?? 0);
        using (var ins = Command("""
            INSERT INTO entries(id, kind, hash, body, chars, lines, bytes, copied, first_copied, source, image_file, width, height, thumb)
            VALUES($id, $k, $h, $b, $c, $l, $n, $t, $t, $s, $f, $w, $hh, $th)
            """))
        {
            ins.Parameters.AddWithValue("$id", id);
            ins.Parameters.AddWithValue("$k", (int)kind);
            ins.Parameters.AddWithValue("$h", hash);
            ins.Parameters.AddWithValue("$b", (object?)body ?? DBNull.Value);
            ins.Parameters.AddWithValue("$c", chars);
            ins.Parameters.AddWithValue("$l", lines);
            ins.Parameters.AddWithValue("$n", size);
            ins.Parameters.AddWithValue("$t", ms);
            ins.Parameters.AddWithValue("$s", (object?)source ?? DBNull.Value);
            ins.Parameters.AddWithValue("$f", (object?)imageFile ?? DBNull.Value);
            ins.Parameters.AddWithValue("$w", width);
            ins.Parameters.AddWithValue("$hh", height);
            ins.Parameters.AddWithValue("$th", (object?)thumb ?? DBNull.Value);
            ins.ExecuteNonQuery();
        }
        FtsInsert(id, ftsBody);
        if (formats is not null) InsertFormats(id, formats);
        Count++;
        if (kind == ClipboardKind.Image) { Images++; ImageBytes += size; }
        else TextBytes += size;
        var head = body is null ? "" : body.Length > HeadLength ? body[..HeadLength] : body;
        return new Stored(new ClipboardEntry(id, head, FromMs(ms), source)
        {
            Kind = kind, Length = chars, Lines = lines, Bytes = size, ImageFile = imageFile, Width = width, Height = height,
            Thumbnail = thumb, Rich = formats?.Flags ?? RichFormat.None,
        }, null);
    }

    private void InsertFormats(long id, RichFormats formats)
    {
        using var cmd = Command("INSERT INTO entry_formats(entry_id, format, compressed, raw_size, data) VALUES($e, $f, $c, $r, $d)");
        var e = cmd.Parameters.Add("$e", SqliteType.Integer);
        var f = cmd.Parameters.Add("$f", SqliteType.Integer);
        var c = cmd.Parameters.Add("$c", SqliteType.Integer);
        var r = cmd.Parameters.Add("$r", SqliteType.Integer);
        var d = cmd.Parameters.Add("$d", SqliteType.Blob);
        foreach (var format in formats.Stored)
        {
            (e.Value, f.Value, c.Value, r.Value, d.Value) = (id, (int)format.Format, format.Compressed ? 1 : 0, format.RawSize, format.Data);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>A bumped text row that keeps its formats: they follow it to the new id.</summary>
    private void MoveFormats(long oldId, long newId)
    {
        using var cmd = Command("UPDATE entry_formats SET entry_id = $new WHERE entry_id = $old");
        cmd.Parameters.AddWithValue("$new", newId);
        cmd.Parameters.AddWithValue("$old", oldId);
        cmd.ExecuteNonQuery();
    }

    /// <summary>A bumped text row: the old formats go, the new copy's (if any) are stored under the new id, and the
    /// row's size follows.</summary>
    private void ReplaceFormats(long oldId, long newId, string body, RichFormats? formats)
    {
        using (var del = Command("DELETE FROM entry_formats WHERE entry_id = $id"))
        {
            del.Parameters.AddWithValue("$id", oldId);
            del.ExecuteNonQuery();
        }
        if (formats is not null) InsertFormats(newId, formats);
        long size = Encoding.UTF8.GetByteCount(body) + (formats?.Bytes ?? 0);
        using var read = Command("SELECT bytes FROM entries WHERE id = $id");
        read.Parameters.AddWithValue("$id", newId);
        long before = Convert.ToInt64(read.ExecuteScalar() ?? 0L);
        if (before == size) return;
        using var up = Command("UPDATE entries SET bytes = $n WHERE id = $id");
        up.Parameters.AddWithValue("$n", size);
        up.Parameters.AddWithValue("$id", newId);
        up.ExecuteNonQuery();
        TextBytes += size - before;
    }

    /// <summary>A text entry's stored formats, read back (compressed as stored); null when it has none.</summary>
    public static RichFormats? Formats(SqliteConnection db, long id)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT format, compressed, raw_size, data FROM entry_formats WHERE entry_id = $id ORDER BY format";
        cmd.Parameters.AddWithValue("$id", id);
        var list = new List<StoredFormat>(2);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new StoredFormat((RichFormat)r.GetInt32(0), r.GetInt64(1) != 0, r.GetInt32(2), (byte[])r[3]));
        return list.Count == 0 ? null : new RichFormats(list);
    }

    private void FtsInsert(long id, string body)
    {
        using var cmd = Command("INSERT INTO entries_fts(rowid, body) VALUES($id, $b)");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$b", body);
        cmd.ExecuteNonQuery();
    }

    private void FtsDelete(long id)
    {
        using var cmd = Command("DELETE FROM entries_fts WHERE rowid = $id");
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    public bool SetPinned(long id, bool pinned)
    {
        using var cmd = Command("UPDATE entries SET pinned = $p WHERE id = $id AND pinned <> $p");
        cmd.Parameters.AddWithValue("$p", pinned ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        if (cmd.ExecuteNonQuery() == 0) return false;
        Pinned += pinned ? 1 : -1;
        return true;
    }

    public List<long> Delete(long id) => DeleteWhere("id = $a", ("$a", id));

    /// <summary>Unpinned entries copied at or after <paramref name="since"/> (null: all of them).</summary>
    public List<long> Clear(DateTime? since)
    {
        if (since is null && Pinned == 0)
        {
            // Everything: cheaper than row by row, and the index is empty at once (no tombstones).
            var ids = Ids("SELECT id FROM entries");
            Exec("DELETE FROM entries");
            Exec("DELETE FROM entry_formats");
            Exec("INSERT INTO entries_fts(entries_fts) VALUES('delete-all')");
            try { if (Directory.Exists(ImageFolder)) foreach (var f in Directory.EnumerateFiles(ImageFolder)) File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info($"clipboard: image not deleted ({e.Message})"); }
            Recount();
            return ids;
        }
        return since is { } t
            ? DeleteWhere("pinned = 0 AND copied >= $a", ("$a", ToMs(t)))
            : DeleteWhere("pinned = 0");
    }

    /// <summary>Applies the limits: unpinned entries past <c>keepDays</c> and <c>keepEntries</c>, then the oldest unpinned
    /// ones while the history is over its size cap (down to 90 % of it). Returns the removed ids.</summary>
    public List<long> Enforce(ClipboardSettings options, DateTime now)
    {
        var removed = new List<long>();
        if (options.KeepDays > 0)
            removed.AddRange(DeleteWhere("pinned = 0 AND copied < $a", ("$a", ToMs(now - TimeSpan.FromDays(options.KeepDays)))));
        if (options.KeepEntries > 0)
            removed.AddRange(DeleteWhere(
                "pinned = 0 AND id < (SELECT coalesce(min(id), 0) FROM (SELECT id FROM entries WHERE pinned = 0 ORDER BY id DESC LIMIT $a))",
                ("$a", options.KeepEntries)));
        long cap = options.MaxSizeBytes;
        long used = UsedBytes();
        if (used > cap)
        {
            // The database's share per byte of text (rows, index, pages), so a round removes about the right amount even
            // though the full-text index only gives its space back as it merges.
            long dbBytes = used - ImageBytes;
            double perTextByte = TextBytes > 0 ? Math.Max(1.0, (double)dbBytes / TextBytes) : 1.0;
            long excess = used - cap * 9 / 10;
            var victims = new List<long>();
            using (var cmd = Command("SELECT id, kind, bytes FROM entries WHERE pinned = 0 ORDER BY id"))
            using (var r = cmd.ExecuteReader())
            {
                while (excess > 0 && r.Read())
                {
                    long bytes = r.GetInt64(2);
                    excess -= r.GetInt32(1) == (int)ClipboardKind.Image ? bytes + 4096 : (long)(bytes * perTextByte) + 256;
                    victims.Add(r.GetInt64(0));
                }
            }
            for (int i = 0; i < victims.Count; i += EvictBatch)
            {
                var batch = victims.Skip(i).Take(EvictBatch).ToList();
                removed.AddRange(DeleteWhere($"id IN ({string.Join(",", batch)})"));
            }
            if (victims.Count > 0) Log.Info($"clipboard: over {options.MaxSizeMB} MB ({used / 1048576} MB); removed the {victims.Count} oldest entries");
        }
        return removed;
    }

    /// <summary>After deletes: some full-text merge work (it drops deleted rows' postings) and giving free pages back to
    /// the file system, in steps. Outside a transaction.</summary>
    public void Reclaim()
    {
        Exec("INSERT INTO entries_fts(entries_fts, rank) VALUES('merge', 2000)");
        Exec("PRAGMA incremental_vacuum");
        Exec("PRAGMA wal_checkpoint(TRUNCATE)");
    }

    /// <summary>The pages in use (not the free list) plus the image files: what the size cap counts.</summary>
    public long UsedBytes() =>
        (Scalar("PRAGMA page_count") - Scalar("PRAGMA freelist_count")) * Scalar("PRAGMA page_size") + ImageBytes;

    private List<long> DeleteWhere(string where, params (string Name, object Value)[] args)
    {
        var rows = new List<(long Id, int Kind, long Bytes, string? File, bool Pinned)>();
        using (var cmd = Command($"SELECT id, kind, bytes, image_file, pinned FROM entries WHERE {where}"))
        {
            foreach (var (name, value) in args) cmd.Parameters.AddWithValue(name, value);
            using var r = cmd.ExecuteReader();
            while (r.Read()) rows.Add((r.GetInt64(0), r.GetInt32(1), r.GetInt64(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetInt64(4) != 0));
        }
        if (rows.Count == 0) return [];
        using var fts = Command("DELETE FROM entries_fts WHERE rowid = $id");
        using var del = Command("DELETE FROM entries WHERE id = $id");
        using var formats = Command("DELETE FROM entry_formats WHERE entry_id = $id");
        var ftsId = fts.Parameters.Add("$id", SqliteType.Integer);
        var delId = del.Parameters.Add("$id", SqliteType.Integer);
        var formatsId = formats.Parameters.Add("$id", SqliteType.Integer);
        foreach (var row in rows)
        {
            ftsId.Value = row.Id;
            fts.ExecuteNonQuery();
            delId.Value = row.Id;
            del.ExecuteNonQuery();
            if (row.Kind == (int)ClipboardKind.Text)
            {
                formatsId.Value = row.Id;
                formats.ExecuteNonQuery();
            }
            Count--;
            if (row.Pinned) Pinned--;
            if (row.Kind == (int)ClipboardKind.Image)
            {
                Images--;
                ImageBytes -= row.Bytes;
                if (row.File is { } file) DeleteImageFile(file);
            }
            else TextBytes -= row.Bytes;
        }
        return rows.Select(r => r.Id).ToList();
    }

    /// <summary>Image files whose delete failed (another program, often an antivirus scan, had the new file open):
    /// tried again after the transaction (<see cref="RetryUndeletedFiles"/>) and swept at the next open.</summary>
    private readonly List<string> _undeleted = [];

    public bool HasUndeletedFiles => _undeleted.Count > 0;

    private void DeleteImageFile(string file)
    {
        try { File.Delete(Path.Combine(ImageFolder, file)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _undeleted.Add(file); }
    }

    /// <summary>Deletes the image files a delete couldn't, waiting briefly (up to about 0.2 s) for a program that holds
    /// one to let go; a file copied again meanwhile (its row is back) stays. Outside a transaction.</summary>
    public void RetryUndeletedFiles()
    {
        if (_undeleted.Count == 0) return;
        var pending = _undeleted.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        _undeleted.Clear();
        using var used = Command("SELECT 1 FROM entries WHERE image_file = $f");
        var name = used.Parameters.Add("$f", SqliteType.Text);
        for (int attempt = 0; pending.Count > 0 && attempt < 4; attempt++)
        {
            if (attempt > 0) Thread.Sleep(25 << attempt);
            pending.RemoveAll(file =>
            {
                name.Value = file;
                if (used.ExecuteScalar() is not null) return true;
                try { File.Delete(Path.Combine(ImageFolder, file)); return true; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
            });
        }
        if (pending.Count == 0) return;
        Log.Info($"clipboard: {pending.Count} image file(s) still in use; deleted at the next start");
    }

    /// <summary>At open: image files no row refers to (a delete that never succeeded, a write cut short) go.</summary>
    private void SweepOrphanImages()
    {
        try
        {
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cmd = Command("SELECT image_file FROM entries WHERE image_file IS NOT NULL"))
            using (var r = cmd.ExecuteReader())
                while (r.Read()) used.Add(r.GetString(0));
            int removed = 0;
            foreach (var path in Directory.EnumerateFiles(ImageFolder))
            {
                if (used.Contains(Path.GetFileName(path))) continue;
                try { File.Delete(path); removed++; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* next time */ }
            }
            if (removed > 0) Log.Info($"clipboard: {removed} leftover image file(s) deleted");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info($"clipboard: images not checked ({e.Message})"); }
    }

    // ------------------------------------------------------------ reading

    /// <summary>The newest <paramref name="count"/> entries and every pinned one, newest first.</summary>
    public List<ClipboardEntry> LoadNewest(int count)
    {
        using var cmd = Command($"""
            SELECT * FROM (SELECT {Columns} FROM entries e ORDER BY e.id DESC LIMIT $n)
            UNION
            SELECT {Columns} FROM entries e WHERE e.pinned = 1
            ORDER BY 1 DESC
            """);
        cmd.Parameters.AddWithValue("$n", count);
        return ReadEntries(cmd);
    }

    /// <summary>The newest unpinned entries older than <paramref name="belowId"/> (refilling the cache after deletes).</summary>
    public List<ClipboardEntry> LoadOlder(long belowId, int count)
    {
        using var cmd = Command($"SELECT {Columns} FROM entries e WHERE e.pinned = 0 AND e.id < $b ORDER BY e.id DESC LIMIT $n");
        cmd.Parameters.AddWithValue("$b", belowId);
        cmd.Parameters.AddWithValue("$n", count);
        return ReadEntries(cmd);
    }

    /// <summary>Runs <paramref name="read"/> on the read-only connection (opened on first use); null when the store is closed.</summary>
    public T? Read<T>(Func<SqliteConnection, T> read)
    {
        lock (_readGate)
        {
            if (_db is null) return default;
            if (_reader is null)
            {
                _reader = new SqliteConnection(new SqliteConnectionStringBuilder
                {
                    DataSource = DatabasePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
                }.ToString());
                _reader.Open();
            }
            return read(_reader);
        }
    }

    /// <summary>Entries whose indexed text has every term (FTS5 MATCH), newest first, with ids below <paramref name="belowId"/>.</summary>
    public static List<ClipboardEntry> SearchOlder(SqliteConnection db, string match, long belowId, int limit)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"""
            WITH hits AS (SELECT rowid AS id FROM entries_fts WHERE entries_fts MATCH $m AND rowid < $b ORDER BY rowid DESC LIMIT $n)
            SELECT {Columns} FROM hits JOIN entries e ON e.id = hits.id ORDER BY e.id DESC
            """;
        cmd.Parameters.AddWithValue("$m", match);
        cmd.Parameters.AddWithValue("$b", belowId);
        cmd.Parameters.AddWithValue("$n", limit);
        return ReadEntries(cmd);
    }

    /// <summary>The ids from <paramref name="fromId"/> up whose indexed text has every term: one ranged query.</summary>
    public static HashSet<long> MatchingIds(SqliteConnection db, string match, long fromId)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT rowid FROM entries_fts WHERE entries_fts MATCH $m AND rowid >= $from";
        cmd.Parameters.AddWithValue("$m", match);
        cmd.Parameters.AddWithValue("$from", fromId);
        var ids = new HashSet<long>();
        using var r = cmd.ExecuteReader();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    public static string? Body(SqliteConnection db, long id)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT body FROM entries WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string;
    }

    /// <summary>The first <paramref name="chars"/> characters of an entry's text (the preview).</summary>
    public static string? BodyHead(SqliteConnection db, long id, int chars)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT substr(body, 1, $n) FROM entries WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$n", chars);
        return cmd.ExecuteScalar() as string;
    }

    private static ClipboardEntry? ReadEntry(SqliteConnection db, long id)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT {Columns} FROM entries e WHERE e.id = $id";
        cmd.Parameters.AddWithValue("$id", id);
        return ReadEntries(cmd).FirstOrDefault();
    }

    private static List<ClipboardEntry> ReadEntries(SqliteCommand cmd)
    {
        var list = new List<ClipboardEntry>();
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new ClipboardEntry(r.GetInt64(0), r.IsDBNull(2) ? "" : r.GetString(2), FromMs(r.GetInt64(6)),
                r.IsDBNull(7) ? null : r.GetString(7))
            {
                Kind = (ClipboardKind)r.GetInt32(1),
                Length = r.GetInt32(3),
                Lines = r.GetInt32(4),
                Bytes = r.GetInt64(5),
                Pinned = r.GetInt64(8) != 0,
                ImageFile = r.IsDBNull(9) ? null : r.GetString(9),
                Width = r.GetInt32(10),
                Height = r.GetInt32(11),
                Thumbnail = r.IsDBNull(12) ? null : (byte[])r[12],
                Rich = (RichFormat)r.GetInt32(13),
            });
        }
        return list;
    }

    /// <summary>An FTS5 query that needs every term of at least 3 characters as a phrase (the trigram index can't look
    /// up shorter terms); null when there's none. Hits are still checked by the launcher's own matching (word order).</summary>
    public static string? MatchQuery(IEnumerable<string> words)
    {
        var phrases = words.Where(w => w.EnumerateRunes().Count() >= 3).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(w => "\"" + w.Replace("\"", "\"\"") + "\"").ToList();
        return phrases.Count == 0 ? null : string.Join(" ", phrases);
    }

    // ------------------------------------------------------------ helpers

    private List<long> Ids(string sql)
    {
        using var cmd = Command(sql);
        using var r = cmd.ExecuteReader();
        var ids = new List<long>();
        while (r.Read()) ids.Add(r.GetInt64(0));
        return ids;
    }

    private SqliteCommand Command(string sql)
    {
        var cmd = Db.CreateCommand();
        cmd.CommandText = sql;
        return cmd;
    }

    private void Exec(string sql)
    {
        using var cmd = Command(sql);
        cmd.ExecuteNonQuery();
    }

    private long Scalar(string sql)
    {
        using var cmd = Command(sql);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
    }

    public static long ToMs(DateTime utc) => new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    public static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;
}

/// <summary>Access for this Windows user, SYSTEM and Administrators only (what a profile's own folders have), not
/// inherited: the clipboard history is readable plain text.</summary>
internal static class PrivateAcl
{
    public static void Apply(string path, bool directory)
    {
        try
        {
            var user = WindowsIdentity.GetCurrent().User!;
            var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
            var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
            var inherit = directory ? InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit : InheritanceFlags.None;
            FileSystemSecurity security = directory ? new DirectorySecurity() : new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            foreach (var sid in new[] { user, system, admins })
                security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, inherit, PropagationFlags.None,
                    AccessControlType.Allow));
            if (directory) new DirectoryInfo(path).SetAccessControl((DirectorySecurity)security);
            else new FileInfo(path).SetAccessControl((FileSecurity)security);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException or PrivilegeNotHeldException or InvalidOperationException)
        {
            Log.Info($"clipboard: access list not set on {Path.GetFileName(path)} ({e.Message})");
        }
    }
}
