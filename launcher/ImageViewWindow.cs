using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlazeLauncher;

/// <summary>
/// A clipboard image shown large over the launcher's monitor (Space or Ctrl+Enter on an image row, or a click on the
/// preview's image): fit to the screen, a dim backdrop around it, and a caption with its size, the program it came from
/// and the zoom. Like the preview, it never takes activation (<c>WS_EX_NOACTIVATE</c>, <c>MA_NOACTIVATE</c>): the launcher
/// keeps the keyboard and hands keys to <see cref="HandleKey"/> while it's open. Wheel, + and − zoom (the wheel around
/// the pointer), 1 is actual size, 0 fits, arrows or a drag pan; Esc, Space, Ctrl+Enter or a click on the backdrop close
/// it. Created once and reused.
/// </summary>
internal sealed class ImageViewWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;
    private const double PanStep = 80;

    private readonly Canvas _canvas;
    private readonly Image _image;
    private readonly TextBlock _caption;
    private IntPtr _hwnd;
    private ImageZoom _zoom;
    private int _width, _height;
    private double _dpi = 1, _viewWidth, _viewHeight;
    private string _label = "";
    private Point? _press;
    private bool _onImage, _moved;
    private bool _motion;

    /// <summary>The view closed (a key, a click on the backdrop, or <see cref="Dismiss"/>).</summary>
    public event Action? Dismissed;

    public ImageViewWindow(Window owner)
    {
        Title = "GlazeLauncher image view";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        UseLayoutRounding = true;
        Background = new SolidColorBrush(Color.FromArgb(0xD0, 0x08, 0x0A, 0x0E));
        Owner = owner;

        _image = new Image { Stretch = Stretch.Fill, Cursor = Cursors.SizeAll };
        _canvas = new Canvas { ClipToBounds = true, Background = Brushes.Transparent, Children = { _image } };
        _caption = new TextBlock
        {
            Foreground = Brush("TextBrush"), FontSize = 12.5, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
        };
        if (TryFindResource("UiFont") is FontFamily font) _caption.FontFamily = font;
        var bar = new Border
        {
            Background = Brush("BgBrush"), BorderBrush = Brush("EdgeStrongBrush"), BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 6, 14, 6), Margin = new Thickness(0, 0, 0, 18),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
            Child = _caption, IsHitTestVisible = false,
        };
        Content = new Grid { Children = { _canvas, bar } };

        SourceInitialized += (_, _) =>
        {
            _hwnd = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(_hwnd, GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(_hwnd, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE));
            HwndSource.FromHwnd(_hwnd)!.AddHook(Hook);
        };
    }

    public IntPtr Handle => _hwnd;
    public bool IsOpen => _open;
    private bool _open;

    private Brush Brush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

    /// <summary>Shows <paramref name="image"/> over the work area of the monitor <paramref name="launcher"/> is on, fit to
    /// it. <paramref name="label"/>: what the caption and a screen reader say first ("1920×1080 px · Code").</summary>
    public void Open(ImageSource image, string label, IntPtr launcher, bool motion)
    {
        if (_hwnd == IntPtr.Zero) new WindowInteropHelper(this).EnsureHandle();
        if (!Native.GetWindowRect(launcher, out var rect)) return;
        var work = Native.WorkArea(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top);
        if (work.Width <= 0 || work.Height <= 0) return;
        (_width, _height) = image is BitmapSource bitmap ? (bitmap.PixelWidth, bitmap.PixelHeight) : ((int)image.Width, (int)image.Height);
        _image.Source = image;
        _label = label;
        _motion = motion;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, work.Left, work.Top, work.Width, work.Height, Native.SWP_NOACTIVATE);
        uint dpi = Native.GetDpiForWindow(_hwnd);
        _dpi = (dpi == 0 ? 96 : dpi) / 96.0;
        _viewWidth = work.Width / _dpi;
        _viewHeight = work.Height / _dpi;
        _zoom = ImageZoom.Fit(_width, _height, _viewWidth, _viewHeight, _dpi);
        AutomationProperties.SetName(this, "Image " + label);
        AutomationProperties.SetName(_image, "Image " + label);
        Apply();
        BeginAnimation(OpacityProperty, null);
        Opacity = 1;
        _open = true;
        if (!IsVisible) Show();
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, work.Left, work.Top, work.Width, work.Height, Native.SWP_NOACTIVATE);
        if (motion) BeginAnimation(OpacityProperty, Motion.To(1, new Duration(TimeSpan.FromMilliseconds(120)), true, from: 0));
    }

    /// <summary>What the zoom is now, for a screen reader ("fit to the screen, 42 %").</summary>
    public string ZoomText => Math.Abs(_zoom.Scale - ImageZoom.FitScale(_width, _height, _viewWidth, _viewHeight, _dpi)) < 1e-9
        ? $"fit to the screen, {_zoom.Percent(_dpi)} %" : $"{_zoom.Percent(_dpi)} %";

    /// <summary>A key while the view is open; the view takes every key (true when it changed the zoom).</summary>
    public bool HandleKey(Key key, ModifierKeys mods)
    {
        double cx = _viewWidth / 2, cy = _viewHeight / 2;
        switch (key)
        {
            case Key.Escape or Key.Space:
            case Key.Enter when mods.HasFlag(ModifierKeys.Control):
                Dismiss();
                return false;
            case Key.Add or Key.OemPlus:
                Set(_zoom.Zoom(1, cx, cy, _width, _height, _viewWidth, _viewHeight));
                return true;
            case Key.Subtract or Key.OemMinus:
                Set(_zoom.Zoom(-1, cx, cy, _width, _height, _viewWidth, _viewHeight));
                return true;
            case Key.D1 or Key.NumPad1:
                Set(_zoom.ZoomTo(ImageZoom.OneToOne(_dpi), cx, cy, _width, _height, _viewWidth, _viewHeight));
                return true;
            case Key.D0 or Key.NumPad0:
                Set(ImageZoom.Fit(_width, _height, _viewWidth, _viewHeight, _dpi));
                return true;
            case Key.Left: Set(_zoom.Pan(PanStep, 0, _width, _height, _viewWidth, _viewHeight)); return false;
            case Key.Right: Set(_zoom.Pan(-PanStep, 0, _width, _height, _viewWidth, _viewHeight)); return false;
            case Key.Up: Set(_zoom.Pan(0, PanStep, _width, _height, _viewWidth, _viewHeight)); return false;
            case Key.Down: Set(_zoom.Pan(0, -PanStep, _width, _height, _viewWidth, _viewHeight)); return false;
            default: return false;
        }
    }

    /// <summary>Closes the view (at once when the launcher hides).</summary>
    public void Dismiss(bool animate = true)
    {
        if (!_open) return;
        _open = false;
        _press = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        if (animate && _motion)
        {
            var fade = Motion.To(0, new Duration(TimeSpan.FromMilliseconds(90)), true);
            fade.Completed += (_, _) => { if (!_open) Finish(); };
            BeginAnimation(OpacityProperty, fade);
        }
        else Finish();
        Dismissed?.Invoke();
    }

    private void Finish()
    {
        BeginAnimation(OpacityProperty, null);
        Hide();
        _image.Source = null;
    }

    private void Set(ImageZoom zoom)
    {
        _zoom = zoom;
        Apply();
    }

    private void Apply()
    {
        _image.Width = _width * _zoom.Scale;
        _image.Height = _height * _zoom.Scale;
        Canvas.SetLeft(_image, _zoom.X);
        Canvas.SetTop(_image, _zoom.Y);
        // Smooth when shrinking; crisp pixels from 2× actual size up, for looking closely.
        RenderOptions.SetBitmapScalingMode(_image, _zoom.Scale * _dpi >= 2 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        _caption.Text = $"{_label} · {_zoom.Percent(_dpi)} %\nWheel or + − zoom · 1 actual size · 0 fit · drag to move · Esc closes";
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        var at = e.GetPosition(_canvas);
        Set(_zoom.Zoom(e.Delta > 0 ? 1 : -1, at.X, at.Y, _width, _height, _viewWidth, _viewHeight));
        e.Handled = true;
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _press = e.GetPosition(_canvas);
        _onImage = ReferenceEquals(e.OriginalSource, _image);
        _moved = false;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_press is not { } from || e.LeftButton != MouseButtonState.Pressed) return;
        var at = e.GetPosition(_canvas);
        if (!_moved && (Math.Abs(at.X - from.X) > 3 || Math.Abs(at.Y - from.Y) > 3)) _moved = true;
        if (!_moved || !_onImage) return;
        Set(_zoom.Pan(at.X - from.X, at.Y - from.Y, _width, _height, _viewWidth, _viewHeight));
        _press = at;
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        bool click = _press is not null && !_moved;
        bool outside = click && !_onImage;
        _press = null;
        if (IsMouseCaptured) ReleaseMouseCapture();
        e.Handled = true;
        // A click on the backdrop (outside the image) closes, as in a photo viewer.
        if (outside) Dismiss();
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_MOUSEACTIVATE) { handled = true; return new IntPtr(MA_NOACTIVATE); }
        return IntPtr.Zero;
    }
}
