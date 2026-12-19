using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GlazeLauncher;

/// <summary>
/// A window present mode draws in: transparent (per-pixel alpha), topmost, click-through and never activated
/// (<c>WS_EX_TRANSPARENT | LAYERED | TOOLWINDOW | NOACTIVATE</c>, <c>WM_NCHITTEST</c> → transparent, no taskbar button).
/// Placed in physical pixels with <see cref="PlacePx"/>; WPF follows the monitor's DPI itself (PerMonitorV2).
/// </summary>
internal class ClickThroughWindow : Window
{
    private const int GWL_EXSTYLE = -20;
    private const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
    private const int WM_NCHITTEST = 0x0084, HTTRANSPARENT = -1, WM_MOUSEACTIVATE = 0x0021, MA_NOACTIVATE = 3;

    public ClickThroughWindow(string title)
    {
        Title = title;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.Manual;
        Width = 1;
        Height = 1;
        SourceInitialized += (_, _) =>
        {
            Handle = new WindowInteropHelper(this).Handle;
            long ex = Native.GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
            Native.SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE));
            HwndSource.FromHwnd(Handle)!.AddHook(Hook);
        };
    }

    public IntPtr Handle { get; private set; }

    /// <summary>Creates the window without showing it.</summary>
    public void Prepare() => new WindowInteropHelper(this).EnsureHandle();

    /// <summary>Moves and sizes the window in physical pixels and puts it on top of other topmost windows (the launcher),
    /// without activating it.</summary>
    public void PlacePx(int x, int y, int width, int height)
    {
        Prepare();
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, Math.Max(1, width), Math.Max(1, height), Native.SWP_NOACTIVATE);
    }

    /// <summary>Back on top of other topmost windows (the launcher may have opened since).</summary>
    public void Raise()
    {
        if (Handle != IntPtr.Zero)
            Native.SetWindowPos(Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, Native.SWP_NOACTIVATE | Native.SWP_NOSIZE | 0x0002 /* SWP_NOMOVE */);
    }

    private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_NCHITTEST) { handled = true; return new IntPtr(HTTRANSPARENT); }
        if (msg == WM_MOUSEACTIVATE) { handled = true; return new IntPtr(MA_NOACTIVATE); }
        return IntPtr.Zero;
    }

    /// <summary>The scale (DPI / 96) of the monitor at a screen point.</summary>
    public static double ScaleAt(int x, int y)
    {
        var monitor = Native.MonitorFromPoint(new Native.POINT { X = x, Y = y }, Native.MONITOR_DEFAULTTONEAREST);
        return monitor != IntPtr.Zero ? Native.MonitorDpi(monitor) / 96.0 : 1.0;
    }

}

/// <summary>
/// One overlay line, drawn (no element tree): the source tag, the mode tag, the keys as large keycaps, "also" and the
/// other keys as small ones, the description, the outcome and the ×N counter. The newest line has the selected row's
/// steel gradient, an accent bar and accent keycaps; older ones keep their background and dim their content
/// (<see cref="Fade"/>), so they stay readable over light windows. Sizes are DIPs times <see cref="Scale"/>.
/// </summary>
internal sealed class PresentCard : FrameworkElement
{
    public static readonly DependencyProperty PulseProperty = DependencyProperty.Register(nameof(Pulse), typeof(double), typeof(PresentCard),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty RevealProperty = DependencyProperty.Register(nameof(Reveal), typeof(double), typeof(PresentCard),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender));

    private static readonly Typeface Ui = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    private static readonly Typeface UiSemi = new(new FontFamily("Segoe UI Variable Text, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    private static readonly Typeface Mono = new(new FontFamily("Cascadia Mono, Consolas"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);

    public const double BaseHeight = 64, BaseGap = 10;
    private const double Pad = 18, CapH = 38, CapPad = 11, CapGap = 5, SmallCapH = 24, SmallGap = 3, Gap = 14, Cut = 8;

    public PresentCard(PresentLine line, double scale, double maxWidth)
    {
        Line = line;
        Scale = scale;
        MaxCardWidth = maxWidth;
        IsHitTestVisible = false;
        RenderTransform = Offset;
    }

    public PresentLine Line { get; }
    public double Scale { get; }
    public double MaxCardWidth { get; set; }
    public TranslateTransform Offset { get; } = new();

    /// <summary>0 for the newest line, then 1, 2…: older lines dim.</summary>
    public int Age
    {
        get => _age;
        set { if (_age != value) { _age = value; InvalidateVisual(); } }
    }
    private int _age;

    /// <summary>The ×N counter's scale (a short pulse on a repeat).</summary>
    public double Pulse { get => (double)GetValue(PulseProperty); set => SetValue(PulseProperty, value); }

    /// <summary>How far the outcome has faded in (0–1).</summary>
    public double Reveal { get => (double)GetValue(RevealProperty); set => SetValue(RevealProperty, value); }

    private static readonly double[] Fades = [1, 0.74, 0.5, 0.3];

    /// <summary>The content's opacity at <see cref="Age"/>.</summary>
    public double Fade => Fades[Math.Min(_age, Fades.Length - 1)];

    public double CardHeight => BaseHeight * Scale;

    private static SolidColorBrush Solid(uint argb)
    {
        var b = new SolidColorBrush(Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb));
        b.Freeze();
        return b;
    }

    private static readonly Brush Face = Solid(0xED0A111B), Edge = Solid(0xFF3A5672), Accent = Solid(0xFF69BBE9),
        Match = Solid(0xFF8FD3FF), Text = Solid(0xFFE4EDF6), Faint = Solid(0xFF6B7F95), ChipFace = Solid(0xFF1A2434),
        ChipEdge = Solid(0xFF4A586B), ChipText = Solid(0xFFBAC9D8), FocusFace = Solid(0xFF17334C), FocusText = Solid(0xFFF0F7FF),
        CapEdge = Solid(0xFF2C4058), CapBottom = Solid(0xFF3A5672), CapFore = Solid(0xFF9FB1C4), Shadow = Solid(0x0D000000);
    private static readonly Brush NewestFace = Frozen(new LinearGradientBrush(Color.FromArgb(0xF2, 0x1F, 0x38, 0x51), Color.FromArgb(0xF2, 0x14, 0x23, 0x34), 0));
    private static readonly Brush NewestEdge = Frozen(new LinearGradientBrush(Color.FromRgb(0x5D, 0x9F, 0xC7), Color.FromRgb(0x2A, 0x42, 0x59), 0));
    private static readonly Brush CapFace = Frozen(new LinearGradientBrush(Color.FromRgb(0x1A, 0x2C, 0x42), Color.FromRgb(0x12, 0x20, 0x33), 90));

    private static Brush Frozen(Brush b) { b.Freeze(); return b; }

    private FormattedText T(string s, Typeface face, double size, Brush brush) =>
        new(s, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size * Scale, brush, null, TextFormattingMode.Ideal,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static bool IsArrow(string key) => key is "←" or "→" or "↑" or "↓";
    private static string Cap(string key) => key == "Shift" ? "⇧ Shift" : key;

    private FormattedText CapText(string key, bool big, Brush brush) =>
        T(Cap(key), IsArrow(key) ? UiSemi : Mono, IsArrow(key) ? (big ? 19 : 13) : (big ? 17 : 11.5), brush);

    private double CapWidth(string key, bool big)
    {
        double h = (big ? CapH : SmallCapH) * Scale;
        return Math.Max(h, CapText(key, big, Text).WidthIncludingTrailingWhitespace + 2 * (big ? CapPad : 7) * Scale);
    }

    private double ComboWidth(IReadOnlyList<string> keys, bool big) =>
        keys.Sum(k => CapWidth(k, big)) + Math.Max(0, keys.Count - 1) * (big ? CapGap : SmallGap) * Scale;

    private static string Spaced(string s) => string.Join("\u2009", s.ToUpperInvariant().ToCharArray());

    private FormattedText TagText(string s, Brush brush) => T(Spaced(s), UiSemi, 10.5, brush);

    private double TagWidth(string s) => TagText(s, Text).WidthIncludingTrailingWhitespace + 16 * Scale;

    private string? ModeTag => Line.Mode is { } m ? $"{m} mode" : null;
    private string? OutcomeText => Line.Outcome is { } o ? "→ " + o : null;

    /// <summary>The card's width without trimming the title.</summary>
    private double NaturalWidth(out double titleWidth, bool also = true, bool outcome = true)
    {
        double s = Scale, w = Pad * s;
        w += TagWidth(Line.Source) + Gap * s;
        if (ModeTag is { } mode) w += TagWidth(mode) + Gap * s;
        if (Line.Keys.Count > 0) w += ComboWidth(Line.Keys, true) + Gap * s;
        if (also && Line.Also.Count > 0)
        {
            w += T("also", Ui, 13, Faint).WidthIncludingTrailingWhitespace + 6 * s;
            w += Line.Also.Sum(c => ComboWidth(c, false)) + (Line.Also.Count - 1) * 8 * s + Gap * s;
        }
        titleWidth = T(Line.Title, Ui, 22, Text).WidthIncludingTrailingWhitespace;
        w += titleWidth;
        if (outcome && OutcomeText is { } o) w += 12 * s + T(o, Ui, 18, Match).WidthIncludingTrailingWhitespace;
        if (Line.Count > 1) w += Gap * s + T("×" + Line.Count, Mono, 20, FocusText).WidthIncludingTrailingWhitespace + 20 * s;
        return w + Pad * s;
    }

    protected override Size MeasureOverride(Size available)
    {
        double w = NaturalWidth(out _);
        return new Size(Math.Min(w, MaxCardWidth), CardHeight);
    }

    protected override void OnRender(DrawingContext dc)
    {
        double s = Scale, px = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
        double natural = NaturalWidth(out double titleWidth);
        double width = RenderSize.Width, h = CardHeight, cy = h / 2;
        bool showAlso = natural <= width;
        if (!showAlso) natural = NaturalWidth(out titleWidth, also: false);
        bool showOutcome = natural <= width;
        if (!showOutcome) natural = NaturalWidth(out titleWidth, also: false, outcome: false);
        double titleRoom = Math.Max(40 * s, titleWidth - Math.Max(0, natural - width));
        bool newest = _age == 0;

        var r = new Rect(px / 2, px / 2, Math.Max(0, width - px), Math.Max(0, h - px));
        for (int i = 6; i >= 1; i--)
        {
            double g = i * s;
            dc.DrawGeometry(Shadow, null, ChamferBorder.Shape(new Rect(r.X - g, r.Y - g + 3 * s, r.Width + 2 * g, r.Height + 2 * g), (Cut + i) * s));
        }
        dc.DrawGeometry(newest ? NewestFace : Face, new Pen(newest ? NewestEdge : Edge, px), ChamferBorder.Shape(r, Cut * s));
        if (newest) dc.DrawRectangle(Accent, null, new Rect(px, 10 * s, 3 * s, h - 20 * s));

        dc.PushOpacity(Fade);
        double x = Pad * s;
        x = DrawTag(dc, Line.Source, x, cy, ChipFace, ChipEdge, ChipText, px) + Gap * s;
        if (ModeTag is { } mode) x = DrawTag(dc, mode, x, cy, FocusFace, Accent, FocusText, px) + Gap * s;
        if (Line.Keys.Count > 0) x = DrawCombo(dc, Line.Keys, x, cy, true, newest, px) + Gap * s;
        if (showAlso && Line.Also.Count > 0)
        {
            var also = T("also", Ui, 13, Faint);
            dc.DrawText(also, new Point(x, cy - also.Height / 2));
            x += also.WidthIncludingTrailingWhitespace + 6 * s;
            foreach (var combo in Line.Also) x = DrawCombo(dc, combo, x, cy, false, false, px) + 8 * s;
            x += (Gap - 8) * s;
        }
        var title = T(Line.Title, Ui, 22, Text);
        title.MaxTextWidth = titleRoom;
        title.MaxLineCount = 1;
        title.Trimming = TextTrimming.CharacterEllipsis;
        dc.DrawText(title, new Point(x, cy - title.Height / 2 - 1 * s));
        x += Math.Min(titleWidth, titleRoom);
        if (showOutcome && OutcomeText is { } outcome)
        {
            x += 12 * s;
            var text = T(outcome, Ui, 18, Match);
            dc.PushOpacity(Reveal);
            dc.DrawText(text, new Point(x, cy - text.Height / 2));
            dc.Pop();
            x += text.WidthIncludingTrailingWhitespace;
        }
        if (Line.Count > 1)
        {
            x += Gap * s;
            var count = T("×" + Line.Count, Mono, 20, FocusText);
            double cw = count.WidthIncludingTrailingWhitespace + 20 * s, ch = 34 * s;
            dc.PushTransform(new ScaleTransform(Pulse, Pulse, x + cw / 2, cy));
            dc.DrawGeometry(FocusFace, new Pen(Accent, px), ChamferBorder.Shape(new Rect(x, cy - ch / 2, cw, ch), 5 * s));
            dc.DrawText(count, new Point(x + 10 * s, cy - count.Height / 2));
            dc.Pop();
        }
        dc.Pop();
    }

    private double DrawTag(DrawingContext dc, string text, double x, double cy, Brush face, Brush edge, Brush fore, double px)
    {
        double s = Scale, w = TagWidth(text), h = 22 * s;
        dc.DrawGeometry(face, new Pen(edge, px), ChamferBorder.Shape(new Rect(x, cy - h / 2, w, h), 4 * s));
        var t = TagText(text, fore);
        dc.DrawText(t, new Point(x + 8 * s, cy - t.Height / 2));
        return x + w;
    }

    private double DrawCombo(DrawingContext dc, IReadOnlyList<string> keys, double x, double cy, bool big, bool strong, double px)
    {
        double s = Scale, h = (big ? CapH : SmallCapH) * s, cut = (big ? 5 : 3) * s, gap = (big ? CapGap : SmallGap) * s;
        var pen = new Pen(strong ? Accent : CapEdge, px);
        foreach (var key in keys)
        {
            double w = CapWidth(key, big);
            var r = new Rect(x + px / 2, cy - h / 2 + px / 2, w - px, h - px);
            dc.DrawGeometry(CapFace, pen, ChamferBorder.Shape(r, cut));
            // A heavier bottom edge, like a keycap seen from the front.
            dc.DrawRectangle(strong ? Accent : CapBottom, null, new Rect(x + cut, cy + h / 2 - 3 * px, Math.Max(0, w - 2 * cut), 2 * px));
            var t = CapText(key, big, strong ? FocusText : CapFore);
            dc.DrawText(t, new Point(x + (w - t.WidthIncludingTrailingWhitespace) / 2, cy - t.Height / 2 - 1 * s));
            x += w + gap;
        }
        return x - gap;
    }
}

/// <summary>
/// The overlay itself: a band across the monitor you're on (bottom centre, or top centre below the bar), with the lines
/// as <see cref="PresentCard"/>s, newest at the bottom. A new line rises in, the others slide up one row and dim, and
/// one past the limit slides out of the top. Animations only run during these changes; nothing polls. UI thread only.
/// </summary>
internal sealed class PresentOverlay : ClickThroughWindow
{
    private static readonly Duration Enter = TimeSpan.FromMilliseconds(180), Slide = TimeSpan.FromMilliseconds(220),
        Out = TimeSpan.FromMilliseconds(400), PulseTime = TimeSpan.FromMilliseconds(160);
    private const double SidePad = 24, EdgeMargin = 24, BarClearance = 44, Breathing = 22, AutoHideTaskbar = 48;

    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly List<PresentCard> _cards = [];
    /// <summary>Animations on (<see cref="Motion.On"/>), read at each change: with motion off, lines appear, move and go
    /// at once, a repeat doesn't pulse, and the idle fade clears them at once (its callback still runs when it did).</summary>
    private readonly Func<bool> _motion;
    private double _scale = 1;
    private int _maxLines = PresentModeSettings.DefaultMaxLines;
    private bool _top;
    private string _alignment = "center";
    public int EffectiveLines { get; private set; }
    internal static int Fit(int requested, double workHeight, double step, double bottom) =>
        Math.Clamp((int)Math.Floor((workHeight - BarClearance - bottom) / step), 1, requested);
    private bool _fading;

    public PresentOverlay(Func<bool>? motion = null) : base("GlazeLauncher present mode")
    {
        _motion = motion ?? (() => true);
        Content = _canvas;
        SizeChanged += (_, _) => Relayout(animate: false);
    }

    /// <summary>Applies the size, the line limit and the position.</summary>
    public void Configure(PresentModeSettings settings)
    {
        bool changed = _scale != settings.Scale || _maxLines != settings.MaxLines || _top != (settings.Position == PresentModeSettings.Top);
        _scale = settings.Scale;
        _maxLines = settings.MaxLines;
        _alignment = settings.Alignment;
        _top = settings.Position == PresentModeSettings.Top;
        if (changed) Clear();
    }

    private double Step => (PresentCard.BaseHeight + PresentCard.BaseGap) * _scale;

    /// <summary>Puts the band on <paramref name="monitor"/> (physical pixels): the monitor's work area less the margins,
    /// tall enough for the line limit.</summary>
    public void PlaceOn(WmMonitor monitor)
    {
        var work = Native.WorkArea(monitor.X, monitor.Y, monitor.Width, monitor.Height);
        if (work.Width <= 0) work = new PixelRect(monitor.X, monitor.Y, monitor.X + monitor.Width, monitor.Y + monitor.Height);
        double scale = monitor.Scale > 0 ? monitor.Scale : 1;
        // A work area down to the screen's edge means the taskbar hides itself (or is elsewhere): leave room for it to
        // pop up without covering the newest line.
        double bottomMargin = EdgeMargin + (work.Bottom >= monitor.Y + monitor.Height ? AutoHideTaskbar : 0);
        EffectiveLines = Fit(_maxLines, work.Height / scale, Step, bottomMargin);
        double heightDip = EffectiveLines * Step + 2 * Breathing;
        int width = (int)Math.Round(work.Width - 2 * SidePad * scale);
        int height = (int)Math.Round(heightDip * scale);
        int x = work.Left + (int)Math.Round(SidePad * scale);
        int y = _top
            ? work.Top + (int)Math.Round((BarClearance - Breathing) * scale)
            : work.Bottom - (int)Math.Round((bottomMargin - Breathing) * scale) - height;
        PlacePx(x, y, width, height);
        if (!IsVisible) Show();
    }

    public bool HasLines => _cards.Count > 0;

    /// <summary>A new line (and the one that rolled out of the top, if any).</summary>
    public void Add(PresentLine line, PresentLine? dropped)
    {
        // A key during the idle fade starts over: the fading lines are already gone from the queue.
        if (_fading) Clear();
        StopFade();
        bool motion = _motion();
        if (dropped is not null && _cards.FirstOrDefault(c => c.Line == dropped) is { } gone)
        {
            _cards.Remove(gone);
            if (motion)
            {
                double y = Canvas.GetTop(gone);
                Animate(gone, Canvas.TopProperty, y - Step * 0.6, Slide);
                var fade = new DoubleAnimation(0, Slide) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn } };
                fade.Completed += (_, _) => _canvas.Children.Remove(gone);
                gone.BeginAnimation(OpacityProperty, fade);
            }
            else _canvas.Children.Remove(gone);
        }
        var card = new PresentCard(line, _scale, MaxCardWidth) { Opacity = 0 };
        _canvas.Children.Add(card);
        _cards.Add(card);
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Relayout(animate: motion, entering: card);
        Raise();
    }

    /// <summary>The newest line was pressed again: its counter changed.</summary>
    public void Repeat(PresentLine line)
    {
        StopFade();
        if (_cards.LastOrDefault() is not { } card || card.Line != line) return;
        card.InvalidateMeasure();
        card.InvalidateVisual();
        card.BeginAnimation(Canvas.LeftProperty, null);
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(card, LeftOf(card));
        if (_motion())
            card.BeginAnimation(PresentCard.PulseProperty, new DoubleAnimation(1.25, 1, PulseTime) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } });
        Raise();
    }

    /// <summary>A line's outcome arrived: it fades in (with motion off, shows at once).</summary>
    public void ShowOutcome(PresentLine line)
    {
        if (_cards.FirstOrDefault(c => c.Line == line) is not { } card) return;
        card.InvalidateMeasure();
        card.InvalidateVisual();
        card.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        bool motion = _motion();
        if (motion) Animate(card, Canvas.LeftProperty, LeftOf(card), Slide);
        else
        {
            card.BeginAnimation(Canvas.LeftProperty, null);
            Canvas.SetLeft(card, LeftOf(card));
        }
        card.BeginAnimation(PresentCard.RevealProperty, Motion.To(1, Slide, motion, from: 0));
    }

    /// <summary>Fades every line out, then clears them; <paramref name="done"/> runs after (unless a new line came first).
    /// With motion off the lines go at once, and <paramref name="done"/> still runs after the fade's time, as before.</summary>
    public void FadeOut(Action? done = null)
    {
        if (_cards.Count == 0) { done?.Invoke(); return; }
        _fading = true;
        var fade = Motion.To(0, Out, _motion(), new QuadraticEase { EasingMode = EasingMode.EaseIn });
        fade.Completed += (_, _) =>
        {
            if (!_fading) return;
            _fading = false;
            Clear();
            done?.Invoke();
        };
        _canvas.BeginAnimation(OpacityProperty, fade);
    }

    private void StopFade()
    {
        _fading = false;
        _canvas.BeginAnimation(OpacityProperty, null);
        _canvas.Opacity = 1;
    }

    public void Clear()
    {
        _fading = false;
        _canvas.BeginAnimation(OpacityProperty, null);
        _canvas.Opacity = 1;
        _canvas.Children.Clear();
        _cards.Clear();
    }

    private double MaxCardWidth => Math.Max(200, ActualWidth - 2 * 8);

    private double LeftOf(PresentCard card) => Math.Round((ActualWidth - card.DesiredSize.Width) * (_alignment switch { "left" => 0, "right" => 1, _ => 0.5 }));

    /// <summary>Row <c>i</c> (0 = oldest) of <c>n</c>: bottom position stacks up from the band's bottom; top position
    /// stacks down from the band's top. Either way the newest line is the lowest.</summary>
    private double TopOf(int i, int n) => _top
        ? Breathing + i * Step
        : ActualHeight - Breathing - (n - i) * Step + PresentCard.BaseGap * _scale;

    private void Relayout(bool animate, PresentCard? entering = null)
    {
        int n = _cards.Count;
        for (int i = 0; i < n; i++)
        {
            var card = _cards[i];
            card.MaxCardWidth = MaxCardWidth;
            card.Age = n - 1 - i;
            double top = TopOf(i, n), left = LeftOf(card);
            double opacity = 0.55 + 0.45 * card.Fade;
            if (card == entering && animate)
            {
                Canvas.SetLeft(card, left);
                Canvas.SetTop(card, top);
                card.Offset.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(16 * _scale, 0, Enter) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, opacity, Enter));
            }
            else if (animate)
            {
                Animate(card, Canvas.TopProperty, top, Slide);
                Animate(card, Canvas.LeftProperty, left, Slide);
                Animate(card, OpacityProperty, opacity, Slide);
            }
            else
            {
                card.BeginAnimation(Canvas.TopProperty, null);
                card.BeginAnimation(Canvas.LeftProperty, null);
                card.BeginAnimation(OpacityProperty, null);
                Canvas.SetTop(card, top);
                Canvas.SetLeft(card, left);
                card.Opacity = opacity;
            }
        }
    }

    private static void Animate(UIElement element, DependencyProperty property, double to, Duration duration)
    {
        double from = element.GetValue(property) is double d && !double.IsNaN(d) ? d : to;
        element.BeginAnimation(property, new DoubleAnimation(from, to, duration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        });
    }
}

/// <summary>The small "● PRESENTING" chip at the top right of the monitor you're on, so present mode isn't left on by
/// mistake.</summary>
internal sealed class PresentBadge : ClickThroughWindow
{
    private const double WidthDip = 132, HeightDip = 22, EdgeGap = 12, BelowBar = 38;

    public PresentBadge() : base("GlazeLauncher present mode badge")
    {
        Content = new BadgeVisual();
    }

    public void PlaceOn(WmMonitor monitor)
    {
        var work = Native.WorkArea(monitor.X, monitor.Y, monitor.Width, monitor.Height);
        if (work.Width <= 0) work = new PixelRect(monitor.X, monitor.Y, monitor.X + monitor.Width, monitor.Y + monitor.Height);
        double s = monitor.Scale > 0 ? monitor.Scale : 1;
        int w = (int)Math.Round(WidthDip * s), h = (int)Math.Round(HeightDip * s);
        PlacePx(work.Right - w - (int)Math.Round(EdgeGap * s), work.Top + (int)Math.Round(BelowBar * s), w, h);
        if (!IsVisible) Show();
    }

    public void Status(string text)
    {
        var visual = (BadgeVisual)Content;
        visual.Label = text;
        visual.InvalidateVisual();
    }

    private sealed class BadgeVisual : FrameworkElement
    {
        public string Label = "PRESENTING";
        protected override void OnRender(DrawingContext dc)
        {
            double px = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
            var r = new Rect(px / 2, px / 2, Math.Max(0, ActualWidth - px), Math.Max(0, ActualHeight - px));
            var face = new SolidColorBrush(Color.FromArgb(0xD9, 0x0A, 0x11, 0x1B));
            dc.DrawGeometry(face, new Pen(new SolidColorBrush(Color.FromRgb(0x4A, 0x58, 0x6B)), px), ChamferBorder.Shape(r, 4));
            var red = new SolidColorBrush(Color.FromRgb(0xFF, 0x6B, 0x6B));
            var centre = new Point(11, r.Height / 2 + px / 2);
            dc.DrawEllipse(red, null, centre, 4, 4);
            dc.DrawEllipse(null, new Pen(new SolidColorBrush(Color.FromArgb(0x59, 0xFF, 0x6B, 0x6B)), 2), centre, 6.5, 6.5);
            var text = new FormattedText(Label, CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, Palette.UiSemiBold, 9.5, new SolidColorBrush(Color.FromRgb(0xBA, 0xC9, 0xD8)), null,
                TextFormattingMode.Ideal, VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text, new Point(21, (ActualHeight - text.Height) / 2));
        }
    }
}

/// <summary>A short ring where the mouse was clicked: accent for the left button, amber for the right, grey for the
/// middle. A few windows are reused in turn.</summary>
internal sealed class ClickRipples(Func<bool>? motion = null)
{
    private const double SizeDip = 72;
    private static readonly Duration Life = TimeSpan.FromMilliseconds(450);
    /// <summary>With motion off (<see cref="Motion.On"/>) the ring stays still at this size for its life, then goes.</summary>
    internal const double StillProgress = 0.4;
    private readonly List<(ClickThroughWindow Window, Ripple Ripple)> _pool = [];
    private int _next;

    public void Show(MouseButton button, int x, int y)
    {
        if (_pool.Count < 4)
        {
            var ripple = new Ripple();
            var window = new ClickThroughWindow("GlazeLauncher click") { Content = ripple };
            _pool.Add((window, ripple));
        }
        var (w, r) = _pool[_next++ % _pool.Count];
        double s = ClickThroughWindow.ScaleAt(x, y);
        int size = (int)Math.Round(SizeDip * s);
        r.Color = button switch
        {
            MouseButton.Right => Color.FromRgb(0xFF, 0xB4, 0x54),
            MouseButton.Middle => Color.FromRgb(0x9F, 0xB1, 0xC4),
            _ => Color.FromRgb(0x69, 0xBB, 0xE9),
        };
        w.PlacePx(x - size / 2, y - size / 2, size, size);
        if (!w.IsVisible) w.Show();
        var grow = motion?.Invoke() == false
            ? Motion.Hold(StillProgress, 1, Life)
            : new DoubleAnimation(0, 1, Life) { EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut } };
        grow.Completed += (_, _) => { if (r.Progress >= 1) w.Hide(); };
        r.BeginAnimation(Ripple.ProgressProperty, grow);
    }

    public void Close()
    {
        foreach (var (w, _) in _pool) w.Close();
        _pool.Clear();
    }

    internal sealed class Ripple : FrameworkElement
    {
        public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(nameof(Progress), typeof(double), typeof(Ripple),
            new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

        public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

        public Color Color { get; set; }

        protected override void OnRender(DrawingContext dc)
        {
            double p = Progress, c = ActualWidth / 2;
            if (p <= 0 || p >= 1 || c <= 0) return;
            byte A(double a) => (byte)Math.Clamp(a * 255, 0, 255);
            var centre = new Point(c, ActualHeight / 2);
            var ring = new SolidColorBrush(Color.FromArgb(A(0.9 * (1 - p)), Color.R, Color.G, Color.B));
            dc.DrawEllipse(null, new Pen(ring, 2.5), centre, 6 + (c - 8) * p, 6 + (c - 8) * p);
            var halo = new SolidColorBrush(Color.FromArgb(A(0.35 * (1 - p)), Color.R, Color.G, Color.B));
            dc.DrawEllipse(null, new Pen(halo, 5), centre, 4 + (c - 14) * p * 0.7, 4 + (c - 14) * p * 0.7);
            dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(A(0.6 * (1 - p)), Color.R, Color.G, Color.B)), null, centre, 4, 4);
        }
    }
}
