using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;

namespace GlazeLauncher;

/// <summary>
/// The live preview of the selected window beside the launcher, like Alt+Tab's: a DWM thumbnail (composited by DWM on
/// the GPU; no screenshots, no polling) in a small frame with the window's title. Windows on other workspaces work too:
/// GlazeWM hides them by DWM cloaking, and DWM still has their content. An opaque window (DWM draws thumbnails into an
/// HWND's client area), owned by the launcher, topmost, never activated and click-through, so the launcher keeps focus.
/// Created once and reused; at most one thumbnail is registered, and only while shown.
/// </summary>
internal sealed class PreviewWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_NCHITTEST = 0x0084, HTTRANSPARENT = -1, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;

    private readonly TextBlock _title, _detail;
    private IntPtr _hwnd, _thumb;
    private PreviewTarget? _target;
    private Native.RECT _source;

    public PreviewWindow(Window owner)
    {
        Title = "GlazeLauncher preview";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SizeToContent = SizeToContent.Manual;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Background = Brush("BgBrush");
        Owner = owner;

        _title = new TextBlock
        {
            Foreground = Brush("TextBrush"), FontSize = 13, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _detail = new TextBlock { Foreground = Brush("MutedBrush"), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new(0, 2, 0, 0) };
        if (TryFindResource("UiFont") is FontFamily font) _title.FontFamily = _detail.FontFamily = font;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

        var caption = new StackPanel
        {
            Margin = new(PreviewFit.Pad + 2, 6, PreviewFit.Pad + 2, 0),
            Height = PreviewFit.CaptionHeight - 6,
            VerticalAlignment = VerticalAlignment.Top,
            Children = { _title, _detail },
        };
        // The thumbnail's backdrop: shows around a window whose shape doesn't fill the frame.
        var backdrop = new Rectangle { Fill = Brush("FaceBrush"), Margin = new(PreviewFit.Pad, PreviewFit.CaptionHeight, PreviewFit.Pad, PreviewFit.Pad) };
        var accent = new Rectangle
        {
            Width = 40, Height = 2, Margin = new(18, 0, 0, 0), Fill = Brush("AccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        Content = new Grid
        {
            Children =
            {
                new ChamferBorder { Cut = MainWindow.FrameCut, BorderBrush = Brush("EdgeStrongBrush") },
                accent, caption, backdrop,
            },
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
            Native.SquareWindow(_hwnd);
            HwndSource.FromHwnd(_hwnd)!.AddHook(Hook);
        };
    }

    /// <summary>What the preview shows now; null while hidden.</summary>
    public PreviewTarget? Shown => IsVisible && _thumb != IntPtr.Zero ? _target : null;

    private Brush Brush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Shows <paramref name="target"/> beside the launcher; false (and hidden) when it can't: the window is gone,
    /// DWM refused it, or there's no room on the screen.</summary>
    public bool ShowFor(PreviewTarget target, IntPtr launcher, PreviewSettings settings)
    {
        var hwnd = new IntPtr(target.Handle);
        if (!Native.IsWindow(hwnd) || IsOwnWindow(hwnd)) { HidePreview(); return false; }
        if (_hwnd == IntPtr.Zero) new WindowInteropHelper(this).EnsureHandle();

        // The new thumbnail first, then the old one goes: no blank frame between two windows.
        int hr = DwmRegisterThumbnail(_hwnd, hwnd, out var thumb);
        if (hr != 0 || thumb == IntPtr.Zero)
        {
            Log.Info($"preview: DWM refused window 0x{target.Handle:X} (0x{hr:X8})");
            HidePreview();
            return false;
        }
        var source = SourceRect(hwnd, thumb);
        if (source.Right - source.Left < MinSourceSize || source.Bottom - source.Top < MinSourceSize)
        {
            DwmUnregisterThumbnail(thumb);
            HidePreview();
            return false;
        }

        var previous = _thumb;
        _thumb = thumb;
        _target = target;
        _source = source;
        if (!Place(launcher, settings))
        {
            if (previous != IntPtr.Zero) DwmUnregisterThumbnail(previous);
            HidePreview();
            return false;
        }
        if (previous != IntPtr.Zero) DwmUnregisterThumbnail(previous);

        var title = Native.WindowText(hwnd);
        _title.Text = string.IsNullOrWhiteSpace(title) ? "Untitled window" : title;
        var exe = Native.GetProcessIdentity(hwnd).ExePath;
        var process = exe is null ? "" : System.IO.Path.GetFileNameWithoutExtension(exe);
        _detail.Text = string.Join(" · ", new[] { process, target.Note ?? "" }.Where(part => part.Length > 0));
        if (!IsVisible) Show();
        return true;
    }

    /// <summary>Places the shown preview again (the launcher moved or changed height); false when it no longer fits.</summary>
    public bool Place(IntPtr launcher, PreviewSettings settings)
    {
        if (_thumb == IntPtr.Zero || !Native.GetWindowRect(launcher, out var rect)) return false;
        var launcherRect = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        var work = Native.WorkArea(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        if (work.Width <= 0) return false;
        uint dpi = Native.GetDpiForWindow(launcher);
        double scale = (dpi == 0 ? 96 : dpi) / 96.0;
        int sourceWidth = _source.Right - _source.Left, sourceHeight = _source.Bottom - _source.Top;
        if (PreviewFit.For(launcherRect, work, scale, sourceWidth, sourceHeight, settings.Width, settings.Position) is not { } fit)
            return false;

        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, fit.X, fit.Y, fit.Width, fit.Height, Native.SWP_NOACTIVATE);
        Native.SetChamferRegion(_hwnd, fit.Width, fit.Height, (int)Math.Round(MainWindow.FrameCut * scale));

        // The window's shape inside the thumbnail area, centred.
        double s = Math.Min((double)fit.ThumbWidth / sourceWidth, (double)fit.ThumbHeight / sourceHeight);
        int w = Math.Max(1, (int)Math.Round(sourceWidth * s)), h = Math.Max(1, (int)Math.Round(sourceHeight * s));
        int left = fit.ThumbLeft + (fit.ThumbWidth - w) / 2, top = fit.ThumbTop + (fit.ThumbHeight - h) / 2;
        var props = new DWM_THUMBNAIL_PROPERTIES
        {
            dwFlags = DWM_TNP_RECTDESTINATION | DWM_TNP_RECTSOURCE | DWM_TNP_OPACITY | DWM_TNP_VISIBLE | DWM_TNP_SOURCECLIENTAREAONLY,
            rcDestination = new Native.RECT { Left = left, Top = top, Right = left + w, Bottom = top + h },
            rcSource = _source,
            opacity = 255,
            fVisible = true,
            fSourceClientAreaOnly = false,
        };
        int hr = DwmUpdateThumbnailProperties(_thumb, ref props);
        if (hr != 0) Log.Info($"preview: updating the thumbnail failed (0x{hr:X8})");
        return hr == 0;
    }

    public void HidePreview()
    {
        if (_thumb != IntPtr.Zero)
        {
            DwmUnregisterThumbnail(_thumb);
            _thumb = IntPtr.Zero;
        }
        _target = null;
        if (IsVisible) Hide();
    }

    /// <summary>A window smaller than this (a minimized window's stub) shows nothing useful.</summary>
    private const int MinSourceSize = 48;

    /// <summary>The part of the source window to show, in its own pixels: its visible frame, without the invisible resize
    /// borders Windows 10 and 11 add around it; the whole window when that can't be read.</summary>
    private static Native.RECT SourceRect(IntPtr hwnd, IntPtr thumb)
    {
        DwmQueryThumbnailSourceSize(thumb, out var size);
        var whole = new Native.RECT { Right = size.X, Bottom = size.Y };
        // A minimized window's rectangles are its minimized stub's, while DWM still has its restored content.
        if (Native.IsIconic(hwnd)) return whole;
        if (!Native.GetWindowRect(hwnd, out var window)
            || DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var frame, Marshal.SizeOf<Native.RECT>()) != 0)
            return whole;
        var crop = new Native.RECT
        {
            Left = frame.Left - window.Left, Top = frame.Top - window.Top,
            Right = frame.Right - window.Left, Bottom = frame.Bottom - window.Top,
        };
        bool inside = crop.Left >= 0 && crop.Top >= 0 && crop.Right <= size.X && crop.Bottom <= size.Y
            && crop.Right - crop.Left > 0 && crop.Bottom - crop.Top > 0;
        return inside ? crop : whole;
    }

    private static bool IsOwnWindow(IntPtr hwnd)
    {
        Native.GetWindowThreadProcessId(hwnd, out uint pid);
        return pid == Environment.ProcessId;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_NCHITTEST) { handled = true; return new IntPtr(HTTRANSPARENT); }
        if (msg == WM_MOUSEACTIVATE) { handled = true; return new IntPtr(MA_NOACTIVATE); }
        return IntPtr.Zero;
    }

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWM_TNP_RECTDESTINATION = 0x1, DWM_TNP_RECTSOURCE = 0x2, DWM_TNP_OPACITY = 0x4, DWM_TNP_VISIBLE = 0x8,
        DWM_TNP_SOURCECLIENTAREAONLY = 0x10;

    [StructLayout(LayoutKind.Sequential)]
    private struct DWM_THUMBNAIL_PROPERTIES
    {
        public int dwFlags;
        public Native.RECT rcDestination, rcSource;
        public byte opacity;
        [MarshalAs(UnmanagedType.Bool)] public bool fVisible;
        [MarshalAs(UnmanagedType.Bool)] public bool fSourceClientAreaOnly;
    }

    [DllImport("dwmapi.dll")] private static extern int DwmRegisterThumbnail(IntPtr destination, IntPtr source, out IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmUnregisterThumbnail(IntPtr thumbnail);
    [DllImport("dwmapi.dll")] private static extern int DwmQueryThumbnailSourceSize(IntPtr thumbnail, out Native.POINT size);
    [DllImport("dwmapi.dll")] private static extern int DwmUpdateThumbnailProperties(IntPtr thumbnail, ref DWM_THUMBNAIL_PROPERTIES properties);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out Native.RECT value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, int index, IntPtr value);
}
