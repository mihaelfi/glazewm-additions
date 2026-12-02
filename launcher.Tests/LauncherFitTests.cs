namespace GlazeLauncher.Tests;

/// <summary>Fitting the launcher to the monitor it opens on: the width setting is the most it gets, small screens get a
/// smaller window, and it always stays inside the work area.</summary>
public sealed class LauncherFitTests
{
    private static PixelRect Full(WmMonitor m) => new(m.X, m.Y, m.X + m.Width, m.Y + m.Height);

    [Fact]
    public void A_1080p_screen_at_100_percent_keeps_the_setting_and_the_old_position()
    {
        var monitor = TestData.Monitor(0);

        var fit = LauncherFit.For(monitor, Full(monitor), 720);

        Assert.Equal(new LauncherPlacement(720, 702, 600, 216), fit);
    }

    [Fact]
    public void A_laptop_screen_at_150_percent_gets_half_its_width_and_65_percent_of_its_height()
    {
        var monitor = new WmMonitor(0, 0, 1920, 1200, 1.5, true);

        var fit = LauncherFit.For(monitor, Full(monitor), 720);

        Assert.Equal(640, fit.Width);
        Assert.Equal(520, fit.MaxHeight, 3);
        Assert.Equal(480, fit.X);
        Assert.Equal(240, fit.Y);
    }

    [Theory]
    [InlineData(600, 600)]
    [InlineData(1200, 640)]
    public void The_width_setting_is_a_maximum(int setting, double expected)
    {
        var monitor = new WmMonitor(0, 0, 1920, 1200, 1.5, true);

        Assert.Equal(expected, LauncherFit.For(monitor, Full(monitor), setting).Width);
    }

    [Fact]
    public void A_large_screen_never_widens_past_the_setting()
    {
        var monitor = new WmMonitor(0, 0, 3840, 2160, 1.0, true);

        Assert.Equal(1200, LauncherFit.For(monitor, Full(monitor), 1200).Width);
    }

    [Fact]
    public void A_taskbar_at_the_top_pushes_the_window_below_it()
    {
        var monitor = new WmMonitor(0, 0, 1280, 300, 1.0, true);

        var fit = LauncherFit.For(monitor, new PixelRect(0, 60, 1280, 300), 720);

        Assert.Equal(60 + 16, fit.Y);
    }

    [Theory]
    [InlineData(0, 0, 1920, 1080, 1.0, 1032)]  // taskbar at the bottom
    [InlineData(0, 0, 1920, 1080, 1.5, 1032)]  // 1080p at 150 %: the old fixed size ran off the bottom
    [InlineData(0, 0, 1920, 1200, 1.5, 1200)]
    [InlineData(0, 0, 1366, 768, 1.25, 728)]
    [InlineData(0, 0, 800, 600, 1.0, 600)]
    [InlineData(-1920, 0, 1920, 1080, 1.0, 1080)]  // left of the primary
    public void The_window_stays_inside_the_work_area(int x, int y, int width, int height, double scale, int workBottom)
    {
        var monitor = new WmMonitor(x, y, width, height, scale, true);
        var work = new PixelRect(x, y, x + width, workBottom);

        var fit = LauncherFit.For(monitor, work, 720);

        Assert.InRange(fit.X, work.Left, work.Right);
        Assert.InRange(fit.X + fit.Width * scale, work.Left, work.Right);
        Assert.InRange(fit.Y, work.Top, work.Bottom);
        Assert.InRange(fit.Y + fit.MaxHeight * scale, work.Top, work.Bottom);
        Assert.Equal(x + (width - (int)Math.Round(fit.Width * scale)) / 2, fit.X);
    }

    [Fact]
    public void An_unknown_work_area_falls_back_to_the_monitor()
    {
        var monitor = new WmMonitor(0, 0, 1920, 1200, 1.5, true);

        Assert.Equal(LauncherFit.For(monitor, Full(monitor), 720), LauncherFit.For(monitor, default, 720));
    }
}
