using System.Runtime.InteropServices;
using YamlDotNet.RepresentationModel;

namespace GlazeLauncher;

/// <summary>One strip of the ring: <see cref="Source"/> is the part of the ring it shows (ring coordinates, 0,0 at the
/// ring's top-left), <see cref="Screen"/> where that part goes (screen pixels). Same size.</summary>
internal readonly record struct RingPiece(PixelRect Source, PixelRect Screen);

/// <summary>
/// Where the focus border goes: a ring <see cref="Thickness"/> pixels wide around the window's frame, its inner corners
/// rounded by <see cref="Radius"/> and its outer corners by <c>Radius + Thickness</c>. Drawn as four strips (top and
/// bottom hold the corners; the sides are straight), each cut to the monitor; a null strip is hidden.
/// </summary>
internal sealed record FocusBorderLayout(PixelRect Outer, int Thickness, int Radius, RingPiece?[] Pieces)
{
    public const int Top = 0, Bottom = 1, Left = 2, Right = 3;

    /// <summary>
    /// The ring around <paramref name="frame"/> (the window's visible bounds), cut to its <paramref name="monitor"/> so
    /// it never shows on the monitor next door. None for a window that fills its monitor (fullscreen) or is maximized:
    /// there is no gap around it to draw in.
    /// </summary>
    public static FocusBorderLayout? For(PixelRect frame, PixelRect monitor, int thickness, int radius, bool maximized)
    {
        if (maximized || thickness <= 0 || frame.Width <= 0 || frame.Height <= 0) return null;
        if (frame.Left <= monitor.Left && frame.Top <= monitor.Top && frame.Right >= monitor.Right && frame.Bottom >= monitor.Bottom)
            return null;
        var outer = new PixelRect(frame.Left - thickness, frame.Top - thickness, frame.Right + thickness, frame.Bottom + thickness);
        int w = outer.Width, h = outer.Height;
        // The window's corner can't be rounder than half its shorter side.
        radius = Math.Clamp(radius, 0, Math.Min(frame.Width, frame.Height) / 2);
        // Top and bottom strips are tall enough to hold the corner arcs; the sides fill what's between.
        int band = Math.Min(thickness + radius, h / 2);
        var sources = new[]
        {
            new PixelRect(0, 0, w, band),
            new PixelRect(0, h - band, w, h),
            new PixelRect(0, band, thickness, h - band),
            new PixelRect(w - thickness, band, w, h - band),
        };
        var pieces = new RingPiece?[4];
        bool any = false;
        for (int i = 0; i < 4; i++)
        {
            var s = sources[i];
            var screen = Clip(new PixelRect(outer.Left + s.Left, outer.Top + s.Top, outer.Left + s.Right, outer.Top + s.Bottom), monitor);
            if (screen.Width <= 0 || screen.Height <= 0) continue;
            pieces[i] = new RingPiece(
                new PixelRect(screen.Left - outer.Left, screen.Top - outer.Top, screen.Right - outer.Left, screen.Bottom - outer.Top), screen);
            any = true;
        }
        return any ? new FocusBorderLayout(outer, thickness, radius, pieces) : null;
    }

    private static PixelRect Clip(PixelRect r, PixelRect to) => new(
        Math.Max(r.Left, to.Left), Math.Max(r.Top, to.Top), Math.Min(r.Right, to.Right), Math.Min(r.Bottom, to.Bottom));

    /// <summary>Pixels for <paramref name="dip"/> at <paramref name="dpi"/> (0 counts as 96).</summary>
    public static int Scale(int dip, uint dpi) => (int)Math.Round(dip * (dpi == 0 ? 96 : dpi) / 96.0, MidpointRounding.AwayFromZero);

    /// <summary>The border's width in pixels for a monitor at <paramref name="dpi"/> (at least 1).</summary>
    public static int ThicknessFor(int widthDip, uint dpi) => Math.Max(1, Scale(widthDip, dpi));

    /// <summary>
    /// The pixels of one strip: premultiplied BGRA (as a 32-bit DIB wants), row by row from the top. Each pixel's alpha is
    /// how much of it the ring covers, from the signed distance to the outer and inner rounded rectangles at the pixel's
    /// centre, so the curves are anti-aliased. <paramref name="argb"/> is <c>0xAARRGGBB</c>.
    /// </summary>
    public uint[] Paint(PixelRect source, uint argb)
    {
        int w = source.Width, h = source.Height;
        var pixels = new uint[Math.Max(0, w * h)];
        double ringW = Outer.Width, ringH = Outer.Height, t = Thickness;
        double rOuter = Radius == 0 ? 0 : Radius + t;
        double a = (argb >> 24) / 255.0, r = (argb >> 16) & 0xFF, g = (argb >> 8) & 0xFF, b = argb & 0xFF;
        for (int y = 0; y < h; y++)
        {
            double py = source.Top + y + 0.5;
            for (int x = 0; x < w; x++)
            {
                double px = source.Left + x + 0.5;
                double inOuter = Coverage(px, py, 0, 0, ringW, ringH, rOuter);
                if (inOuter <= 0) continue;
                double inInner = Coverage(px, py, t, t, ringW - t, ringH - t, Radius);
                double cover = inOuter * (1 - inInner) * a;
                if (cover <= 0) continue;
                uint alpha = (uint)Math.Round(cover * 255);
                pixels[y * w + x] = (alpha << 24) | ((uint)Math.Round(r * cover) << 16) | ((uint)Math.Round(g * cover) << 8) | (uint)Math.Round(b * cover);
            }
        }
        return pixels;
    }

    /// <summary>How much of the pixel centred at (px, py) lies inside the rounded rectangle (0–1, a one-pixel ramp).</summary>
    private static double Coverage(double px, double py, double left, double top, double right, double bottom, double radius)
    {
        double cx = (left + right) / 2, cy = (top + bottom) / 2;
        double hx = (right - left) / 2 - radius, hy = (bottom - top) / 2 - radius;
        double qx = Math.Abs(px - cx) - hx, qy = Math.Abs(py - cy) - hy;
        double outside = Math.Sqrt(Math.Max(qx, 0) * Math.Max(qx, 0) + Math.Max(qy, 0) * Math.Max(qy, 0));
        double distance = outside + Math.Min(Math.Max(qx, qy), 0) - radius;
        return Math.Clamp(0.5 - distance, 0, 1);
    }
}

/// <summary>
/// The focused-window border for Windows 10, where GlazeWM's own border (DWM's border colour, Windows 11 only) does
/// nothing. A ring of four click-through layered strips with per-pixel alpha (anti-aliased rounded corners) sits right
/// below the focused window in the Z-order, so it shows in the gap around the window and anything above the window still
/// covers it. GlazeWM's focus events say which window (<see cref="Track"/>); a WinEvent hook on that window's process
/// follows moves, resizes, minimizing, cloaking (workspace switches) and closing, all pushed by Windows, never polled.
/// A strip is redrawn only when its size, the width, the corners or the colour change; a move just moves it. No border
/// for a maximized or fullscreen window, or while GlazeWM focuses no window. UI thread only.
/// </summary>
internal sealed class FocusBorder : IDisposable
{
    private const string ClassName = "GlazeLauncher.FocusBorder";

    private readonly WndProcDelegate _wndProc;
    private readonly WinEventDelegate _winEvent;
    private readonly Strip[] _strips = new Strip[4];
    private readonly List<IntPtr> _hooks = [];
    private IntPtr _target;
    private uint _targetProcess;
    private bool _enabled;
    private int _widthDip = FocusBorderSettings.DefaultWidth, _radiusDip = FocusBorderSettings.DefaultRadius;
    private uint _argb = FocusBorderSettings.DefaultColor;

    public FocusBorder()
    {
        _wndProc = WndProc;
        _winEvent = OnWinEvent;
        var instance = GetModuleHandle(null);
        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = instance,
            lpszClassName = ClassName,
        };
        RegisterClassEx(ref wc); // fails harmlessly if a previous FocusBorder in this process registered it
        for (int i = 0; i < _strips.Length; i++)
        {
            var hwnd = CreateWindowEx(WS_EX_LAYERED | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                ClassName, "GlazeLauncher focus border", WS_POPUP, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
            if (hwnd == IntPtr.Zero)
            {
                Log.Error($"focus border: could not create its window (error {Marshal.GetLastWin32Error()})");
                continue;
            }
            // No fade when it shows or moves, and no DWM rounding or border of its own on Windows 11.
            int on = 1;
            DwmSetWindowAttribute(hwnd, DWMWA_TRANSITIONS_FORCEDISABLED, ref on, sizeof(int));
            Native.SquareWindow(hwnd);
            _strips[i] = new Strip(hwnd);
        }
    }

    /// <summary>The strips' windows (the log and checks).</summary>
    public IEnumerable<IntPtr> Handles => _strips.Where(s => s is not null).Select(s => s.Hwnd);

    /// <summary>Turns the border on or off and sets its colour (<c>0xAARRGGBB</c>), width and corner radius in DIPs.</summary>
    public void Configure(bool enabled, uint argb, int widthDip, int radiusDip)
    {
        bool changed = enabled != _enabled || widthDip != _widthDip || radiusDip != _radiusDip || argb != _argb;
        _enabled = enabled;
        _widthDip = widthDip;
        _radiusDip = radiusDip;
        _argb = argb;
        if (!enabled) Track(IntPtr.Zero);
        else if (changed) Update();
    }

    /// <summary>The window GlazeWM now focuses; zero when it focuses none (an empty workspace) or isn't running.</summary>
    public void Track(IntPtr target)
    {
        if (!_enabled) target = IntPtr.Zero;
        if (target != _target)
        {
            _target = target;
            Rehook();
        }
        // Also for the same window: focusing it raised it, and the ring has to go right below it again.
        Update();
    }

    private void Rehook()
    {
        uint process = 0;
        if (_target != IntPtr.Zero) Native.GetWindowThreadProcessId(_target, out process);
        if (process == _targetProcess && _hooks.Count > 0) return;
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        _targetProcess = process;
        if (process == 0) return;
        // Only this process's events, out of context (delivered to this thread's message loop).
        foreach (var (min, max) in new[]
        {
            (EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE),
            (EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE),
            (EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),
            (EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
        })
        {
            var hook = SetWinEventHook(min, max, IntPtr.Zero, _winEvent, process, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            if (hook != IntPtr.Zero) _hooks.Add(hook);
        }
    }

    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd != _target || idObject != OBJID_WINDOW || idChild != 0) return;
        try
        {
            if (evt == EVENT_OBJECT_DESTROY) { _target = IntPtr.Zero; Hide(); return; }
            Update();
        }
        catch (Exception e) { Log.Error("focus border", e); }
    }

    /// <summary>Puts the ring around the target, or hides it when there's nothing to draw.</summary>
    private void Update()
    {
        var layout = _enabled && _target != IntPtr.Zero ? LayoutFor(_target, _widthDip, _radiusDip) : null;
        if (layout is null) { Hide(); return; }
        for (int i = 0; i < _strips.Length; i++)
        {
            var strip = _strips[i];
            if (strip is null) continue;
            if (layout.Pieces[i] is { } piece) strip.Show(layout, piece, _argb, _target);
            else strip.Hide();
        }
    }

    private static FocusBorderLayout? LayoutFor(IntPtr target, int widthDip, int radiusDip)
    {
        if (!Native.IsWindow(target) || !Native.IsWindowVisible(target) || Native.IsIconic(target) || Native.IsCloaked(target))
            return null;
        // The visible frame: GetWindowRect would include Windows 10's invisible resize borders (7 px a side at 100 %).
        if (DwmGetWindowAttribute(target, DWMWA_EXTENDED_FRAME_BOUNDS, out Native.RECT frame, Marshal.SizeOf<Native.RECT>()) != 0
            && !Native.GetWindowRect(target, out frame))
            return null;
        var monitor = Native.MonitorFromWindow(target, Native.MONITOR_DEFAULTTONEAREST);
        var info = new Native.MONITORINFO { cbSize = Marshal.SizeOf<Native.MONITORINFO>() };
        if (!Native.GetMonitorInfo(monitor, ref info)) return null;
        // The monitor's DPI, not the window's: a DPI-unaware app reports 96 wherever it is.
        uint dpi = GetDpiForMonitor(monitor, 0 /* MDT_EFFECTIVE_DPI */, out uint x, out _) == 0 ? x : 96;
        return FocusBorderLayout.For(
            new PixelRect(frame.Left, frame.Top, frame.Right, frame.Bottom),
            new PixelRect(info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            FocusBorderLayout.ThicknessFor(widthDip, dpi), FocusBorderLayout.Scale(radiusDip, dpi), IsZoomed(target));
    }

    private void Hide()
    {
        foreach (var strip in _strips) strip?.Hide();
    }

    private static IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam) => msg switch
    {
        WM_NCHITTEST => HTTRANSPARENT,
        WM_MOUSEACTIVATE => MA_NOACTIVATE,
        _ => DefWindowProc(hwnd, msg, wParam, lParam),
    };

    public void Dispose()
    {
        foreach (var hook in _hooks) UnhookWinEvent(hook);
        _hooks.Clear();
        foreach (var strip in _strips) strip?.Dispose();
    }

    /// <summary>One strip window and the bitmap it shows (kept in a memory DC, so a move doesn't redraw).</summary>
    private sealed class Strip(IntPtr hwnd) : IDisposable
    {
        public IntPtr Hwnd { get; } = hwnd;
        private IntPtr _dc, _bitmap, _oldBitmap;
        private (int W, int H, PixelRect Source, int RingW, int RingH, int Thickness, int Radius, uint Argb) _painted;
        private bool _shown;

        public void Show(FocusBorderLayout layout, RingPiece piece, uint argb, IntPtr target)
        {
            var key = (piece.Source.Width, piece.Source.Height, piece.Source, layout.Outer.Width, layout.Outer.Height,
                layout.Thickness, layout.Radius, argb);
            if (_dc == IntPtr.Zero || key != _painted)
            {
                if (!Paint(layout, piece, argb)) return;
                _painted = key;
            }
            var size = new SIZE { cx = piece.Screen.Width, cy = piece.Screen.Height };
            var at = new Native.POINT { X = piece.Screen.Left, Y = piece.Screen.Top };
            var from = new Native.POINT();
            var blend = new BLENDFUNCTION { BlendOp = 0 /* AC_SRC_OVER */, SourceConstantAlpha = 255, AlphaFormat = 1 /* AC_SRC_ALPHA */ };
            UpdateLayeredWindow(Hwnd, IntPtr.Zero, ref at, ref size, _dc, ref from, 0, ref blend, ULW_ALPHA);
            // Right below the target (hWndInsertAfter = target): above whatever was under it, under whatever covers it.
            SetWindowPos(Hwnd, target, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE | SWP_NOOWNERZORDER | SWP_SHOWWINDOW);
            _shown = true;
        }

        private bool Paint(FocusBorderLayout layout, RingPiece piece, uint argb)
        {
            int w = piece.Source.Width, h = piece.Source.Height;
            Release();
            var screen = GetDC(IntPtr.Zero);
            _dc = CreateCompatibleDC(screen);
            ReleaseDC(IntPtr.Zero, screen);
            var info = new BITMAPINFOHEADER
            {
                biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(), biWidth = w, biHeight = -h, // top-down
                biPlanes = 1, biBitCount = 32,
            };
            _bitmap = CreateDIBSection(_dc, ref info, 0 /* DIB_RGB_COLORS */, out var bits, IntPtr.Zero, 0);
            if (_bitmap == IntPtr.Zero || bits == IntPtr.Zero) { Release(); return false; }
            _oldBitmap = SelectObject(_dc, _bitmap);
            var pixels = layout.Paint(piece.Source, argb);
            Marshal.Copy((int[])(object)pixels, 0, bits, pixels.Length);
            return true;
        }

        public void Hide()
        {
            if (!_shown) return;
            Native.ShowWindow(Hwnd, 0 /* SW_HIDE */);
            _shown = false;
        }

        private void Release()
        {
            if (_dc != IntPtr.Zero && _oldBitmap != IntPtr.Zero) SelectObject(_dc, _oldBitmap);
            if (_bitmap != IntPtr.Zero) Native.DeleteObject(_bitmap);
            if (_dc != IntPtr.Zero) DeleteDC(_dc);
            _dc = _bitmap = _oldBitmap = IntPtr.Zero;
            _painted = default;
        }

        public void Dispose()
        {
            Release();
            DestroyWindow(Hwnd);
        }
    }

    // ---- GlazeWM's border colour -------------------------------------------------

    /// <summary>
    /// <c>window_effects.focused_window.border.color</c> from GlazeWM's config, so the border looks like GlazeWM's own
    /// on Windows 11; null when the file or the key isn't there.
    /// </summary>
    public static string? GlazeBorderColor(string configPath)
    {
        try
        {
            if (!File.Exists(configPath)) return null;
            var yaml = new YamlStream();
            using (var reader = new StreamReader(configPath)) yaml.Load(reader);
            if (yaml.Documents.Count == 0) return null;
            YamlNode node = yaml.Documents[0].RootNode;
            foreach (var key in new[] { "window_effects", "focused_window", "border", "color" })
            {
                if (node is not YamlMappingNode map || !map.Children.TryGetValue(new YamlScalarNode(key), out var child)) return null;
                node = child;
            }
            return (node as YamlScalarNode)?.Value;
        }
        catch (Exception e)
        {
            Log.Info($"focus border: could not read GlazeWM's border colour: {e.Message}");
            return null;
        }
    }

    // ---- Win32 ------------------------------------------------------------------

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    private delegate void WinEventDelegate(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);

    private const uint WS_POPUP = 0x80000000;
    private const uint WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint ULW_ALPHA = 0x2;
    private const int DWMWA_TRANSITIONS_FORCEDISABLED = 3, DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_NOOWNERZORDER = 0x200;
    private const uint WM_NCHITTEST = 0x84, WM_MOUSEACTIVATE = 0x21;
    private static readonly IntPtr HTTRANSPARENT = -1, MA_NOACTIVATE = 3;
    private const uint EVENT_SYSTEM_MINIMIZESTART = 0x16, EVENT_SYSTEM_MINIMIZEEND = 0x17;
    private const uint EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_HIDE = 0x8003, EVENT_OBJECT_LOCATIONCHANGE = 0x800B;
    private const uint EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    private const uint WINEVENT_OUTOFCONTEXT = 0, WINEVENT_SKIPOWNPROCESS = 2;
    private const int OBJID_WINDOW = 0;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
    {
        public uint cbSize, style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public uint biCompression, biSizeImage;
        public int biXPelsPerMeter, biYPelsPerMeter;
        public uint biClrUsed, biClrImportant;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "RegisterClassExW")] private static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateWindowExW")]
    private static extern IntPtr CreateWindowEx(uint exStyle, string className, string title, uint style, int x, int y, int w, int h,
        IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "DefWindowProcW")] private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")]
    private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr dst, ref Native.POINT at, ref SIZE size, IntPtr src,
        ref Native.POINT from, uint key, ref BLENDFUNCTION blend, uint flags);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref BITMAPINFOHEADER info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Native.RECT value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
    [DllImport("user32.dll")]
    private static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventDelegate callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
}
