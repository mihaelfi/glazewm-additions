namespace GlazeLauncher.Tests;

/// <summary>The clipboard preview's selectable text (<see cref="PreviewText"/>), its search highlights
/// (<see cref="PreviewHighlights"/>) and the large image view's zoom (<see cref="ImageZoom"/>).</summary>
public class PreviewTextTests
{
    [Fact]
    public void Lines_keep_each_line_break_so_a_selection_copies_the_entrys_own_characters()
    {
        const string text = "one\r\ntwo\n\nthree";
        var lines = PreviewText.Lines(text);
        Assert.Equal([new PreviewLine(0, 3, 2), new PreviewLine(5, 3, 1), new PreviewLine(9, 0, 1), new PreviewLine(10, 5, 0)], lines);

        // From "ne" on line 0 to "th" on line 3: the CRLF, the LF and the empty line come along as they were.
        int from = PreviewText.SourceOffset(lines, 0, 1), to = PreviewText.SourceOffset(lines, 3, 2);
        Assert.Equal("ne\r\ntwo\n\nth", PreviewText.Selected(text, from, to));
        Assert.Equal("ne\r\ntwo\n\nth", PreviewText.Selected(text, to, from));   // dragged upwards
        // A point past a line's end is its end (no half a line break).
        Assert.Equal(3, PreviewText.SourceOffset(lines, 0, 99));
        Assert.Equal([new PreviewLine(0, 0, 0)], PreviewText.Lines(""));
    }

    [Fact]
    public void Double_click_takes_a_word_and_triple_click_a_line()
    {
        const string text = "let x_1 = foo(bar);\r\nnext line";
        Assert.Equal("x_1", Span(text, PreviewText.WordAt(text, 5)));
        Assert.Equal("foo", Span(text, PreviewText.WordAt(text, 11)));
        Assert.Equal("(", Span(text, PreviewText.WordAt(text, 13)));
        Assert.Equal(" ", Span(text, PreviewText.WordAt(text, 7)));
        // At a line's end: the last word of that line, never the line break.
        Assert.Equal(");", Span(text, PreviewText.WordAt(text, 19)));
        Assert.Equal("line", Span(text, PreviewText.WordAt(text, text.Length)));
        Assert.Equal("ünïcode", Span("ünïcode word", PreviewText.WordAt("ünïcode word", 2)));

        Assert.Equal("let x_1 = foo(bar);", Span(text, PreviewText.LineAt(text, 4)));
        Assert.Equal("let x_1 = foo(bar);", Span(text, PreviewText.LineAt(text, 20)));   // on the \n of the CRLF
        Assert.Equal("next line", Span(text, PreviewText.LineAt(text, 22)));
    }

    private static string Span(string text, TextSpan span) => text.Substring(span.Start, span.Length);

    [Fact]
    public void Highlights_follow_the_clipboard_searchs_rules()
    {
        const string text = "Deploy the build. Then deploy\nthe BUILD again";
        // The typed text as a phrase, everywhere, any case.
        Assert.Equal([new TextSpan(0, 6), new TextSpan(23, 6)], PreviewHighlights.Find(text, new SearchTerms("deploy")));
        Assert.Equal([new TextSpan(7, 9), new TextSpan(30, 9)], PreviewHighlights.Find(text, new SearchTerms("the build")));
        // The phrase isn't there: each word, wherever it is.
        var words = PreviewHighlights.Find(text, new SearchTerms("again build"));
        Assert.Equal([new TextSpan(11, 5), new TextSpan(34, 5), new TextSpan(40, 5)], words);
        // A single word that isn't there, or nothing typed: nothing.
        Assert.Empty(PreviewHighlights.Find(text, new SearchTerms("zebra")));
        Assert.Empty(PreviewHighlights.Find(text, SearchTerms.Empty));
        // Never thousands of runs.
        Assert.Equal(PreviewHighlights.MaxRanges, PreviewHighlights.Find(new string('a', 5000), new SearchTerms("a")).Count);
    }

    [Fact]
    public void A_line_is_split_into_plain_and_highlighted_runs_even_when_a_match_crosses_lines()
    {
        var line = new PreviewLine(10, 10, 1);
        var runs = PreviewText.Runs(line, [new TextSpan(5, 7), new TextSpan(15, 2), new TextSpan(19, 4)]);
        Assert.Equal([new PreviewRun(10, 2, true), new PreviewRun(12, 3, false), new PreviewRun(15, 2, true), new PreviewRun(17, 2, false),
            new PreviewRun(19, 1, true)], runs);
        Assert.Empty(PreviewText.Runs(new PreviewLine(3, 0, 1), [new TextSpan(0, 10)]));
        // Overlapping words ("ab", "bc") join into one highlight.
        Assert.Equal([new TextSpan(0, 3)], PreviewHighlights.Merge([new TextSpan(1, 2), new TextSpan(0, 2)]));
    }

    [Fact]
    public void Fit_shrinks_a_large_image_and_shows_a_small_one_at_actual_size()
    {
        // 4000×2000 in a 1000×800 view at 96 DPI: a quarter, centred.
        var fit = ImageZoom.Fit(4000, 2000, 1000, 800, 1);
        Assert.Equal(0.25, fit.Scale, 6);
        Assert.Equal((0.0, 150.0), (fit.X, fit.Y));
        // 200×100: actual size, never enlarged; at 150 % DPI, actual size is 1/1.5 DIP per pixel.
        Assert.Equal(1, ImageZoom.Fit(200, 100, 1000, 800, 1).Scale);
        Assert.Equal(1 / 1.5, ImageZoom.Fit(200, 100, 1000, 800, 1.5).Scale, 6);
        Assert.Equal(100, ImageZoom.Fit(200, 100, 1000, 800, 1.5).Percent(1.5));
        Assert.Equal(25, fit.Percent(1));
    }

    [Fact]
    public void Zooming_keeps_the_point_under_the_pointer_and_panning_stops_at_the_edges()
    {
        var fit = ImageZoom.Fit(4000, 2000, 1000, 800, 1);
        // The wheel at (500, 400) (the image's centre): one step in, the centre stays put.
        var zoomed = fit.Zoom(1, 500, 400, 4000, 2000, 1000, 800);
        Assert.Equal(0.25 * ImageZoom.Step, zoomed.Scale, 6);
        Assert.Equal(2000, (500 - zoomed.X) / zoomed.Scale, 6);
        Assert.Equal(1000, (400 - zoomed.Y) / zoomed.Scale, 6);
        // At 1:1 the image is wider and taller than the view: panning can't show past its edges.
        var actual = fit.ZoomTo(ImageZoom.OneToOne(1), 500, 400, 4000, 2000, 1000, 800);
        var far = actual.Pan(100_000, 100_000, 4000, 2000, 1000, 800);
        Assert.Equal((0.0, 0.0), (far.X, far.Y));
        var other = actual.Pan(-100_000, -100_000, 4000, 2000, 1000, 800);
        Assert.Equal((1000.0 - 4000, 800.0 - 2000), (other.X, other.Y));
        // Smaller than the view: stays centred however it's dragged.
        Assert.Equal(fit.Y, fit.Pan(0, 300, 4000, 2000, 1000, 800).Y);
        // Clamped to the limits.
        Assert.Equal(ImageZoom.MaxScale, actual.ZoomTo(1000, 0, 0, 4000, 2000, 1000, 800).Scale);
        Assert.Equal(ImageZoom.MinScale, actual.ZoomTo(0.0001, 0, 0, 4000, 2000, 1000, 800).Scale);
    }
}
