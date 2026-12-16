using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace GlazeLauncher;

/// <summary>
/// The live preview of the selected window beside the launcher, like Alt+Tab's: a DWM thumbnail (composited by DWM on
/// the GPU; no screenshots, no polling) in a small frame with the window's title. Windows on other workspaces work too:
/// GlazeWM hides them by DWM cloaking, and DWM still has their content. An opaque window (DWM draws thumbnails into an
/// HWND's client area), owned by the launcher, topmost and never activated, so the launcher keeps focus: click-through
/// for a window or a picture; a clipboard entry's content takes the mouse (select its text, scroll, click an image) but
/// still never activates (<c>MA_NOACTIVATE</c>). Created once and reused; at most one thumbnail is registered, and only
/// while shown.
/// </summary>
internal sealed class PreviewWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_NCHITTEST = 0x0084, HTTRANSPARENT = -1, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;

    private readonly TextBlock _title, _detail;
    private readonly Border _body;
    private readonly Image _picture;
    private IntPtr _hwnd, _thumb;
    private IPreviewSubject? _shown;
    private Native.RECT _source;
    /// <summary>Showing content (<see cref="ShowContent"/>) rather than a window's thumbnail.</summary>
    private bool _contentMode;
    private (int Width, int Height) _contentShape;
    /// <summary>Clicks pass through (a window's thumbnail, a picture); off while content is shown, so its text can be
    /// selected and scrolled. The preview never takes activation either way.</summary>
    private bool _clickThrough = true;
    private PreviewTextView? _textView;

    /// <summary>Text was selected in the content (or the selection cleared).</summary>
    public event Action? SelectionChanged;
    /// <summary>The clipboard image in the preview was clicked.</summary>
    public event Action<ClipboardPreviewTarget>? ImageClicked;

    /// <summary>The preview's window handle (zero until it's first shown).</summary>
    public IntPtr Handle => _hwnd;

    public PreviewWindow(Window owner)
    {
        Title = "GlazeLauncher preview";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = true;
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
        // A plugin's picture of its item (a background tab's screenshot) in place of the window's thumbnail.
        _picture = new Image
        {
            Stretch = Stretch.Uniform, Visibility = Visibility.Collapsed,
            Margin = new(PreviewFit.Pad, PreviewFit.CaptionHeight, PreviewFit.Pad, PreviewFit.Pad),
        };
        RenderOptions.SetBitmapScalingMode(_picture, BitmapScalingMode.HighQuality);
        var accent = new Rectangle
        {
            Width = 40, Height = 2, Margin = new(18, 0, 0, 0), Fill = Brush("AccentBrush"),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
        };
        // Content (a clipboard entry) where the thumbnail goes: its text selectable and scrolled with the mouse.
        _body = new Border
        {
            Margin = new(PreviewFit.Pad, PreviewFit.CaptionHeight, PreviewFit.Pad, PreviewFit.Pad),
            ClipToBounds = true, Visibility = Visibility.Collapsed,
        };
        Content = new Grid
        {
            Children =
            {
                new ChamferBorder { Cut = MainWindow.FrameCut, BorderBrush = Brush("EdgeStrongBrush") },
                accent, caption, backdrop, _body, _picture,
            },
        };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
            Native.SquareWindow(_hwnd);
            HwndSource.FromHwnd(_hwnd)!.AddHook(Hook);
        };
    }

    /// <summary>What the preview shows now; null while hidden.</summary>
    public IPreviewSubject? Shown => IsVisible ? _shown : null;

    /// <summary>A picture is shown (not a window's thumbnail or content).</summary>
    public bool PictureShown => _picture.Visibility == Visibility.Visible;

    /// <summary>Clicks pass through the window (<paramref name="on"/>) or reach its content.</summary>
    private void SetClickThrough(bool on)
    {
        if (_clickThrough == on || _hwnd == IntPtr.Zero) { _clickThrough = on; return; }
        _clickThrough = on;
        long ex = Native.GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
        ex = on ? ex | WS_EX_TRANSPARENT : ex & ~WS_EX_TRANSPARENT;
        Native.SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex));
    }

    /// <summary>The text selected in <paramref name="entryId"/>'s preview, or null (another entry, or nothing selected).</summary>
    public string? SelectedText(long entryId) =>
        IsVisible && _contentMode && _shown is ClipboardPreviewTarget target && target.Entry.Id == entryId ? _textView?.SelectedText : null;

    /// <summary>The text selected in whatever clipboard entry is shown, or null.</summary>
    public string? Selection => _shown is ClipboardPreviewTarget target ? SelectedText(target.Entry.Id) : null;

    /// <summary>Highlights <paramref name="terms"/> in the shown text (the query changed while the same entry stayed).</summary>
    public void Highlight(SearchTerms terms) => _textView?.Highlight(terms);

    private void DropText()
    {
        bool had = _textView?.SelectedText is not null;
        if (_textView is not null) _textView.SelectionMade -= OnSelectionMade;
        _textView = null;
        if (had) SelectionChanged?.Invoke();
    }

    private void OnSelectionMade() => SelectionChanged?.Invoke();

    private Brush Brush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Shows a plugin's picture of <paramref name="target"/>'s item in place of the window; false (and hidden) when
    /// there's no room on the screen.</summary>
    public bool ShowPicture(PreviewTarget target, ImageSource picture, string detail, IntPtr launcher, PreviewSettings settings)
    {
        if (_hwnd == IntPtr.Zero) new WindowInteropHelper(this).EnsureHandle();
        var size = picture is BitmapSource bitmap ? (bitmap.PixelWidth, bitmap.PixelHeight) : ((int)picture.Width, (int)picture.Height);
        var previous = _thumb;
        _thumb = IntPtr.Zero;
        _shown = target;
        _contentMode = false;
        DropText();
        SetClickThrough(true);
        _body.Child = null;
        _body.Visibility = Visibility.Collapsed;
        _source = new Native.RECT { Right = size.Item1, Bottom = size.Item2 };
        _picture.Source = picture;
        _picture.Visibility = Visibility.Visible;
        bool placed = Place(launcher, settings);
        if (previous != IntPtr.Zero) DwmUnregisterThumbnail(previous);
        if (!placed) { HidePreview(); return false; }
        _title.Text = target.Picture?.Title ?? "";
        _detail.Text = detail;
        if (!IsVisible) Show();
        return true;
    }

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
        _shown = target;
        _source = source;
        _contentMode = false;
        HidePicture();
        if (!Place(launcher, settings))
        {
            if (previous != IntPtr.Zero) DwmUnregisterThumbnail(previous);
            HidePreview();
            return false;
        }
        if (previous != IntPtr.Zero) DwmUnregisterThumbnail(previous);
        DropText();
        SetClickThrough(true);
        _body.Visibility = Visibility.Collapsed;
        _body.Child = null;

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
        if ((!_contentMode && _thumb == IntPtr.Zero && !PictureShown) || !Native.GetWindowRect(launcher, out var rect)) return false;
        var launcherRect = new PixelRect(rect.Left, rect.Top, rect.Right, rect.Bottom);
        var work = Native.WorkArea(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        if (work.Width <= 0) return false;
        uint dpi = Native.GetDpiForWindow(launcher);
        double scale = (dpi == 0 ? 96 : dpi) / 96.0;
        var (sourceWidth, sourceHeight) = _contentMode ? _contentShape : (_source.Right - _source.Left, _source.Bottom - _source.Top);
        if (PreviewFit.For(launcherRect, work, scale, sourceWidth, sourceHeight, settings.Width, settings.Position) is not { } fit)
            return false;

        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, fit.X, fit.Y, fit.Width, fit.Height, Native.SWP_NOACTIVATE);
        Native.SetChamferRegion(_hwnd, fit.Width, fit.Height, (int)Math.Round(MainWindow.FrameCut * scale));
        // Content and pictures fill the same area through WPF layout.
        if (_contentMode || _thumb == IntPtr.Zero) return true;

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
        _shown = null;
        _contentMode = false;
        DropText();
        SetClickThrough(true);
        _body.Child = null;
        _body.Visibility = Visibility.Collapsed;
        HidePicture();
        if (IsVisible) Hide();
    }

    private void HidePicture()
    {
        _picture.Visibility = Visibility.Collapsed;
        _picture.Source = null;
    }

    /// <summary>Shows a clipboard entry's content beside the launcher in the same frame (no thumbnail), with
    /// <paramref name="terms"/> highlighted; false (and hidden) when there's no room.</summary>
    public bool ShowContent(IPreviewSubject subject, ClipboardPreviewContent content, IntPtr launcher, PreviewSettings settings,
        SearchTerms terms)
    {
        if (_hwnd == IntPtr.Zero) new WindowInteropHelper(this).EnsureHandle();
        if (_thumb != IntPtr.Zero)
        {
            DwmUnregisterThumbnail(_thumb);
            _thumb = IntPtr.Zero;
        }
        _contentMode = true;
        HidePicture();
        DropText();
        _shown = subject;
        double aspect = content.Image is null && content.Rtf is null
            ? ClipboardPreview.TextAspect(content.Text, content.Monospace, settings.Wrap) : content.Aspect;
        _contentShape = (1000, (int)Math.Round(1000 * aspect));
        if (!Place(launcher, settings)) { HidePreview(); return false; }
        _title.Text = content.Title;
        _detail.Text = content.Detail;
        _body.Child = ContentView(subject as ClipboardPreviewTarget, content, settings.Wrap, terms);
        _body.Visibility = Visibility.Visible;
        SetClickThrough(false);
        if (!IsVisible) Show();
        return true;
    }

    /// <summary>The content's view: a note, the image, the RTF page or the text, and a footer.</summary>
    private UIElement ContentView(ClipboardPreviewTarget? target, ClipboardPreviewContent content, bool wrap, SearchTerms terms)
    {
        var panel = new DockPanel { LastChildFill = true };
        if (content.Note is { } note) panel.Children.Add(Docked(Muted(note, new(8, 6, 8, 2)), Dock.Top));
        if (content.Footer is { } footer) panel.Children.Add(Docked(Muted(footer, new(8, 2, 8, 6)), Dock.Bottom));

        if (content.Image is { } image)
        {
            var picture = new Image { Source = image, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly };
            if (target is not null)
            {
                picture.Cursor = System.Windows.Input.Cursors.Hand;
                picture.ToolTip = "Show it large (Space or Ctrl+Enter)";
                AutomationProperties.SetName(picture, content.Title);
                picture.MouseLeftButtonUp += (_, e) =>
                {
                    e.Handled = true;
                    ImageClicked?.Invoke(target);
                };
            }
            panel.Children.Add(picture);
            return panel;
        }
        var view = content.Rtf is { } rtf ? PreviewTextView.ForRtf(rtf) : null;
        view ??= new PreviewTextView(content.Text, content.Monospace, wrap, TryFindResource("UiFont") as FontFamily);
        view.Highlight(terms);
        view.SelectionMade += OnSelectionMade;
        _textView = view;
        panel.Children.Add(view);
        return panel;
    }

    /// <summary>Decodes a plugin's picture (PNG or JPEG, checked by <see cref="PluginParser.ParsePreviewReply"/>) off the UI
    /// thread; null when it doesn't decode or is larger than <see cref="PreviewPicture.MaxSide"/> on a side.</summary>
    public static ImageSource? DecodePicture(byte[] bytes)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
                BitmapCacheOption.OnLoad);
            if (decoder is not (PngBitmapDecoder or JpegBitmapDecoder) || decoder.Frames.Count == 0) return null;
            var frame = decoder.Frames[0];
            if (frame.PixelWidth is < 1 or > PreviewPicture.MaxSide || frame.PixelHeight is < 1 or > PreviewPicture.MaxSide) return null;
            frame.Freeze();
            return frame;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException or OverflowException)
        {
            return null;
        }
    }

    private TextBlock Muted(string text, Thickness margin) => new()
    {
        Text = text, Foreground = Brush("MutedBrush"), FontSize = 11.5, Margin = margin, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private static UIElement Docked(UIElement element, Dock dock)
    {
        DockPanel.SetDock(element, dock);
        return element;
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
            || !Native.TryExtendedFrame(hwnd, out var frame))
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
        if (msg == WM_NCHITTEST && _clickThrough) { handled = true; return new IntPtr(HTTRANSPARENT); }
        // Never activated, even when clicked: the launcher keeps activation and the keyboard.
        if (msg == WM_MOUSEACTIVATE) { handled = true; return new IntPtr(MA_NOACTIVATE); }
        return IntPtr.Zero;
    }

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
}
