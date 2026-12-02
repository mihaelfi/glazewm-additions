namespace GlazeLauncher;

/// <summary>A rectangle in physical pixels (a monitor's work area).</summary>
public readonly record struct PixelRect(int Left, int Top, int Right, int Bottom)
{
    public int Width => Right - Left;
    public int Height => Bottom - Top;
}

/// <summary>Where the launcher goes on a monitor and how big it may be: <paramref name="Width"/> and
/// <paramref name="MaxHeight"/> in DIPs, <paramref name="X"/> / <paramref name="Y"/> in physical pixels.</summary>
public readonly record struct LauncherPlacement(double Width, double MaxHeight, int X, int Y);

/// <summary>
/// Fits the launcher to the monitor it opens on. The width setting is the most it gets; on a small screen (a laptop at a high
/// scale) it takes at most half the work area's width (but not under the setting's minimum while there's room) and
/// 65 % of its height, and it always stays inside the work area. Large screens keep the setting's size.
/// </summary>
public static class LauncherFit
{
    public const double MaxWidthShare = 0.5, MaxHeightShare = 0.65;
    /// <summary>Space kept between the launcher and the work area's edges, in DIPs.</summary>
    public const double Margin = 16;
    /// <summary>Below this the list would show no rows at all: a tiny work area gets this much and may overflow.</summary>
    public const double MinHeight = 160;

    public static LauncherPlacement For(WmMonitor monitor, PixelRect workArea, double widthSetting)
    {
        double scale = monitor.Scale > 0 ? monitor.Scale : 1.0;
        var work = workArea.Width > 0 && workArea.Height > 0
            ? workArea
            : new PixelRect(monitor.X, monitor.Y, monitor.X + monitor.Width, monitor.Y + monitor.Height);
        double workWidth = work.Width / scale, workHeight = work.Height / scale;

        double width = Math.Min(widthSetting, Math.Max(LauncherSettings.MinWindowWidth, workWidth * MaxWidthShare));
        width = Math.Max(1, Math.Min(width, workWidth - 2 * Margin));

        int marginPx = (int)Math.Round(Margin * scale);
        int y = Math.Max(monitor.Y + monitor.Height / 5, work.Top + marginPx);
        double maxHeight = Math.Min(workHeight * MaxHeightShare, (work.Bottom - y) / scale - Margin);
        maxHeight = Math.Max(MinHeight, maxHeight);

        int widthPx = (int)Math.Round(width * scale);
        int x = work.Left + (work.Width - widthPx) / 2;
        return new LauncherPlacement(width, maxHeight, x, y);
    }
}
