using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace GlazeLauncher;

internal enum ClipboardKind { Text = 0, Image = 1, Files = 2 }

/// <summary>One history entry. <paramref name="Text"/> is the text (at most <see cref="ClipboardStore.HeadLength"/>
/// characters of it: <see cref="IsPartial"/> says the rest is in the database), or the file paths one per line; "" for an
/// image. <paramref name="Copied"/> is UTC (the last copy); <paramref name="Source"/> the program that copied it, when known.</summary>
internal sealed record ClipboardEntry(long Id, string Text, DateTime Copied, string? Source)
{
    public ClipboardKind Kind { get; init; }
    public bool Pinned { get; init; }
    /// <summary>Characters in the whole text (-1: <see cref="Text"/> is all of it).</summary>
    public int Length { get; init; } = -1;
    /// <summary>Lines in the whole text (0: count them in <see cref="Text"/>).</summary>
    public int Lines { get; init; }
    /// <summary>Size on disk: the text in UTF-8, or the PNG file (-1: work it out from <see cref="Text"/>).</summary>
    public long Bytes { get; init; } = -1;
    public string? ImageFile { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>A small PNG for the row (images only).</summary>
    public byte[]? Thumbnail { get; init; }
    /// <summary>The formatted versions stored with a text copy (HTML, RTF); read with <see cref="ClipboardHistory.Formats"/>.</summary>
    public RichFormat Rich { get; init; }

    public bool IsRich => Kind == ClipboardKind.Text && Rich != RichFormat.None;
    public int FullLength => Length < 0 ? Text.Length : Length;
    public bool IsPartial => Kind != ClipboardKind.Image && FullLength > Text.Length;
    public int LineCount => Lines > 0 ? Lines : CountLines(Text);
    public long Size => Bytes >= 0 ? Bytes : System.Text.Encoding.UTF8.GetByteCount(Text);
    public IReadOnlyList<string> Files => Kind == ClipboardKind.Files ? Text.Split('\n', StringSplitOptions.RemoveEmptyEntries) : [];

    /// <summary>What an image matches: "image", "png", its size both ways, the program and the date it was copied.</summary>
    public string SearchText => Kind switch
    {
        ClipboardKind.Image => ImageSearchText(Width, Height, Source, Copied),
        ClipboardKind.Files => FilesSearchText(Text, Source),
        _ => Text,
    };

    public static string ImageSearchText(int width, int height, string? source, DateTime copiedUtc) =>
        $"image png {width}x{height} {width}×{height} {source} {copiedUtc.ToLocalTime():yyyy-MM-dd}".TrimEnd();

    public static string FilesSearchText(string paths, string? source) => $"{paths}\nfiles {source}".TrimEnd();

    public static int CountLines(string text) => text.AsSpan().TrimEnd("\r\n").Count('\n') + 1;
}

/// <summary>What the clipboard held after a change: its text, copied files or image bytes (whichever it had), whether the
/// program that put it there asked to keep it out of clipboard history (password managers do), and that program's name.</summary>
internal readonly record struct ClipboardCapture(string? Text, bool Excluded = false, string? Source = null)
{
    /// <summary>The paths of copied files (<c>CF_HDROP</c>).</summary>
    public IReadOnlyList<string>? Files { get; init; }
    /// <summary>Image bytes: the clipboard's <c>PNG</c> format, or <c>CF_DIB</c> (<see cref="ImageIsPng"/> false).</summary>
    public byte[]? Image { get; init; }
    public bool ImageIsPng { get; init; }
    /// <summary>The text's <c>HTML Format</c> (CF_HTML) and <c>Rich Text Format</c> data, raw, when the copy had them.</summary>
    public byte[]? Html { get; init; }
    public byte[]? Rtf { get; init; }
    /// <summary>The launcher itself put it there (a paste or copy from the history, the calculator …).</summary>
    public bool FromLauncher { get; init; }
}

/// <summary>A search hit from the database (not the in-memory cache): the entry, how it matched, and the title to show.</summary>
internal sealed record ClipboardHit(ClipboardEntry Entry, TextMatch Match, string Title);

/// <summary>The history's size on disk (what the cap counts) and its entries.</summary>
internal readonly record struct ClipboardUsage(long Bytes, long Entries, long Images, long Pinned);

/// <summary>
/// The launcher's clipboard history: text, images and copied files, in a SQLite database (<see cref="ClipboardStore"/>).
/// <para>Nothing here blocks the UI thread. Changes go to one writer thread, which does the hashing, image encoding and
/// writes in batched transactions, then applies the limits (size cap, optional count and age). The newest
/// <see cref="CacheSize"/> entries and every pinned one stay in memory (<see cref="Entries"/>, with the first
/// <see cref="ClipboardStore.HeadLength"/> characters of text), so searching them is instant; older entries are found by
/// the full-text index on a background task (<see cref="Older"/>), which raises <see cref="Changed"/> when they're in.</para>
/// <para>Identical content moves to the top instead of repeating. Entries a program marks as private, whitespace-only text,
/// text over <see cref="MaxTextLength"/>, and copies from <c>clipboard.excludedApps</c> are never kept. Thread-safe.</para>
/// </summary>
internal sealed class ClipboardHistory : IDisposable
{
    /// <summary>Longer text isn't kept (about 2 MB per entry).</summary>
    public const int MaxTextLength = 1_000_000;
    /// <summary>Entries kept in memory for instant search (besides pinned ones): about 2,000 × 8 KB at most.</summary>
    public const int CacheSize = 2000;
    /// <summary>At most this many copied files in one entry.</summary>
    public const int MaxFiles = 10_000;
    /// <summary>Database hits per search (newest first).</summary>
    public const int SearchLimit = 200;
    /// <summary>How long one background search may keep paging past candidates that don't really match.</summary>
    public static readonly TimeSpan SearchBudget = TimeSpan.FromMilliseconds(40);

    private readonly Func<ClipboardSettings> _options;
    private readonly Func<DateTime> _now;
    private readonly ClipboardStore _store;
    private readonly string? _legacyPath;
    private readonly BlockingCollection<Op> _queue = new();
    private readonly Thread _writer;
    private readonly Timer _maintenance;
    private readonly Lock _gate = new();
    private List<ClipboardEntry> _cache = [];
    /// <summary>Entries with ids below this aren't in the cache (0: the cache has every entry).</summary>
    private long _floor;
    private bool _enabled = true, _keep = true, _configured, _shutDown;
    private ClipboardUsage _usage;

    private readonly Lock _searchGate = new();
    private (string Match, SearchTerms Terms)? _wanted;
    private string? _hitsFor;
    private IReadOnlyList<ClipboardHit> _hits = [];
    private bool _searching;

    private sealed record Op(Func<bool> Run, bool Exclusive = false, TaskCompletionSource? Done = null);

    /// <param name="folder">The launcher's data folder: <c>clipboard.db</c>, <c>clipboard-images\</c>, and the older
    /// <c>clipboard.dat</c> (imported once, then deleted).</param>
    public ClipboardHistory(Func<ClipboardSettings> options, string folder, Func<DateTime>? now = null)
    {
        _options = options;
        _now = now ?? (() => DateTime.UtcNow);
        _store = new ClipboardStore(Path.Combine(folder, "clipboard.db"), Path.Combine(folder, "clipboard-images"));
        _legacyPath = Path.Combine(folder, "clipboard.dat");
        // STA: WPF imaging (WIC) for the images; nothing calls into this thread, so it needs no message loop.
        _writer = new Thread(WriterLoop) { IsBackground = true, Name = "clipboard writer" };
        _writer.SetApartmentState(ApartmentState.STA);
        _writer.Start();
        _maintenance = new Timer(_ => Enqueue(new Op(() => Enforce())), null, TimeSpan.FromHours(1), TimeSpan.FromHours(1));
    }

    public ClipboardStore Store => _store;

    /// <summary>The current <c>clipboard</c> settings.</summary>
    public ClipboardSettings Options => _options();

    /// <summary>The history changed (an entry added, removed or pinned, or older search hits arrived). On a background thread.</summary>
    public event Action? Changed;

    /// <summary>The cached entries, newest first: the newest <see cref="CacheSize"/> and all pinned ones, without those
    /// past <c>clipboard.keepDays</c>.</summary>
    public IReadOnlyList<ClipboardEntry> Entries
    {
        get
        {
            int days = _options().KeepDays;
            lock (_gate)
            {
                if (days <= 0) return _cache.ToArray();
                var oldest = _now() - TimeSpan.FromDays(days);
                return _cache.Where(e => e.Pinned || e.Copied >= oldest).ToArray();
            }
        }
    }

    /// <summary>Every entry in the database (the cache may hold fewer), and its size on disk.</summary>
    public ClipboardUsage Usage { get { lock (_gate) return _usage; } }

    /// <summary>Unpinned entries a clear would remove: all of them, or those copied within <paramref name="within"/>.
    /// Counted in the cache, so "2,000" may mean more.</summary>
    public long Clearable(TimeSpan? within)
    {
        lock (_gate)
        {
            if (within is null) return _usage.Entries - _usage.Pinned;
            var since = _now() - within.Value;
            return _cache.Count(e => !e.Pinned && e.Copied >= since);
        }
    }

    // ------------------------------------------------------------ configuration and lifetime

    /// <summary>Applies the switch and <c>clipboard.keepAfterRestart</c> (at start and on every settings change). Off
    /// forgets the history, the database and its images. Not keeping it after a restart: the history is wiped at start
    /// (here) and at quit (<see cref="Shutdown"/>). Every call applies the limits again.</summary>
    public void Configure(bool enabled, bool keepAfterRestart)
    {
        bool first, wasEnabled;
        lock (_gate)
        {
            first = !_configured;
            _configured = true;
            wasEnabled = _enabled;
            _enabled = enabled;
            _keep = keepAfterRestart;
        }
        if (first)
            Enqueue(new Op(() =>
            {
                if (!enabled || !keepAfterRestart) WipeStore();
                if (enabled) OpenStore();
                else DeleteLegacy();
                return true;
            }, Exclusive: true));
        else if (wasEnabled && !enabled)
            Enqueue(new Op(() => { WipeStore(); return true; }, Exclusive: true));
        else if (!wasEnabled && enabled)
            Enqueue(new Op(() => { OpenStore(); return true; }, Exclusive: true));
        Enqueue(new Op(() => Enforce()));
    }

    /// <summary>Waits until every queued change is written (tests, and before quitting).</summary>
    public void Flush(TimeSpan? timeout = null)
    {
        if (_queue.IsAddingCompleted || Thread.CurrentThread == _writer) return;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!Enqueue(new Op(() => false, Done: done))) return;
        done.Task.Wait(timeout ?? TimeSpan.FromSeconds(30));
    }

    /// <summary>At quit: writes what's queued, wipes the history when it isn't kept after a restart, and stops the writer.</summary>
    public void Shutdown()
    {
        bool wipe;
        lock (_gate)
        {
            if (_shutDown) return;
            _shutDown = true;
            wipe = !_keep || !_enabled;
        }
        _maintenance.Dispose();
        if (wipe) Enqueue(new Op(() => { WipeStore(); return false; }, Exclusive: true));
        Flush();
        _queue.CompleteAdding();
        _writer.Join(TimeSpan.FromSeconds(10));
        _store.Close();
    }

    public void Dispose() => Shutdown();

    // ------------------------------------------------------------ changes

    /// <summary>Records a clipboard change; false when it isn't kept (private, excluded app, nothing usable, too long, or
    /// off). The work happens on the writer thread.</summary>
    public bool Add(ClipboardCapture capture)
    {
        if (capture.Excluded) return false;
        var options = _options();
        lock (_gate) if (!_enabled || _shutDown) return false;
        if (options.IsExcluded(capture.Source)) return false;
        var copied = _now();
        var source = capture.Source;

        if (capture.Files is { Count: > 0 } files && options.Files)
        {
            var paths = files.Where(p => !string.IsNullOrWhiteSpace(p)).Take(MaxFiles).ToList();
            if (paths.Count > 0) return Enqueue(new Op(() => Stored(_store.AddFiles(paths, source, copied))));
        }
        if (capture.Text is { } text)
        {
            if (text.Length > MaxTextLength || string.IsNullOrWhiteSpace(text)) return false;
            var (html, rtf) = options.RichText ? (capture.Html, capture.Rtf) : (null, null);
            // The launcher's own plain copy of an entry (Paste as plain text) must not strip the entry's formatting.
            bool keepFormats = capture.FromLauncher && html is null && rtf is null;
            return Enqueue(new Op(() => Stored(_store.AddText(text, source, copied, RichText.Prepare(html, rtf), keepFormats))));
        }
        if (capture.Image is { Length: > 0 } image && options.Images)
        {
            bool png = capture.ImageIsPng;
            if (ClipboardImages.TooLarge(image, png)) return false;
            return Enqueue(new Op(() =>
            {
                var sw = Stopwatch.StartNew();
                if (ClipboardImages.Process(image, png) is not { } processed) return false;
                var stored = _store.AddImage(processed, source, copied);
                Log.Info($"clipboard: image {processed.Width}×{processed.Height} kept ({processed.Png.Length / 1024} KB, {sw.ElapsedMilliseconds} ms)");
                return Stored(stored);
            }));
        }
        return false;
    }

    public void Delete(long id) => Enqueue(new Op(() => Removed(_store.Delete(id))));

    public void SetPinned(long id, bool pinned) => Enqueue(new Op(() =>
    {
        if (!_store.SetPinned(id, pinned)) return false;
        lock (_gate)
        {
            int i = _cache.FindIndex(e => e.Id == id);
            if (i >= 0) _cache[i] = _cache[i] with { Pinned = pinned };
        }
        return true;
    }));

    /// <summary>Removes the unpinned entries copied within <paramref name="within"/>, or all unpinned ones (null).</summary>
    public void Clear(TimeSpan? within = null)
    {
        var since = within is { } w ? _now() - w : (DateTime?)null;
        Enqueue(new Op(() => Removed(_store.Clear(since))));
    }

    private bool Enqueue(Op op)
    {
        try
        {
            _queue.Add(op);
            return true;
        }
        catch (InvalidOperationException)
        {
            op.Done?.TrySetResult();
            return false;
        }
    }

    // ------------------------------------------------------------ the writer thread

    private void WriterLoop()
    {
        foreach (var first in _queue.GetConsumingEnumerable())
        {
            var batch = new List<Op> { first };
            while (batch.Count < 64 && _queue.TryTake(out var more)) batch.Add(more);
            bool changed = false, wrote = false;
            Microsoft.Data.Sqlite.SqliteTransaction? tx = null;
            try
            {
                foreach (var op in batch)
                {
                    if (op.Exclusive)
                    {
                        Commit(ref tx);
                        changed |= Run(op);
                        wrote = true;
                        continue;
                    }
                    if (tx is null && _store.IsOpen) tx = _store.Begin();
                    bool did = Run(op);
                    changed |= did;
                    wrote |= did;
                }
                Commit(ref tx);
                if (wrote && _store.IsOpen)
                {
                    tx = _store.Begin();
                    changed |= Enforce();
                    Commit(ref tx);
                }
            }
            catch (Exception e)
            {
                Log.Error("clipboard: writing the history", e);
                try { tx?.Rollback(); } catch (Exception) { /* the connection already rolled back */ }
                tx?.Dispose();
                tx = null;
            }
            UpdateUsage();
            foreach (var op in batch) op.Done?.TrySetResult();
            if (changed)
            {
                lock (_searchGate) _hitsFor = null;
                Changed?.Invoke();
            }
        }
    }

    private static bool Run(Op op)
    {
        try { return op.Run(); }
        catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or IOException or UnauthorizedAccessException
                                      or InvalidOperationException or ArgumentException)
        {
            Log.Error("clipboard: a history change failed", e);
            return false;
        }
    }

    private static void Commit(ref Microsoft.Data.Sqlite.SqliteTransaction? tx)
    {
        if (tx is null) return;
        tx.Commit();
        tx.Dispose();
        tx = null;
    }

    private void OpenStore()
    {
        var sw = Stopwatch.StartNew();
        _store.Open();
        ImportLegacy();
        var entries = _store.LoadNewest(CacheSize);
        lock (_gate)
        {
            _cache = entries;
            _floor = Floor(entries);
        }
        UpdateUsage();
        Log.Info($"clipboard: history open, {_store.Count} entries ({entries.Count} in memory) in {sw.ElapsedMilliseconds} ms");
    }

    private void WipeStore()
    {
        _store.Wipe();
        DeleteLegacy();
        lock (_gate)
        {
            _cache = [];
            _floor = 0;
        }
        UpdateUsage();
    }

    /// <summary>The id below which entries aren't cached: the oldest cached unpinned entry when the cache is full.</summary>
    private static long Floor(List<ClipboardEntry> cache)
    {
        int unpinned = 0;
        long floor = 0;
        foreach (var e in cache)
        {
            if (e.Pinned) continue;
            unpinned++;
            floor = e.Id;
        }
        return unpinned >= CacheSize ? floor : 0;
    }

    private bool Stored(ClipboardStore.Stored stored)
    {
        lock (_gate)
        {
            if (stored.Replaced is { } old) _cache.RemoveAll(e => e.Id == old);
            _cache.Insert(0, stored.Entry);
            int unpinned = 0;
            for (int i = 0; i < _cache.Count; i++)
            {
                if (_cache[i].Pinned) continue;
                if (++unpinned <= CacheSize) continue;
                _cache.RemoveAt(i--);
            }
            if (_floor != 0 || unpinned > CacheSize) _floor = Floor(_cache);
        }
        return true;
    }

    private bool Removed(List<long> ids)
    {
        if (ids.Count == 0) return false;
        var gone = ids.ToHashSet();
        long floor;
        int missing;
        lock (_gate)
        {
            _cache.RemoveAll(e => gone.Contains(e.Id));
            floor = _floor;
            missing = CacheSize - _cache.Count(e => !e.Pinned);
        }
        // Older entries move up into the cache.
        if (floor != 0 && missing > 0)
        {
            var older = _store.LoadOlder(floor, missing);
            lock (_gate)
            {
                _cache.AddRange(older);
                _floor = older.Count < missing ? 0 : older[^1].Id;
            }
        }
        _pendingReclaim = true;
        return true;
    }

    private bool _pendingReclaim;

    private bool Enforce() => _store.IsOpen && Removed(_store.Enforce(_options(), _now()));

    private void UpdateUsage()
    {
        if (_store.IsOpen && _store.HasUndeletedFiles)
        {
            try { _store.RetryUndeletedFiles(); }
            catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Info($"clipboard: image files not retried ({e.Message})"); }
        }
        if (_pendingReclaim && _store.IsOpen)
        {
            _pendingReclaim = false;
            try { _store.Reclaim(); }
            catch (Microsoft.Data.Sqlite.SqliteException e) { Log.Info($"clipboard: reclaiming space ({e.Message})"); }
        }
        var usage = _store.IsOpen
            ? new ClipboardUsage(_store.UsedBytes(), _store.Count, _store.Images, _store.Pinned)
            : default;
        lock (_gate) _usage = usage;
    }

    // ------------------------------------------------------------ the older text file

    private void ImportLegacy()
    {
        if (_legacyPath is null || !File.Exists(_legacyPath)) return;
        try
        {
            var entries = DpapiClipboardVault.Load(_legacyPath);
            foreach (var entry in entries.OrderBy(e => e.Copied))
                if (!string.IsNullOrWhiteSpace(entry.Text) && entry.Text.Length <= MaxTextLength)
                    _store.AddText(entry.Text, entry.Source, entry.Copied);
            Log.Info($"clipboard: {entries.Count} entries imported from clipboard.dat");
        }
        catch (Exception e) when (e is IOException or JsonException or System.ComponentModel.Win32Exception
                                      or Microsoft.Data.Sqlite.SqliteException or UnauthorizedAccessException)
        {
            Log.Info($"clipboard: clipboard.dat not imported ({e.Message})");
        }
        DeleteLegacy();
    }

    private void DeleteLegacy()
    {
        if (_legacyPath is null) return;
        try
        {
            File.Delete(_legacyPath);
            File.Delete(_legacyPath + ".tmp");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Info($"clipboard: clipboard.dat not deleted ({e.Message})"); }
    }

    // ------------------------------------------------------------ reading

    /// <summary>The whole text of an entry (read from the database when only its start is cached); for pasting.</summary>
    public string FullText(ClipboardEntry entry)
    {
        if (!entry.IsPartial) return entry.Text;
        try { return _store.Read(db => ClipboardStore.Body(db, entry.Id)) ?? entry.Text; }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Info($"clipboard: full text not read ({e.Message})");
            return entry.Text;
        }
    }

    public string? ImagePath(ClipboardEntry entry) =>
        entry.ImageFile is { } file ? Path.Combine(_store.ImageFolder, file) : null;

    /// <summary>The first <paramref name="chars"/> characters of an entry's text, read from the database when more than
    /// its cached start is wanted (the preview).</summary>
    public string TextHead(ClipboardEntry entry, int chars)
    {
        if (!entry.IsPartial || entry.Text.Length >= chars) return entry.Text.Length > chars ? entry.Text[..chars] : entry.Text;
        try { return _store.Read(db => ClipboardStore.BodyHead(db, entry.Id, chars)) ?? entry.Text; }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Info($"clipboard: text not read for the preview ({e.Message})");
            return entry.Text;
        }
    }

    /// <summary>A rich entry's HTML and RTF (null for a plain one, or when they can't be read: it pastes as plain text then).</summary>
    public RichFormats? Formats(ClipboardEntry entry)
    {
        if (!entry.IsRich) return null;
        try { return _store.Read(db => ClipboardStore.Formats(db, entry.Id)); }
        catch (Microsoft.Data.Sqlite.SqliteException e)
        {
            Log.Info($"clipboard: formats not read ({e.Message})");
            return null;
        }
    }

    /// <summary>
    /// Database hits for a search, beyond the cache: entries older than the cache, and cached entries whose text is longer
    /// than its cached start. Never waits: the query runs on a background task; until its hits are in, the previous
    /// query's are returned (the provider checks them again), and <see cref="Changed"/> says when they're in. Queries
    /// without a word of 3 or more characters search only the cache.
    /// </summary>
    public (IReadOnlyList<ClipboardHit> Hits, bool Current) Older(SearchTerms terms)
    {
        if (ClipboardStore.MatchQuery(terms.Words) is not { } match) return ([], true);
        lock (_searchGate)
        {
            var key = match + (terms.Loose ? "\u0001*" : "");
            if (_hitsFor == key) return (_hits, true);
            if (_wanted?.Match != key)
            {
                _wanted = (key, terms);
                if (!_searching)
                {
                    _searching = true;
                    Background.Run("clipboard search", SearchLoop);
                }
            }
            return (_hits, false);
        }
    }

    private void SearchLoop()
    {
        while (true)
        {
            (string Key, SearchTerms Terms) wanted;
            lock (_searchGate)
            {
                if (_wanted is not { } w || w.Match == _hitsFor) { _searching = false; return; }
                wanted = w;
            }
            IReadOnlyList<ClipboardHit> hits;
            try { hits = SearchDatabase(wanted.Terms); }
            catch (Exception e) when (e is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
            {
                Log.Info($"clipboard: search failed ({e.Message})");
                hits = [];
            }
            lock (_searchGate)
            {
                _hits = hits;
                _hitsFor = wanted.Key;
            }
            Changed?.Invoke();
        }
    }

    /// <summary>The database search itself (any thread): the full-text index narrows it down, the launcher's own matching
    /// decides (word order for a strict query, the snippet).</summary>
    internal IReadOnlyList<ClipboardHit> SearchDatabase(SearchTerms terms)
    {
        if (ClipboardStore.MatchQuery(terms.Words) is not { } match) return [];
        long floor;
        List<ClipboardEntry> partial;
        HashSet<long> cached;
        lock (_gate)
        {
            floor = _floor;
            partial = _cache.Where(e => e.IsPartial).ToList();
            cached = _cache.Select(e => e.Id).ToHashSet();
        }
        return _store.Read(db =>
        {
            var hits = new List<ClipboardHit>();
            // The index has no positions, so some candidates have the trigrams but not the words: page on until enough
            // are confirmed, the candidates run out, or the time budget is spent.
            var budget = Stopwatch.StartNew();
            for (long below = floor; below != 0 && hits.Count < SearchLimit && budget.Elapsed < SearchBudget;)
            {
                var page = ClipboardStore.SearchOlder(db, match, below, SearchLimit);
                foreach (var entry in page)
                    if (!cached.Contains(entry.Id) && Verify(db, entry, terms) is { } hit) hits.Add(hit);
                below = page.Count < SearchLimit ? 0 : page[^1].Id;
            }
            if (partial.Count > 0)
            {
                // Long cached entries whose start didn't match: one query over their id range, then their whole text.
                var matching = ClipboardStore.MatchingIds(db, match, partial.Min(e => e.Id));
                foreach (var entry in partial)
                    if (matching.Contains(entry.Id) && Verify(db, entry, terms) is { } hit) hits.Add(hit);
            }
            return (IReadOnlyList<ClipboardHit>)hits;
        }) ?? [];
    }

    private static ClipboardHit? Verify(Microsoft.Data.Sqlite.SqliteConnection db, ClipboardEntry entry, SearchTerms terms)
    {
        if (ClipboardSearchProvider.Match(terms, entry) is { } hit) return new ClipboardHit(entry, hit.Match, hit.Title);
        if (!entry.IsPartial || ClipboardStore.Body(db, entry.Id) is not { } body) return null;
        return ClipboardSearchProvider.Match(terms, body) is { } deep ? new ClipboardHit(entry, deep.Match, deep.Title) : null;
    }
}

/// <summary>The older history file (<c>clipboard.dat</c>, DPAPI-encrypted JSON for the current Windows user), read once
/// to import it into the database.</summary>
internal static class DpapiClipboardVault
{
    private static readonly byte[] Entropy = "GlazeLauncher clipboard history v1"u8.ToArray();

    internal sealed record LegacyEntry(string Text, DateTime Copied, string? Source);

    public static IReadOnlyList<LegacyEntry> Load(string path)
    {
        var json = Dpapi.Unprotect(File.ReadAllBytes(path), Entropy);
        return JsonSerializer.Deserialize<List<LegacyEntry>>(json) ?? [];
    }

    /// <summary>Writes a file in the old format (tests).</summary>
    public static void Save(string path, IEnumerable<LegacyEntry> entries) =>
        File.WriteAllBytes(path, Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(entries.ToList()), Entropy));
}

/// <summary>CryptProtectData / CryptUnprotectData for the current user (no extra package).</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public IntPtr Data;
    }

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string? description, ref Blob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, ref Blob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);

    public static byte[] Protect(byte[] data, byte[] entropy) => Run(data, entropy, protect: true);

    public static byte[] Unprotect(byte[] data, byte[] entropy) => Run(data, entropy, protect: false);

    private static byte[] Run(byte[] data, byte[] entropy, bool protect)
    {
        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = dataHandle.AddrOfPinnedObject() };
            var salt = new Blob { Size = entropy.Length, Data = entropyHandle.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref input, null, ref salt, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref salt, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
        finally
        {
            dataHandle.Free();
            entropyHandle.Free();
        }
    }
}

