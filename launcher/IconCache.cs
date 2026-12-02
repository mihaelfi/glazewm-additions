using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlazeLauncher;

/// <summary>
/// Loads shell icons (for AppsFolder items, exe paths, or known folders) on the shared STA worker and caches
/// them as frozen bitmaps, so the UI thread never touches the shell. The cache keeps the <see cref="MaxEntries"/> most
/// recently used icons; a path that had no icon is tried again after <see cref="RetryMissAfter"/>. Paths on the network
/// (UNC, mapped drives) get no shell icon at all (the row shows its glyph): the shell would ask the server, and an
/// unreachable one holds the shared worker for its timeout.
/// </summary>
internal sealed class IconCache(StaWorker worker, Func<string, Guid?, ImageSource?>? load = null, Func<string, bool>? isNetwork = null)
{
    private const int IconPx = 48; // rendered at 26 DIP; 48px stays crisp up to ~180% scaling
    public const int MaxEntries = 1500;
    public static readonly TimeSpan RetryMissAfter = TimeSpan.FromMinutes(1);

    private sealed record Entry(string Key, ImageSource? Icon, DateTime At);

    private readonly Func<string, Guid?, ImageSource?> _load = load ?? Load;
    private readonly Func<string, bool> _isNetwork = isNetwork ?? NetworkPath.Is;
    private readonly object _gate = new();
    private readonly Dictionary<string, LinkedListNode<Entry>> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<Entry> _order = new(); // most recently used first
    private readonly Dictionary<string, List<Action<ImageSource>>> _waiting = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Test seam: the current time.</summary>
    internal Func<DateTime> Clock { get; init; } = () => DateTime.UtcNow;

    /// <summary>Icons (and known misses) held now.</summary>
    public int Count { get { lock (_gate) return _cache.Count; } }

    /// <summary>True when the answer is known now: the icon, or null for none (no icon, or a network path).</summary>
    public bool TryGet(string parsingPath, out ImageSource? icon, Guid? knownFolderId = null)
    {
        icon = null;
        if (knownFolderId is null && _isNetwork(parsingPath)) return true;
        lock (_gate) return TryGetLocked(CacheKey(parsingPath, knownFolderId), out icon);
    }

    /// <summary>Calls <paramref name="onLoaded"/> (on the loader thread) once the icon is ready.</summary>
    public void Request(string parsingPath, Action<ImageSource>? onLoaded = null, Guid? knownFolderId = null)
    {
        if (knownFolderId is null && _isNetwork(parsingPath)) return;
        var key = CacheKey(parsingPath, knownFolderId);
        ImageSource? cached;
        lock (_gate)
        {
            if (!TryGetLocked(key, out cached))
            {
                if (!_waiting.TryGetValue(key, out var callbacks))
                {
                    _waiting[key] = callbacks = [];
                    worker.Post(() => LoadAndPublish(key, parsingPath, knownFolderId));
                }
                if (onLoaded is not null) callbacks.Add(onLoaded);
                return;
            }
        }
        if (cached is not null) onLoaded?.Invoke(cached);
    }

    private bool TryGetLocked(string key, out ImageSource? icon)
    {
        icon = null;
        if (!_cache.TryGetValue(key, out var node)) return false;
        _order.Remove(node);
        if (node.Value.Icon is null && Clock() - node.Value.At > RetryMissAfter)
        {
            _cache.Remove(key);
            return false;
        }
        _order.AddFirst(node);
        icon = node.Value.Icon;
        return true;
    }

    private void LoadAndPublish(string key, string parsingPath, Guid? knownFolderId)
    {
        ImageSource? image = null;
        try { image = _load(parsingPath, knownFolderId); }
        catch (Exception error) { Log.Error($"icon {parsingPath}", error); }

        List<Action<ImageSource>>? callbacks;
        lock (_gate)
        {
            if (_cache.Remove(key, out var old)) _order.Remove(old);
            _cache[key] = _order.AddFirst(new Entry(key, image, Clock()));
            while (_cache.Count > MaxEntries && _order.Last is { } oldest)
            {
                _order.RemoveLast();
                _cache.Remove(oldest.Value.Key);
            }
            _waiting.Remove(key, out callbacks);
        }
        if (image is not null && callbacks is not null)
            foreach (var callback in callbacks) callback(image);
    }

    private static string CacheKey(string parsingPath, Guid? knownFolderId) => knownFolderId is { } folderId
        ? $"known-folder:{folderId:D}|{parsingPath}"
        : parsingPath;

    private static ImageSource? Load(string parsingPath, Guid? knownFolderId)
    {
        var iid = typeof(Native.IShellItemImageFactory).GUID;
        if (knownFolderId is { } folderId
            && Native.SHGetKnownFolderItem(in folderId, 0, IntPtr.Zero, in iid, out var folder) == 0 && folder is not null
            && GetIcon(folder, parsingPath) is { } icon)
            return icon;

        if (Native.SHCreateItemFromParsingName(parsingPath, IntPtr.Zero, ref iid, out var factory) != 0 || factory is null)
            return null;
        return GetIcon(factory, parsingPath);
    }

    private static ImageSource? GetIcon(Native.IShellItemImageFactory factory, string parsingPath)
    {
        IntPtr hbm = IntPtr.Zero;
        try
        {
            var size = new Native.SIZE { cx = IconPx, cy = IconPx };
            if (factory.GetImage(size, Native.SIIGBF_BIGGERSIZEOK | Native.SIIGBF_ICONONLY, out hbm) != 0 || hbm == IntPtr.Zero)
                return null;
            return FromHBitmap(hbm);
        }
        catch (Exception e)
        {
            Log.Error($"icon {parsingPath}", e);
            return null;
        }
        finally
        {
            if (hbm != IntPtr.Zero) Native.DeleteObject(hbm);
            System.Runtime.InteropServices.Marshal.ReleaseComObject(factory);
        }
    }

    /// <summary>Copies a 32bpp HBITMAP into a frozen BitmapSource, keeping its alpha channel
    /// (Imaging.CreateBitmapSourceFromHBitmap drops it).</summary>
    private static BitmapSource? FromHBitmap(IntPtr hbm)
    {
        if (Native.GetObject(hbm, System.Runtime.InteropServices.Marshal.SizeOf<Native.BITMAP>(), out var bmp) == 0) return null;
        int w = bmp.bmWidth, h = Math.Abs(bmp.bmHeight);
        if (w <= 0 || h <= 0) return null;

        var bi = new Native.BITMAPINFOHEADER
        {
            biSize = 40, biWidth = w, biHeight = -h /* top-down */, biPlanes = 1, biBitCount = 32, biCompression = 0,
        };
        var pixels = new byte[w * h * 4];
        var hdc = Native.GetDC(IntPtr.Zero);
        try
        {
            if (Native.GetDIBits(hdc, hbm, 0, (uint)h, pixels, ref bi, 0) == 0) return null;
        }
        finally { Native.ReleaseDC(IntPtr.Zero, hdc); }

        bool anyAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { anyAlpha = true; break; }
        if (!anyAlpha) for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;

        var src = BitmapSource.Create(w, h, 96, 96, anyAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgra32, null, pixels, w * 4);
        src.Freeze();
        return src;
    }
}
