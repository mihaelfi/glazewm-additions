using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>
/// A border with cut (chamfered) corners and a crisp 1 device-pixel edge, the bar's frame shape. Draws one geometry,
/// so it costs about what a <see cref="Border"/> does.
/// </summary>
public sealed class ChamferBorder : Decorator
{
    public static readonly DependencyProperty BackgroundProperty = Panel.BackgroundProperty.AddOwner(typeof(ChamferBorder),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty BorderBrushProperty = Border.BorderBrushProperty.AddOwner(typeof(ChamferBorder),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty CutProperty = DependencyProperty.Register(nameof(Cut), typeof(double), typeof(ChamferBorder),
        new FrameworkPropertyMetadata(6.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty PaddingProperty = Border.PaddingProperty.AddOwner(typeof(ChamferBorder),
        new FrameworkPropertyMetadata(default(Thickness), FrameworkPropertyMetadataOptions.AffectsMeasure));

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? BorderBrush { get => (Brush?)GetValue(BorderBrushProperty); set => SetValue(BorderBrushProperty, value); }
    /// <summary>How far the corners are cut, in DIPs (the bar uses 6 for frames, 3‒4 for chips and keycaps).</summary>
    public double Cut { get => (double)GetValue(CutProperty); set => SetValue(CutProperty, value); }
    public Thickness Padding { get => (Thickness)GetValue(PaddingProperty); set => SetValue(PaddingProperty, value); }

    protected override Size MeasureOverride(Size constraint)
    {
        var p = Padding;
        var child = Child;
        if (child is null) return new Size(p.Left + p.Right, p.Top + p.Bottom);
        child.Measure(new Size(Math.Max(0, constraint.Width - p.Left - p.Right), Math.Max(0, constraint.Height - p.Top - p.Bottom)));
        return new Size(child.DesiredSize.Width + p.Left + p.Right, child.DesiredSize.Height + p.Top + p.Bottom);
    }

    protected override Size ArrangeOverride(Size size)
    {
        var p = Padding;
        Child?.Arrange(new Rect(p.Left, p.Top, Math.Max(0, size.Width - p.Left - p.Right), Math.Max(0, size.Height - p.Top - p.Bottom)));
        return size;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var fill = Background;
        var stroke = BorderBrush;
        if (fill is null && stroke is null) return;
        // One device pixel, inset by half of it, so straight edges are crisp at any scale.
        double px = 1 / VisualTreeHelper.GetDpi(this).DpiScaleX;
        double t = stroke is null ? 0 : px;
        var rect = new Rect(t / 2, t / 2, Math.Max(0, RenderSize.Width - t), Math.Max(0, RenderSize.Height - t));
        dc.DrawGeometry(fill, stroke is null ? null : new Pen(stroke, t), Shape(rect, Math.Min(Cut, Math.Min(rect.Width, rect.Height) / 2)));
    }

    /// <summary>A rectangle with its four corners cut at 45°.</summary>
    public static Geometry Shape(Rect r, double cut)
    {
        if (cut <= 0) return new RectangleGeometry(r);
        var g = new StreamGeometry();
        using (var ctx = g.Open())
        {
            ctx.BeginFigure(new Point(r.Left + cut, r.Top), isFilled: true, isClosed: true);
            ctx.PolyLineTo(
            [
                new Point(r.Right - cut, r.Top), new Point(r.Right, r.Top + cut), new Point(r.Right, r.Bottom - cut),
                new Point(r.Right - cut, r.Bottom), new Point(r.Left + cut, r.Bottom), new Point(r.Left, r.Bottom - cut),
                new Point(r.Left, r.Top + cut),
            ], isStroked: true, isSmoothJoin: false);
        }
        g.Freeze();
        return g;
    }
}

/// <summary>
/// Key hints drawn as small chamfered keycaps: <c>"↵ Open   Ctrl+K actions"</c> renders [↵] Open  [Ctrl][K] actions.
/// Parts are separated by three spaces. Chords (<c>Ctrl+…</c>, <c>Shift+…</c>) and arrows/↵ are keys anywhere in a part;
/// Esc, Tab, Backspace and the scope prefixes (<c>. &lt; ^ ? &gt; !</c>) only as the first word of a part. With <see cref="KeysOnly"/>
/// every word is a key combination (the cheat sheet's keycaps). Parts that don't fit are left out; a lone first part is
/// trimmed with an ellipsis.
/// The footer and the row hints show the same few strings over and over, so layouts and finished drawings are cached
/// (shared by all instances, UI thread only): a keystroke that sets a hint seen before costs a dictionary lookup.
/// </summary>
public sealed class KeyHints : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(KeyHints),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrongProperty = DependencyProperty.Register(nameof(Strong), typeof(bool), typeof(KeyHints),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(nameof(LabelBrush), typeof(Brush), typeof(KeyHints),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty LabelSizeProperty = DependencyProperty.Register(nameof(LabelSize), typeof(double), typeof(KeyHints),
        new FrameworkPropertyMetadata(11.5, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty KeysOnlyProperty = DependencyProperty.Register(nameof(KeysOnly), typeof(bool), typeof(KeyHints),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    /// <summary>Accent keycaps (the selected row's Enter hint).</summary>
    public bool Strong { get => (bool)GetValue(StrongProperty); set => SetValue(StrongProperty, value); }
    /// <summary>The colour of the words between the keycaps; default the faint text colour.</summary>
    public Brush? LabelBrush { get => (Brush?)GetValue(LabelBrushProperty); set => SetValue(LabelBrushProperty, value); }
    public double LabelSize { get => (double)GetValue(LabelSizeProperty); set => SetValue(LabelSizeProperty, value); }
    /// <summary>Every word is a key combination ("Alt+Shift+3   H"): no labels.</summary>
    public bool KeysOnly { get => (bool)GetValue(KeysOnlyProperty); set => SetValue(KeysOnlyProperty, value); }

    private const double CapHeight = 17, CapPad = 5, CapMin = 19, CapGap = 2, LabelGap = 5, PartGap = 13, Cut = 3, KeySize = 10.5;
    private static readonly Regex PartSplit = new(@"\s{3,}", RegexOptions.Compiled);
    private static readonly HashSet<string> AnywhereKeys = ["↵", "→", "←", "↑", "↓", "⇧"];
    private static readonly HashSet<string> LeadingKeys = ["Esc", "Tab", "Backspace", ".", "<", "^", "?", ">", "!", "@", "*"];
    private static readonly string[] Modifiers = ["Ctrl+", "Shift+", "Alt+", "Win+"];

    private sealed record Piece(string Text, bool Key, double Width, double GapBefore);
    private sealed record Laid(List<List<Piece>> Parts, double Width, double Height);

    private static readonly SmallCache<(string, double, double, bool), Laid> Layouts = new(256);
    private static readonly SmallCache<(string, bool, Brush, double, double, double, double, bool), Drawing> Drawings = new(256);

    private static bool IsChord(string word) =>
        word.Length > 1 && word.Contains('+') && Modifiers.Any(m => word.StartsWith(m, StringComparison.Ordinal));

    private static Laid Lay(string text, double labelSize, double ppd, bool keysOnly)
    {
        var parts = new List<List<Piece>>();
        foreach (var part in PartSplit.Split(text))
        {
            var pieces = new List<Piece>();
            var words = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var run = new List<string>();
            void FlushLabel()
            {
                if (run.Count == 0) return;
                var label = string.Join(' ', run);
                var width = Palette.Text(label, Palette.Ui, labelSize, ppd).WidthIncludingTrailingWhitespace;
                pieces.Add(new Piece(label, false, width, pieces.Count == 0 ? 0 : LabelGap));
                run.Clear();
            }
            for (int i = 0; i < words.Length; i++)
            {
                var word = words[i];
                string[]? keys = keysOnly || IsChord(word) ? word.Split('+', StringSplitOptions.RemoveEmptyEntries)
                    : AnywhereKeys.Contains(word) || i == 0 && LeadingKeys.Contains(word) ? [word] : null;
                if (keys is null) { run.Add(word); continue; }
                FlushLabel();
                for (int k = 0; k < keys.Length; k++)
                {
                    var cap = keys[k] == "Shift" ? "⇧" : keys[k];
                    double width = Math.Max(CapMin, Palette.Text(cap, Palette.Mono, KeySize, ppd).WidthIncludingTrailingWhitespace + 2 * CapPad);
                    double gap = pieces.Count == 0 ? 0 : k > 0 || pieces[^1].Key ? CapGap : LabelGap;
                    pieces.Add(new Piece(cap, true, width, gap));
                }
            }
            FlushLabel();
            if (pieces.Count > 0) parts.Add(pieces);
        }
        double total = parts.Sum(PartWidth) + PartGap * Math.Max(0, parts.Count - 1);
        double height = parts.Count == 0 ? 0 : Math.Max(CapHeight, Palette.Text("Ag", Palette.Ui, labelSize, ppd).Height);
        return new Laid(parts, total, height);
    }

    private static double PartWidth(List<Piece> part) => part.Sum(p => p.GapBefore + p.Width);

    private Laid Current(double ppd)
    {
        var text = Text ?? "";
        bool keysOnly = KeysOnly;
        var key = (text, LabelSize, ppd, keysOnly);
        return Layouts.Get(key, () => Lay(text, LabelSize, ppd, keysOnly));
    }

    protected override Size MeasureOverride(Size available)
    {
        var laid = Current(VisualTreeHelper.GetDpi(this).PixelsPerDip);
        return new Size(Math.Min(laid.Width, available.Width), laid.Height);
    }

    /// <summary>Screen readers get the hint in words ("Enter Open, Ctrl+K actions"), not the drawn keycaps.</summary>
    protected override AutomationPeer OnCreateAutomationPeer() => new DrawnTextAutomationPeer(this, () => Spoken.Keys(Text));

    protected override void OnRender(DrawingContext dc)
    {
        if (string.IsNullOrEmpty(Text)) return;
        var dpi = VisualTreeHelper.GetDpi(this);
        var laid = Current(dpi.PixelsPerDip);
        if (laid.Parts.Count == 0) return;
        var label = LabelBrush ?? Palette.Brush("FaintBrush");
        var size = RenderSize;
        var key = (Text, Strong, label, LabelSize, Math.Round(size.Width * 2) / 2, size.Height, dpi.PixelsPerDip, KeysOnly);
        dc.DrawDrawing(Drawings.Get(key, () => Draw(laid, Strong, label, size, dpi)));
    }

    private Drawing Draw(Laid laid, bool strong, Brush label, Size size, DpiScale dpi)
    {
        var capFace = Palette.Brush("FaceRaisedBrush");
        var capEdge = Palette.Brush(strong ? "AccentBrush" : "KeycapEdgeBrush");
        var capText = Palette.Brush(strong ? "FocusTextBrush" : "MutedBrush");
        double px = 1 / dpi.DpiScaleX, ppd = dpi.PixelsPerDip;
        var pen = new Pen(capEdge, px);
        pen.Freeze();
        double limit = size.Width, x = 0;
        double capTop = Math.Round((size.Height - CapHeight) / 2);
        var group = new DrawingGroup();
        using (var dc = group.Open())
        {
            for (int i = 0; i < laid.Parts.Count; i++)
            {
                var part = laid.Parts[i];
                double start = x + (i == 0 ? 0 : PartGap);
                bool fits = start + PartWidth(part) <= limit + 0.5;
                // Later parts are shown whole or not at all; only a lone first part gets trimmed.
                if (!fits && i > 0) break;
                x = start;
                bool stop = false;
                foreach (var piece in part)
                {
                    x += piece.GapBefore;
                    if (piece.Key)
                    {
                        if (x + piece.Width > limit + 0.5) { stop = true; break; }
                        var r = new Rect(x + px / 2, capTop + px / 2, piece.Width - px, CapHeight - px);
                        dc.DrawGeometry(capFace, pen, ChamferBorder.Shape(r, Cut));
                        // A slightly heavier bottom edge, like a keycap seen from the front.
                        dc.DrawRectangle(capEdge, null, new Rect(x + Cut, capTop + CapHeight - 2 * px, Math.Max(0, piece.Width - 2 * Cut), px));
                        var ft = Palette.NewText(piece.Text, Palette.Mono, KeySize, capText, ppd);
                        dc.DrawText(ft, new Point(x + (piece.Width - ft.WidthIncludingTrailingWhitespace) / 2,
                            capTop + (CapHeight - ft.Height) / 2 - 0.5));
                    }
                    else
                    {
                        double room = limit - x + 0.5;
                        var ft = Palette.NewText(piece.Text, Palette.Ui, LabelSize, label, ppd);
                        if (ft.WidthIncludingTrailingWhitespace > room)
                        {
                            if (room < 12) { stop = true; break; }
                            ft.MaxTextWidth = room;
                            ft.MaxLineCount = 1;
                            ft.Trimming = TextTrimming.CharacterEllipsis;
                        }
                        dc.DrawText(ft, new Point(x, (size.Height - ft.Height) / 2));
                    }
                    x += piece.Width;
                }
                if (stop || !fits) break;
            }
        }
        group.Freeze();
        return group;
    }
}

/// <summary>Letter-spaced uppercase text for small section labels (WPF has no letter spacing). Drawn once per label
/// and colour, then shared.</summary>
public sealed class TrackedText : FrameworkElement
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(TrackedText),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(TrackedText),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.Inherits));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private const double Size = 10.5, Tracking = 1.3;
    private static readonly SmallCache<(string, Brush, double), (Drawing Drawing, Size Size)> Labels = new(64);

    private (Drawing Drawing, Size Size) Label()
    {
        var text = (Text ?? "").ToUpperInvariant();
        var brush = Foreground;
        double ppd = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        return Labels.Get((text, brush, ppd), () =>
        {
            var group = new DrawingGroup();
            double x = 0, height = 0;
            using (var dc = group.Open())
            {
                for (int i = 0; i < text.Length;)
                {
                    int length = StringInfo.GetNextTextElementLength(text.AsSpan(i));
                    var ft = Palette.NewText(text.Substring(i, length), Palette.UiSemiBold, Size, brush, ppd);
                    dc.DrawText(ft, new Point(x, 0));
                    x += ft.WidthIncludingTrailingWhitespace + Tracking;
                    height = Math.Max(height, ft.Height);
                    i += length;
                }
            }
            group.Freeze();
            return (group, new Size(Math.Max(0, x - Tracking), height));
        });
    }

    protected override Size MeasureOverride(Size available) => Label().Size;

    protected override AutomationPeer OnCreateAutomationPeer() => new DrawnTextAutomationPeer(this, () => Text ?? "");

    protected override void OnRender(DrawingContext dc) => dc.DrawDrawing(Label().Drawing);
}

/// <summary>The app's brushes and fonts for drawn elements, read once from App.xaml (they never change), and measured
/// text shared by them.</summary>
internal static class Palette
{
    private static readonly Dictionary<string, Brush> Brushes = [];
    private static readonly SmallCache<(string, Typeface, double, double), FormattedText> Measured = new(512);
    private static Typeface? _ui, _uiSemiBold, _mono;

    public static Brush Brush(string key)
    {
        if (Brushes.TryGetValue(key, out var brush)) return brush;
        brush = Application.Current?.TryFindResource(key) as Brush ?? System.Windows.Media.Brushes.Gray;
        return Brushes[key] = brush;
    }

    private static FontFamily Font(string key, string fallback) =>
        Application.Current?.TryFindResource(key) as FontFamily ?? new FontFamily(fallback);

    public static Typeface Ui => _ui ??= new(Font("UiFont", "Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
    public static Typeface UiSemiBold => _uiSemiBold ??= new(Font("UiFont", "Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal);
    public static Typeface Mono => _mono ??= new(Font("MonoFont", "Consolas"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);

    /// <summary>Text for measuring only (shared; don't change it).</summary>
    public static FormattedText Text(string text, Typeface face, double size, double ppd) =>
        Measured.Get((text, face, size, ppd), () => NewText(text, face, size, System.Windows.Media.Brushes.White, ppd));

    public static FormattedText NewText(string text, Typeface face, double size, Brush brush, double ppd) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, face, size, brush, null, TextFormattingMode.Display, ppd);
}

/// <summary>A dictionary that starts over when full: enough for the handful of strings the launcher repeats.</summary>
internal sealed class SmallCache<TKey, TValue>(int capacity) where TKey : notnull
{
    private readonly Dictionary<TKey, TValue> _items = [];

    public TValue Get(TKey key, Func<TValue> create)
    {
        if (_items.TryGetValue(key, out var value)) return value;
        if (_items.Count >= capacity) _items.Clear();
        return _items[key] = create();
    }
}
