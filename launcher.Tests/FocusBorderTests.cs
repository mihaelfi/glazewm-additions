using System.Text;

namespace GlazeLauncher.Tests;

/// <summary>The focused-window border (FocusBorder.cs): where the ring goes, how it's painted, when it shows, its settings,
/// and where the focus and the colour come from.</summary>
public sealed class FocusBorderTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    private static readonly PixelRect Monitor = new(0, 0, 1920, 1080);

    private static FocusBorderLayout Ring(PixelRect frame, int thickness = 3, int radius = 0) =>
        FocusBorderLayout.For(frame, Monitor, thickness, radius, maximized: false)!;

    [Fact]
    public void The_ring_surrounds_the_window_in_four_strips()
    {
        var ring = Ring(new PixelRect(100, 200, 900, 700), thickness: 3, radius: 8);

        Assert.Equal(new PixelRect(97, 197, 903, 703), ring.Outer);
        // Top and bottom hold the corners (thickness + radius tall); the sides fill between them.
        Assert.Equal(new PixelRect(97, 197, 903, 208), ring.Pieces[FocusBorderLayout.Top]!.Value.Screen);
        Assert.Equal(new PixelRect(97, 692, 903, 703), ring.Pieces[FocusBorderLayout.Bottom]!.Value.Screen);
        Assert.Equal(new PixelRect(97, 208, 100, 692), ring.Pieces[FocusBorderLayout.Left]!.Value.Screen);
        Assert.Equal(new PixelRect(900, 208, 903, 692), ring.Pieces[FocusBorderLayout.Right]!.Value.Screen);
        Assert.Equal(new PixelRect(0, 0, 806, 11), ring.Pieces[FocusBorderLayout.Top]!.Value.Source);
    }

    [Fact]
    public void The_ring_is_cut_at_the_monitor_edge_so_it_never_shows_on_the_next_monitor()
    {
        var ring = Ring(new PixelRect(1000, 1, 1919, 700), thickness: 4);

        var top = ring.Pieces[FocusBorderLayout.Top]!.Value;
        // The window starts 1 px below the monitor's top: only the strip's last row is on the monitor.
        Assert.Equal(new PixelRect(996, 0, 1920, 1), top.Screen);
        Assert.Equal(new PixelRect(0, 3, 924, 4), top.Source);
        Assert.Equal(new PixelRect(1919, 1, 1920, 700), ring.Pieces[FocusBorderLayout.Right]!.Value.Screen);
    }

    [Fact]
    public void A_strip_entirely_off_the_monitor_is_hidden()
    {
        var ring = Ring(new PixelRect(0, 100, 900, 700));

        Assert.Null(ring.Pieces[FocusBorderLayout.Left]);
        Assert.NotNull(ring.Pieces[FocusBorderLayout.Right]);
    }

    [Fact]
    public void A_window_on_a_monitor_to_the_left_keeps_negative_coordinates()
    {
        var left = new PixelRect(-2560, 0, 0, 1440);
        var ring = FocusBorderLayout.For(new PixelRect(-2500, 60, -1300, 1400), left, 3, 0, maximized: false)!;

        Assert.Equal(new PixelRect(-2503, 57, -1297, 1403), ring.Outer);
    }

    [Fact]
    public void No_ring_for_fullscreen_maximized_or_empty_windows()
    {
        Assert.Null(FocusBorderLayout.For(new PixelRect(0, 0, 1920, 1080), Monitor, 3, 8, maximized: false));
        Assert.Null(FocusBorderLayout.For(new PixelRect(-8, -8, 1928, 1088), Monitor, 3, 8, maximized: false));
        Assert.Null(FocusBorderLayout.For(new PixelRect(0, 0, 1920, 1040), Monitor, 3, 8, maximized: true));
        Assert.Null(FocusBorderLayout.For(new PixelRect(500, 500, 500, 800), Monitor, 3, 8, maximized: false));
    }

    [Fact]
    public void The_radius_is_at_most_half_the_windows_shorter_side()
    {
        Assert.Equal(10, Ring(new PixelRect(100, 100, 120, 400), radius: 24).Radius);
    }

    private static uint Alpha(uint pixel) => pixel >> 24;

    [Fact]
    public void Square_corners_are_solid_and_the_hole_is_empty()
    {
        var ring = Ring(new PixelRect(100, 100, 200, 200), thickness: 3, radius: 0);
        var top = ring.Pieces[FocusBorderLayout.Top]!.Value;
        var pixels = ring.Paint(top.Source, 0xFF8DBCFF);

        Assert.Equal(3, top.Source.Height);
        Assert.Equal(0xFF8DBCFFu, pixels[0]); // the very corner
        Assert.All(pixels, p => Assert.Equal(0xFF8DBCFFu, p)); // the whole top strip is border
        var left = ring.Pieces[FocusBorderLayout.Left]!.Value;
        Assert.All(ring.Paint(left.Source, 0xFF8DBCFF), p => Assert.Equal(0xFF8DBCFFu, p));
    }

    [Fact]
    public void Rounded_corners_are_transparent_outside_the_curve_and_anti_aliased_on_it()
    {
        var ring = Ring(new PixelRect(100, 100, 300, 300), thickness: 3, radius: 8);
        var top = ring.Pieces[FocusBorderLayout.Top]!.Value;
        var pixels = ring.Paint(top.Source, 0xFFFFFFFF);
        int w = top.Source.Width;
        uint At(int x, int y) => pixels[y * w + x];

        Assert.Equal(11, top.Source.Height);
        Assert.Equal(0u, Alpha(At(0, 0)));               // outside the outer curve
        Assert.Equal(255u, Alpha(At(w / 2, 1)));         // the straight top edge
        Assert.Equal(0u, Alpha(At(w / 2, 5)));           // below it: the window's own area
        Assert.Equal(0u, Alpha(At(7, 7)));               // inside the inner curve (under the window's corner)
        // Somewhere along the outer curve a pixel is partly covered: the edge is smoothed, not stepped.
        Assert.Contains(Enumerable.Range(0, 6).SelectMany(y => Enumerable.Range(0, 6).Select(x => Alpha(At(x, y)))),
            a => a is > 0 and < 255);
        // Left/right mirror: the top-right corner matches the top-left.
        Assert.Equal(At(1, 2), At(w - 2, 2));
    }

    [Fact]
    public void A_see_through_colour_is_premultiplied()
    {
        var ring = Ring(new PixelRect(100, 100, 200, 200), thickness: 2, radius: 0);
        var top = ring.Pieces[FocusBorderLayout.Top]!.Value;

        uint pixel = ring.Paint(top.Source, 0x80FF0000)[10];

        Assert.Equal(0x80u, Alpha(pixel));
        Assert.Equal(0x80u, (pixel >> 16) & 0xFF); // red at half strength
        Assert.Equal(0u, pixel & 0xFFFF);
    }

    [Theory]
    [InlineData(3, 96u, 3)]
    [InlineData(3, 144u, 5)]
    [InlineData(3, 120u, 4)]
    [InlineData(1, 96u, 1)]
    [InlineData(1, 0u, 1)]
    public void The_width_follows_the_monitors_scaling(int widthDip, uint dpi, int expected) =>
        Assert.Equal(expected, FocusBorderLayout.ThicknessFor(widthDip, dpi));

    [Fact]
    public void The_radius_follows_the_monitors_scaling_and_may_be_zero()
    {
        Assert.Equal(12, FocusBorderLayout.Scale(8, 144));
        Assert.Equal(0, FocusBorderLayout.Scale(0, 144));
    }

    [Theory]
    [InlineData("#8dbcff", 0xFF8DBCFFu)]
    [InlineData("8dbcff", 0xFF8DBCFFu)]
    [InlineData("#FF0000", 0xFFFF0000u)]
    [InlineData("#00ff0080", 0x8000FF00u)]
    public void Colours_become_ARGB(string text, uint expected) =>
        Assert.Equal(expected, FocusBorderSettings.ParseColor(text));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#abc")]
    [InlineData("#zzzzzz")]
    [InlineData("red")]
    public void Anything_else_is_not_a_colour(string? text) => Assert.Null(FocusBorderSettings.ParseColor(text));

    [Theory]
    [InlineData(0xFF8DBCFFu, "#8dbcff")]
    [InlineData(0x8000FF00u, "#00ff0080")]
    public void Colours_are_written_back_the_same_way(uint argb, string text)
    {
        Assert.Equal(text, FocusBorderSettings.FormatColor(argb));
        Assert.Equal(argb, FocusBorderSettings.ParseColor(text));
    }

    [Fact]
    public void The_colour_is_the_settings_then_GlazeWMs_then_the_default()
    {
        Assert.Equal(0xFFFF0000u, new FocusBorderSettings { Color = "#ff0000" }.Argb("#00ff00"));
        Assert.Equal(0xFF00FF00u, new FocusBorderSettings().Argb("#00ff00"));
        Assert.Equal(FocusBorderSettings.DefaultColor, new FocusBorderSettings().Argb("nonsense"));
        Assert.Equal(FocusBorderSettings.DefaultColor, new FocusBorderSettings().Argb(null));
    }

    [Fact]
    public void Settings_default_to_on_with_round_corners_and_hand_edits_are_cleaned()
    {
        var defaults = new LauncherSettings().FocusBorder;
        Assert.True(defaults.Enabled);
        Assert.Equal(8, defaults.CornerRadius);
        Assert.Equal(3, defaults.Width);

        var store = TestData.Settings(_dir, """{ "focusBorder": { "enabled": false, "width": 40, "cornerRadius": 99, "color": " #123456 " } }""");
        Assert.False(store.Current.FocusBorder.Enabled);
        Assert.Equal(FocusBorderSettings.MaxWidth, store.Current.FocusBorder.Width);
        Assert.Equal(FocusBorderSettings.MaxRadius, store.Current.FocusBorder.CornerRadius);
        Assert.Equal("#123456", store.Current.FocusBorder.Color);

        store = TestData.Settings(_dir, """{ "focusBorder": { "width": 0, "cornerRadius": -3 } }""");
        Assert.True(store.Current.FocusBorder.Enabled);
        Assert.Equal(FocusBorderSettings.MinWidth, store.Current.FocusBorder.Width);
        Assert.Equal(0, store.Current.FocusBorder.CornerRadius);

        store = TestData.Settings(_dir, """{ "focusBorder": null }""");
        Assert.True(store.Current.FocusBorder.Enabled);
    }

    private static string FocusEvent(string container) =>
        $$"""{"messageType":"event_subscription","data":{"eventType":"focus_changed","focusedContainer":{{container}}},"subscriptionId":"s"}""";

    [Fact]
    public void GlazeWMs_focus_event_gives_the_window_handle_at_once()
    {
        var glaze = new GlazeClient();
        var seen = new List<long>();
        glaze.FocusChanged += seen.Add;

        glaze.Dispatch(Encoding.UTF8.GetBytes(FocusEvent("""{"type":"window","id":"w1","handle":132456,"state":{"type":"tiling"}}""")));
        glaze.Dispatch(Encoding.UTF8.GetBytes(FocusEvent("""{"type":"workspace","id":"ws","name":"12"}""")));

        Assert.Equal([132456L, 0L], seen);
    }

    [Fact]
    public void GlazeWMs_border_colour_is_read_from_its_config()
    {
        var path = _dir.File("config.yaml");
        File.WriteAllText(path, """
            gaps:
              inner_gap: '20px'
            window_effects:
              focused_window:
                border:
                  enabled: true
                  color: '#a1b2c3'
            """);
        Assert.Equal("#a1b2c3", FocusBorder.GlazeBorderColor(path));

        File.WriteAllText(path, "window_effects:\n  other_windows: {}\n");
        Assert.Null(FocusBorder.GlazeBorderColor(path));
        File.WriteAllText(path, "window_effects: [unclosed\n");
        Assert.Null(FocusBorder.GlazeBorderColor(path));
        Assert.Null(FocusBorder.GlazeBorderColor(_dir.File("missing.yaml")));
    }
}
