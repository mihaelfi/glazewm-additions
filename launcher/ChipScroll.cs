namespace GlazeLauncher;

/// <summary>The scope chip row's scrolling (pure, so it's testable): where to scroll so a chip shows, which edges have
/// chips hidden behind them, and how far a wheel notch moves.</summary>
internal static class ChipScroll
{
    /// <summary>Space kept between the shown chip and an edge, so the edge's fade never covers it.</summary>
    public const double EdgeMargin = 28;
    /// <summary>Pixels per wheel notch (120 units).</summary>
    public const double WheelStep = 60;

    /// <summary>The horizontal offset that shows a chip at <paramref name="left"/> (in the row's content) of
    /// <paramref name="width"/>, moving as little as possible from <paramref name="offset"/>. Clamped to the scrollable
    /// range, so a row that fits always stays at 0.</summary>
    public static double OffsetToShow(double left, double width, double offset, double viewport, double extent, double margin = EdgeMargin)
    {
        double max = Math.Max(0, extent - viewport);
        if (max <= 0) return 0;
        double wanted = offset;
        if (left - margin < offset || width + 2 * margin > viewport) wanted = left - margin;
        else if (left + width + margin > offset + viewport) wanted = left + width + margin - viewport;
        return Math.Clamp(wanted, 0, max);
    }

    /// <summary>Whether chips are hidden past the left and the right edge.</summary>
    public static (bool Left, bool Right) Hidden(double offset, double viewport, double extent) =>
        (offset > 0.5, offset + viewport < extent - 0.5);

    /// <summary>The offset after a wheel turn (<paramref name="delta"/> as WPF reports it: positive is away from the user,
    /// which scrolls back towards the start).</summary>
    public static double AfterWheel(double offset, int delta, double viewport, double extent) =>
        Math.Clamp(offset - delta / 120.0 * WheelStep, 0, Math.Max(0, extent - viewport));
}
