using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>
/// The clipboard preview's text (or RTF page): a read-only <see cref="RichTextBox"/> that never takes keyboard focus, so
/// the launcher keeps it and typing still goes to the search box. WPF's own mouse selection needs focus, so this view
/// selects by itself: drag, double-click a word, triple-click a line, Shift+click to extend, wheel to scroll (Shift+wheel
/// sideways when lines don't wrap). Plain text is a paragraph per source line (<see cref="PreviewText"/>), so a selection
/// copies the entry's exact characters; an RTF page copies its plain text. Search words are highlighted as in the result
/// rows (<c>MatchBrush</c>, bold).
/// </summary>
internal sealed class PreviewTextView : RichTextBox
{
    private readonly string? _text;
    private readonly byte[]? _rtf;
    private readonly IReadOnlyList<PreviewLine> _lines = [];
    private readonly bool _monospace, _wrap;
    private string _phrase = "";
    private TextPointer? _anchor;
    private bool _dragging;
    private ScrollViewer? _scroller;
    private TextPointer? _firstMatch;
    private SelectionPaint? _paint;

    /// <summary>The selection changed (after a click or a drag ends).</summary>
    public event Action? SelectionMade;

    /// <summary>A text view of <paramref name="text"/>.</summary>
    public PreviewTextView(string text, bool monospace, bool wrap, FontFamily? font)
    {
        _text = text;
        _lines = PreviewText.Lines(text);
        _monospace = monospace;
        _wrap = wrap;
        SetUp(font);
        FontSize = monospace ? 12 : 12.5;
        if (monospace) FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New");
        else if (font is not null) FontFamily = font;
        Document = PlainDocument([]);
        AutomationProperties.SetName(this, "Clipboard entry text");
    }

    /// <summary>A white page of <paramref name="rtf"/>; null when it can't be read.</summary>
    public static PreviewTextView? ForRtf(byte[] rtf)
    {
        var view = new PreviewTextView(rtf);
        return view.Document is null ? null : view;
    }

    private PreviewTextView(byte[] rtf)
    {
        _rtf = rtf;
        _wrap = true;
        SetUp(null);
        Background = Brushes.White;
        Document = RtfDocument(rtf)!;
        AutomationProperties.SetName(this, "Clipboard entry, formatted text");
    }

    private void SetUp(FontFamily? font)
    {
        Resources.Add(typeof(ScrollBar), ThinScrollBars.Value);
        IsReadOnly = true;
        Focusable = false;
        IsTabStop = false;
        IsUndoEnabled = false;
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        Padding = new Thickness(0);
        Cursor = Cursors.IBeam;
        // The text box's own menu (Cut, Copy, Paste) needs keyboard focus, which this view never takes.
        ContextMenuOpening += (_, e) => e.Handled = true;
        IsInactiveSelectionHighlightEnabled = false;
        SelectionBrush = Brushes.Transparent;
        SetResourceReference(ForegroundProperty, "TextBrush");
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        Loaded += (_, _) =>
        {
            if (_scroller is null && Find<ScrollViewer>(this) is { } scroller)
            {
                _scroller = scroller;
                scroller.ScrollChanged += (_, _) => _paint?.InvalidateVisual();
            }
            if (_paint is null && AdornerLayer.GetAdornerLayer(this) is { } layer)
            {
                _paint = new SelectionPaint(this);
                layer.Add(_paint);
            }
            ScrollToFirstMatch();
        };
        SizeChanged += (_, _) => _paint?.InvalidateVisual();
    }

    /// <summary>The selected text, or null when nothing is selected. Plain text: exactly the source's characters.</summary>
    public string? SelectedText
    {
        get
        {
            if (Selection.IsEmpty) return null;
            if (_text is null) return Selection.Text is { Length: > 0 } rich ? rich : null;
            var (from, to) = (SourceOffset(Selection.Start), SourceOffset(Selection.End));
            var text = PreviewText.Selected(_text, from, to);
            return text.Length > 0 ? text : null;
        }
    }

    /// <summary>Highlights where <paramref name="terms"/> are; nothing to do when the words are the same. A plain-text
    /// selection is kept; the view scrolls to the first match when it's out of sight.</summary>
    public void Highlight(SearchTerms terms)
    {
        var phrase = terms.Phrase.Trim();
        if (phrase == _phrase) return;
        _phrase = phrase;
        _firstMatch = null;
        if (_text is not null)
        {
            int? from = Selection.IsEmpty ? null : SourceOffset(Selection.Start), to = Selection.IsEmpty ? null : SourceOffset(Selection.End);
            Document = PlainDocument(PreviewHighlights.Find(_text, terms));
            if (from is { } f && to is { } t) SelectRange(PointerAt(f), PointerAt(t));
        }
        else if (_rtf is not null && RtfDocument(_rtf) is { } document)
        {
            Document = document;
            _firstMatch = HighlightRich(document, terms);
        }
        if (IsLoaded) Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, ScrollToFirstMatch);
    }

    /// <summary>Selects and repaints the selection (<see cref="SelectionPaint"/>).</summary>
    private void SelectRange(TextPointer anchor, TextPointer active)
    {
        Selection.Select(anchor, active);
        _paint?.InvalidateVisual();
    }

    // ---- documents ----

    private FlowDocument PlainDocument(IReadOnlyList<TextSpan> highlights)
    {
        var document = new FlowDocument { PagePadding = new Thickness(8, 6, 8, 4), Background = Brushes.Transparent };
        document.SetResourceReference(FlowDocument.ForegroundProperty, "TextBrush");
        if (_monospace) document.FontFamily = new FontFamily("Cascadia Mono, Consolas, Courier New");
        else document.FontFamily = FontFamily;
        document.FontSize = FontSize;
        for (int i = 0; i < _lines.Count; i++)
        {
            var paragraph = new Paragraph { Margin = new Thickness(0), Tag = i };
            foreach (var run in PreviewText.Runs(_lines[i], highlights))
            {
                // No-break spaces (common in text copied from web pages) shown as spaces, so long lines wrap; the same
                // length, so a selection still copies the entry's own characters.
                var r = new Run(_text!.Substring(run.Start, run.Length).Replace('\u00A0', ' '));
                if (run.Highlighted)
                {
                    Mark(r);
                    _firstMatch ??= r.ContentStart;
                }
                paragraph.Inlines.Add(r);
            }
            document.Blocks.Add(paragraph);
        }
        if (!_wrap)
        {
            document.PageWidth = WidestLine(document) + 24;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        }
        return document;
    }

    private static void Mark(TextElement element)
    {
        element.FontWeight = FontWeights.Bold;
        element.SetResourceReference(TextElement.ForegroundProperty, "MatchBrush");
    }

    private double WidestLine(FlowDocument document)
    {
        var typeface = new Typeface(document.FontFamily, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        double dip = VisualTreeHelper.GetDpi(this).PixelsPerDip, widest = 0;
        foreach (var line in _lines)
        {
            if (line.Length == 0) continue;
            var formatted = new FormattedText(_text!.Substring(line.Start, line.Length), CultureInfo.CurrentUICulture,
                FlowDirection.LeftToRight, typeface, document.FontSize, Brushes.Black, dip);
            widest = Math.Max(widest, formatted.WidthIncludingTrailingWhitespace);
        }
        return widest + document.PagePadding.Left + document.PagePadding.Right;
    }

    /// <summary>WPF's own RTF reader (no scripts; pictures only from inside the RTF); null when it can't be read.</summary>
    private static FlowDocument? RtfDocument(byte[] rtf)
    {
        try
        {
            var document = new FlowDocument { PagePadding = new Thickness(10), Background = Brushes.White, Foreground = Brushes.Black };
            new TextRange(document.ContentStart, document.ContentEnd).Load(new System.IO.MemoryStream(rtf), DataFormats.Rtf);
            return document;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.IO.IOException or NotSupportedException)
        {
            Log.Info($"preview: the RTF couldn't be read ({e.GetType().Name})");
            return null;
        }
    }

    /// <summary>The words in an RTF page: its text runs searched as one text (a line break between paragraphs), the
    /// ranges found formatted as matches. Returns where the first one starts.</summary>
    private static TextPointer? HighlightRich(FlowDocument document, SearchTerms terms)
    {
        var flat = new System.Text.StringBuilder();
        var pieces = new List<(TextPointer Start, int At, int Length)>();
        for (var p = document.ContentStart; p is not null; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            var context = p.GetPointerContext(LogicalDirection.Forward);
            if (context == TextPointerContext.Text)
            {
                var run = p.GetTextInRun(LogicalDirection.Forward);
                pieces.Add((p, flat.Length, run.Length));
                flat.Append(run);
            }
            else if (context == TextPointerContext.ElementEnd && p.GetAdjacentElement(LogicalDirection.Forward) is Paragraph) flat.Append('\n');
        }
        var spans = PreviewHighlights.Find(flat.ToString(), terms);
        // Formatting changes the document's pointers, so the ranges are found first and applied from the end.
        var ranges = new List<TextRange>();
        foreach (var span in spans)
        {
            if (At(pieces, span.Start, false) is { } start && At(pieces, span.End, true) is { } end) ranges.Add(new TextRange(start, end));
        }
        var brush = Application.Current?.TryFindResource("MatchBrush") as Brush ?? Brushes.DarkOrange;
        for (int i = ranges.Count - 1; i >= 0; i--)
        {
            ranges[i].ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
            ranges[i].ApplyPropertyValue(TextElement.ForegroundProperty, brush);
        }
        // TextPointers follow the edits, so the first range's start is still where its words are.
        return ranges.Count > 0 ? ranges[0].Start : null;
    }

    private static TextPointer? At(List<(TextPointer Start, int At, int Length)> pieces, int offset, bool end)
    {
        foreach (var piece in pieces)
            if (offset >= piece.At && (end ? offset <= piece.At + piece.Length : offset < piece.At + piece.Length))
                return piece.Start.GetPositionAtOffset(offset - piece.At);
        return null;
    }

    // ---- positions ----

    /// <summary>The characters from the start of <paramref name="paragraph"/> to <paramref name="pointer"/>.</summary>
    private static int CharsBefore(Paragraph paragraph, TextPointer pointer) =>
        pointer.CompareTo(paragraph.ContentStart) <= 0 ? 0 : new TextRange(paragraph.ContentStart, pointer).Text.Length;

    /// <summary>The position <paramref name="chars"/> characters into <paramref name="paragraph"/>'s text.</summary>
    private static TextPointer PointerIn(Paragraph paragraph, int chars)
    {
        for (var p = paragraph.ContentStart; p is not null && p.CompareTo(paragraph.ContentEnd) < 0; p = p.GetNextContextPosition(LogicalDirection.Forward))
        {
            if (p.GetPointerContext(LogicalDirection.Forward) != TextPointerContext.Text) continue;
            int length = p.GetTextRunLength(LogicalDirection.Forward);
            if (chars <= length) return p.GetPositionAtOffset(chars);
            chars -= length;
        }
        return paragraph.ContentEnd;
    }

    /// <summary>A plain-text position as a source offset.</summary>
    private int SourceOffset(TextPointer pointer)
    {
        if (pointer.Paragraph is { Tag: int line } paragraph) return PreviewText.SourceOffset(_lines, line, CharsBefore(paragraph, pointer));
        return pointer.CompareTo(Document.ContentStart) <= 0 || Document.Blocks.Count == 0 ? 0 : _text!.Length;
    }

    /// <summary>A source offset as a plain-text position.</summary>
    private TextPointer PointerAt(int offset)
    {
        int line = 0;
        while (line + 1 < _lines.Count && offset > _lines[line].End) line++;
        var paragraph = Document.Blocks.ElementAtOrDefault(line) as Paragraph;
        return paragraph is null ? Document.ContentEnd : PointerIn(paragraph, Math.Clamp(offset - _lines[line].Start, 0, _lines[line].Length));
    }

    // ---- the mouse ----

    protected override void OnPreviewMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonDown(e);
        if (InScrollBar(e.OriginalSource as DependencyObject)) return;
        var at = GetPositionFromPoint(e.GetPosition(this), snapToText: true);
        if (at is null) return;
        e.Handled = true;
        if (e.ClickCount >= 2 && at.Paragraph is { } paragraph)
        {
            var text = new TextRange(paragraph.ContentStart, paragraph.ContentEnd).Text;
            var span = e.ClickCount == 2 ? PreviewText.WordAt(text, CharsBefore(paragraph, at)) : new TextSpan(0, text.Length);
            var start = PointerIn(paragraph, span.Start);
            _anchor = start;
            SelectRange(start, PointerIn(paragraph, span.End));
            SelectionMade?.Invoke();
            return;
        }
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) && _anchor is not null) SelectRange(_anchor, at);
        else
        {
            _anchor = at;
            SelectRange(at, at);
        }
        _dragging = CaptureMouse();
    }

    protected override void OnPreviewMouseMove(MouseEventArgs e)
    {
        base.OnPreviewMouseMove(e);
        if (!_dragging || _anchor is null) return;
        e.Handled = true;
        var point = e.GetPosition(this);
        // Past an edge: scroll that way, so a drag can select more than is in sight.
        if (_scroller is { } s)
        {
            if (point.Y < 0) s.LineUp();
            else if (point.Y > ActualHeight) s.LineDown();
            if (!_wrap && point.X < 0) s.LineLeft();
            else if (!_wrap && point.X > ActualWidth) s.LineRight();
        }
        var clamped = new Point(Math.Clamp(point.X, 0, Math.Max(0, ActualWidth - 1)), Math.Clamp(point.Y, 0, Math.Max(0, ActualHeight - 1)));
        if (GetPositionFromPoint(clamped, snapToText: true) is { } at) SelectRange(_anchor, at);
    }

    protected override void OnPreviewMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnPreviewMouseLeftButtonUp(e);
        if (!_dragging) return;
        _dragging = false;
        ReleaseMouseCapture();
        e.Handled = true;
        SelectionMade?.Invoke();
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _dragging = false;
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (_scroller is not { } s) return;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
        {
            s.ScrollToHorizontalOffset(s.HorizontalOffset - e.Delta / 2.0);
            e.Handled = true;
        }
    }

    // ---- helpers ----

    /// <summary>The first match brought into sight when it's below (or right of) the visible part.</summary>
    private void ScrollToFirstMatch()
    {
        if (_scroller is not { } s || _phrase.Length == 0 || FirstMatch() is not { } start) return;
        var rect = start.GetCharacterRect(LogicalDirection.Forward);
        if (rect.IsEmpty) return;
        if (rect.Bottom > s.ViewportHeight || rect.Top < 0) s.ScrollToVerticalOffset(Math.Max(0, s.VerticalOffset + rect.Top - s.ViewportHeight / 3));
        if (!_wrap && (rect.Right > s.ViewportWidth || rect.Left < 0)) s.ScrollToHorizontalOffset(Math.Max(0, s.HorizontalOffset + rect.Left - 24));
    }

    private TextPointer? FirstMatch() => _firstMatch;

    /// <summary>The selection's rectangles, one per visual line, in this view's coordinates.</summary>
    private IEnumerable<Rect> SelectionRects()
    {
        if (Selection.IsEmpty) yield break;
        var end = Selection.End;
        var at = Selection.Start;
        for (int guard = 0; guard < 5000 && at.CompareTo(end) < 0; guard++)
        {
            var next = at.GetLineStartPosition(1, out int moved);
            bool last = moved == 0 || next is null || next.CompareTo(end) >= 0 || next.CompareTo(at) <= 0;
            var from = at.GetCharacterRect(LogicalDirection.Forward);
            // The line's end: the selection's end on its last line; otherwise the position just before the next line
            // starts (the last character's right edge, or the paragraph's end), read forward so it stays on this line.
            var to = last ? end.GetCharacterRect(LogicalDirection.Backward)
                : (next!.GetNextInsertionPosition(LogicalDirection.Backward) ?? next).GetCharacterRect(LogicalDirection.Forward);
            if (!last && Math.Abs(to.Top - from.Top) > from.Height / 2) to = next!.GetCharacterRect(LogicalDirection.Backward);
            if (!from.IsEmpty && !to.IsEmpty)
            {
                // A selection that runs on past the line's end shows a little of the break, as editors do.
                double right = Math.Max(to.Right, from.Left) + (last ? 0 : 4);
                yield return new Rect(from.Left, from.Top, Math.Max(1, right - from.Left), Math.Max(from.Height, 1));
            }
            if (last) yield break;
            at = next!;
        }
    }

    /// <summary>Paints the selection (WPF paints it only in a text box that has had keyboard focus).</summary>
    private sealed class SelectionPaint : Adorner
    {
        private readonly PreviewTextView _view;

        public SelectionPaint(PreviewTextView view) : base(view)
        {
            _view = view;
            IsHitTestVisible = false;
        }

        protected override void OnRender(DrawingContext dc)
        {
            if (_view.Selection.IsEmpty) return;
            var brush = (_view.TryFindResource("AccentBrush") as Brush ?? Brushes.SteelBlue).Clone();
            brush.Opacity = 0.42;
            brush.Freeze();
            dc.PushClip(new RectangleGeometry(new Rect(_view.RenderSize)));
            foreach (var rect in _view.SelectionRects()) dc.DrawRectangle(brush, null, rect);
            dc.Pop();
        }
    }

    private static bool InScrollBar(DependencyObject? element)
    {
        for (; element is not null; element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is ScrollBar) return true;
            if (element is PreviewTextView) return false;
        }
        return false;
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) return found;
            if (Find<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>Thin dark scroll bars (a thumb only), as in the settings window, both ways.</summary>
    private static readonly Lazy<Style> ThinScrollBars = new(() => (Style)System.Windows.Markup.XamlReader.Parse("""
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
               TargetType="ScrollBar">
          <Style.Resources>
            <ControlTemplate x:Key="Thumb" TargetType="Thumb">
              <Border x:Name="Bar" Background="{DynamicResource EdgeStrongBrush}"/>
              <ControlTemplate.Triggers>
                <Trigger Property="IsMouseOver" Value="True">
                  <Setter TargetName="Bar" Property="Background" Value="{DynamicResource MutedBrush}"/>
                </Trigger>
              </ControlTemplate.Triggers>
            </ControlTemplate>
          </Style.Resources>
          <Setter Property="Background" Value="Transparent"/>
          <Setter Property="Width" Value="10"/>
          <Setter Property="MinWidth" Value="10"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ScrollBar">
                <Track Name="PART_Track" IsDirectionReversed="True" Margin="2">
                  <Track.Thumb><Thumb Template="{DynamicResource Thumb}"/></Track.Thumb>
                </Track>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
          <Style.Triggers>
            <Trigger Property="Orientation" Value="Horizontal">
              <Setter Property="Width" Value="Auto"/>
              <Setter Property="MinWidth" Value="0"/>
              <Setter Property="Height" Value="10"/>
              <Setter Property="MinHeight" Value="10"/>
              <Setter Property="Template">
                <Setter.Value>
                  <ControlTemplate TargetType="ScrollBar">
                    <Track Name="PART_Track" Margin="2">
                      <Track.Thumb><Thumb Template="{DynamicResource Thumb}"/></Track.Thumb>
                    </Track>
                  </ControlTemplate>
                </Setter.Value>
              </Setter>
            </Trigger>
          </Style.Triggers>
        </Style>
        """));
}
