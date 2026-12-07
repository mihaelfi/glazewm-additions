using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BrowserTab = GlazeLauncher.BrowserTabSearchProvider.BrowserTab;

namespace GlazeLauncher;

/// <summary>A screenshot of a browser tab taken while it was in front.</summary>
/// <param name="Handle">The browser window.</param>
/// <param name="RuntimeId">The tab's UI Automation runtime ID within that window.</param>
/// <param name="Title">The tab's title when it was taken: the picture is shown only while the title is the same.</param>
/// <param name="Jpeg">The picture (JPEG).</param>
/// <param name="CapturedAt">When it was taken (Unix ms).</param>
internal sealed record TabCapture(long Handle, string RuntimeId, string Title, byte[] Jpeg, long CapturedAt);

/// <summary>Takes a picture of a top-level window (blocking; tests fake it).</summary>
internal interface IWindowCapturer
{
    /// <summary>The window's visible frame as a JPEG at most <paramref name="maxWidth"/> pixels wide; null when it can't be
    /// taken (gone, minimized, too small, or the picture came out blank).</summary>
    byte[]? Capture(long handle, int maxWidth);
}

/// <summary>
/// Screenshots of browser tabs, so a background tab's preview can show that tab instead of the window's tab in front
/// (extension-free; the browser extension, where installed, sends its own). A window's front tab is captured when the
/// launcher opens (after the tab read) and when focus leaves a browser window, on one background thread of its own,
/// never for private windows. In memory only, at most <see cref="MaxCount"/> pictures and <see cref="MaxBytes"/> bytes
/// (least recently used go first), each for <see cref="MaxAge"/>; a picture goes as soon as its tab or window does.
/// </summary>
internal sealed class TabCaptures(IWindowCapturer capturer, Func<bool>? enabled = null)
{
    public const int MaxCount = 40, MaxBytes = 8 * 1024 * 1024, MaxWidth = 720;
    public static readonly TimeSpan MaxAge = TimeSpan.FromHours(2);
    /// <summary>A front tab captured more recently than this (with the same title) isn't captured again.</summary>
    public static readonly TimeSpan Fresh = TimeSpan.FromSeconds(30);

    private readonly object _gate = new();
    private readonly Dictionary<(long Handle, string RuntimeId), (TabCapture Capture, long LastUsed)> _captures = [];
    private readonly HashSet<(long, string)> _queued = [];
    private long _use;
    private Worker? _worker;

    /// <summary>Test seam: the current time.</summary>
    internal Func<DateTimeOffset> Clock { get; init; } = () => DateTimeOffset.Now;

    /// <summary>Test seam: runs the capture work (default: the capture thread).</summary>
    internal Action<Action>? Run { get; init; }

    public bool Enabled => enabled?.Invoke() ?? true;

    /// <summary>How many pictures are kept, and their bytes (tests).</summary>
    internal (int Count, long Bytes) Size
    {
        get { lock (_gate) return (_captures.Count, _captures.Values.Sum(entry => (long)entry.Capture.Jpeg.Length)); }
    }

    /// <summary>The tab's picture, when there's one of the same title that isn't too old.</summary>
    public TabCapture? For(BrowserTab tab)
    {
        if (tab.IsPrivate || !Enabled) return null;
        lock (_gate)
        {
            if (!_captures.TryGetValue((tab.Host.Handle, tab.RuntimeId), out var entry)) return null;
            if (entry.Capture.Title != tab.Title || Clock().ToUnixTimeMilliseconds() - entry.Capture.CapturedAt > MaxAge.TotalMilliseconds)
                return null;
            _captures[(tab.Host.Handle, tab.RuntimeId)] = (entry.Capture, ++_use);
            return entry.Capture;
        }
    }

    /// <summary>A fresh tab read: pictures of tabs and windows that are gone are dropped, and each window's front tab is
    /// captured unless it was just now.</summary>
    public void AfterRead(IReadOnlyList<BrowserTab> tabs)
    {
        if (!Enabled) return;
        var open = tabs.Select(tab => (tab.Host.Handle, tab.RuntimeId)).ToHashSet();
        lock (_gate)
            foreach (var key in _captures.Keys.Where(key => !open.Contains(key)).ToList()) _captures.Remove(key);
        foreach (var tab in tabs.Where(tab => tab.IsActive)) Queue(tab);
    }

    /// <summary>Captures the tab now (on the capture thread) unless it's private, already queued, or was captured with this
    /// title within <see cref="Fresh"/>.</summary>
    public void Queue(BrowserTab tab)
    {
        if (tab.IsPrivate || !Enabled || tab.Host.Handle == 0) return;
        var key = (tab.Host.Handle, tab.RuntimeId);
        long now = Clock().ToUnixTimeMilliseconds();
        lock (_gate)
        {
            if (_captures.TryGetValue(key, out var entry) && entry.Capture.Title == tab.Title && now - entry.Capture.CapturedAt < Fresh.TotalMilliseconds)
                return;
            if (!_queued.Add(key)) return;
        }
        Post(() =>
        {
            try
            {
                if (Enabled && capturer.Capture(tab.Host.Handle, MaxWidth) is { } jpeg) Store(new TabCapture(tab.Host.Handle, tab.RuntimeId, tab.Title, jpeg, Clock().ToUnixTimeMilliseconds()));
            }
            finally
            {
                lock (_gate) _queued.Remove(key);
            }
        });
    }

    /// <summary>Focus left a browser window: its front tab is read (UI Automation) and captured, on the capture thread.</summary>
    public void FocusLeft(WmWindow window, Func<WmWindow, IReadOnlyList<BrowserTab>> tabsOf)
    {
        if (!Enabled || window.Handle == 0) return;
        Post(() =>
        {
            if (tabsOf(window).FirstOrDefault(tab => tab.IsActive) is { } front) Queue(front);
        });
    }

    /// <summary>Keeps a picture, dropping expired ones and then the least recently used beyond the caps.</summary>
    internal void Store(TabCapture capture)
    {
        lock (_gate)
        {
            _captures[(capture.Handle, capture.RuntimeId)] = (capture, ++_use);
            long now = Clock().ToUnixTimeMilliseconds();
            foreach (var key in _captures.Where(kv => now - kv.Value.Capture.CapturedAt > MaxAge.TotalMilliseconds).Select(kv => kv.Key).ToList())
                _captures.Remove(key);
            long bytes = _captures.Values.Sum(entry => (long)entry.Capture.Jpeg.Length);
            while (_captures.Count > MaxCount || bytes > MaxBytes && _captures.Count > 1)
            {
                var oldest = _captures.MinBy(kv => kv.Value.LastUsed);
                bytes -= oldest.Value.Capture.Jpeg.Length;
                _captures.Remove(oldest.Key);
            }
        }
    }

    /// <summary>Forgets every picture (the setting turned off).</summary>
    public void Clear()
    {
        lock (_gate) _captures.Clear();
    }

    /// <summary>The preview's picture for a background tab with a capture; null otherwise.</summary>
    public PreviewPicture? PictureFor(BrowserTab tab, string browser)
    {
        if (tab.IsActive || For(tab) is not { } capture) return null;
        var key = (tab.Host.Handle, tab.RuntimeId);
        return new PreviewPicture($"tabcap:{capture.Handle}:{capture.RuntimeId}:{capture.CapturedAt}", tab.Title, browser, windowVisible: false,
            _ =>
            {
                lock (_gate)
                    return Task.FromResult(_captures.TryGetValue(key, out var entry) && entry.Capture.CapturedAt == capture.CapturedAt
                        ? new PreviewImage(entry.Capture.Jpeg, entry.Capture.CapturedAt) : null);
            });
    }

    private void Post(Action work)
    {
        if (Run is { } run) { run(work); return; }
        Worker worker;
        lock (_gate) worker = _worker ??= new Worker();
        worker.Add(work);
    }

    /// <summary>One below-normal background thread: a capture never runs on the UI thread, and a hung browser only stalls
    /// this thread.</summary>
    private sealed class Worker
    {
        private readonly System.Collections.Concurrent.BlockingCollection<Action> _queue = [];

        public Worker() => new Thread(() =>
        {
            foreach (var work in _queue.GetConsumingEnumerable())
            {
                try { work(); }
                catch (Exception e) { Log.Error("tab captures", e); }
            }
        })
        { IsBackground = true, Name = "tab captures", Priority = ThreadPriority.BelowNormal }.Start();

        public void Add(Action work) => _queue.Add(work);
    }
}

/// <summary>
/// <see cref="IWindowCapturer"/> with <c>PrintWindow(PW_RENDERFULLCONTENT)</c>, which renders a Chromium window's GPU
/// content (about 35 ms for a 1900×1000 window), cropped to its visible frame (<c>DWMWA_EXTENDED_FRAME_BOUNDS</c>), scaled
/// down and encoded as JPEG. Minimized windows and blank results (a window that couldn't render) give nothing.
/// </summary>
internal sealed class PrintWindowCapturer : IWindowCapturer
{
    private const uint PW_RENDERFULLCONTENT = 0x2;
    private const int MinSize = 48, JpegQuality = 80;

    public byte[]? Capture(long handle, int maxWidth)
    {
        var hwnd = new IntPtr(handle);
        if (!Native.IsWindow(hwnd) || Native.IsIconic(hwnd) || !Native.GetWindowRect(hwnd, out var window)) return null;
        int width = window.Right - window.Left, height = window.Bottom - window.Top;
        if (width < MinSize || height < MinSize || width > 16384 || height > 16384) return null;

        var screen = GetDC(IntPtr.Zero);
        var dc = CreateCompatibleDC(screen);
        var info = new BITMAPINFOHEADER { biSize = Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        var bitmap = CreateDIBSection(dc, ref info, 0, out var bits, IntPtr.Zero, 0);
        try
        {
            if (bitmap == IntPtr.Zero) return null;
            var old = SelectObject(dc, bitmap);
            bool printed = PrintWindow(hwnd, dc, PW_RENDERFULLCONTENT);
            SelectObject(dc, old);
            if (!printed) return null;

            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            if (IsBlank(pixels)) return null;
            for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255; // GDI leaves alpha undefined
            var crop = VisibleFrame(hwnd, window, width, height);
            return Encode(pixels, width, height, crop, maxWidth);
        }
        finally
        {
            if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    /// <summary>All sampled pixels alike: nothing was drawn.</summary>
    internal static bool IsBlank(byte[] bgra)
    {
        if (bgra.Length < 4) return true;
        int step = Math.Max(4, bgra.Length / 4 / 400 * 4);
        for (int i = step; i + 2 < bgra.Length; i += step)
            if (bgra[i] != bgra[0] || bgra[i + 1] != bgra[1] || bgra[i + 2] != bgra[2]) return false;
        return true;
    }

    /// <summary>The window's visible frame inside its rectangle (without the invisible resize borders).</summary>
    private static System.Windows.Int32Rect VisibleFrame(IntPtr hwnd, Native.RECT window, int width, int height)
    {
        if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var frame, Marshal.SizeOf<Native.RECT>()) == 0)
        {
            int left = frame.Left - window.Left, top = frame.Top - window.Top;
            int w = frame.Right - frame.Left, h = frame.Bottom - frame.Top;
            if (left >= 0 && top >= 0 && w > 0 && h > 0 && left + w <= width && top + h <= height) return new(left, top, w, h);
        }
        return new(0, 0, width, height);
    }

    internal static byte[] Encode(byte[] bgra, int width, int height, System.Windows.Int32Rect crop, int maxWidth)
    {
        BitmapSource source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, bgra, width * 4);
        if (crop.Width != width || crop.Height != height) source = new CroppedBitmap(source, crop);
        if (source.PixelWidth > maxWidth)
        {
            double scale = (double)maxWidth / source.PixelWidth;
            source = new TransformedBitmap(source, new ScaleTransform(scale, scale));
        }
        var encoder = new JpegBitmapEncoder { QualityLevel = JpegQuality };
        encoder.Frames.Add(BitmapFrame.Create(new FormatConvertedBitmap(source, PixelFormats.Bgr24, null, 0)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Native.RECT value, int size);
}
