namespace GlazeLauncher;

/// <summary>
/// The large image view's zoom and pan (<see cref="ImageViewWindow"/>), pure: <see cref="Scale"/> is DIPs per image pixel
/// and (<see cref="X"/>, <see cref="Y"/>) where the image's top-left corner is in the view, in DIPs. 1:1 means one image
/// pixel per screen pixel (<see cref="OneToOne"/>, so it depends on the DPI); fit shrinks a large image to the view and
/// shows a small one at 1:1. An image smaller than the view on an axis is centred there; a larger one can be panned but
/// never past its edges.
/// </summary>
internal readonly record struct ImageZoom(double Scale, double X, double Y)
{
    public const double MinScale = 0.02, MaxScale = 32, Step = 1.25;

    /// <summary>The scale that shows one image pixel per screen pixel at <paramref name="dpiScale"/> (1 at 96 DPI).</summary>
    public static double OneToOne(double dpiScale) => 1 / (dpiScale > 0 ? dpiScale : 1);

    /// <summary>The scale that fits a <paramref name="width"/>×<paramref name="height"/> image in the view, at most 1:1.</summary>
    public static double FitScale(int width, int height, double viewWidth, double viewHeight, double dpiScale)
    {
        double one = OneToOne(dpiScale);
        if (width <= 0 || height <= 0 || viewWidth <= 0 || viewHeight <= 0) return one;
        return Math.Clamp(Math.Min(one, Math.Min(viewWidth / width, viewHeight / height)), MinScale, MaxScale);
    }

    public static ImageZoom Fit(int width, int height, double viewWidth, double viewHeight, double dpiScale) =>
        new ImageZoom(FitScale(width, height, viewWidth, viewHeight, dpiScale), 0, 0).Bounded(width, height, viewWidth, viewHeight);

    /// <summary>The zoom as a percentage of 1:1 (100 = actual size).</summary>
    public int Percent(double dpiScale) => (int)Math.Round(Scale / OneToOne(dpiScale) * 100);

    /// <summary>Zoomed to <paramref name="scale"/> keeping the image point under (<paramref name="atX"/>,
    /// <paramref name="atY"/>) where it is.</summary>
    public ImageZoom ZoomTo(double scale, double atX, double atY, int width, int height, double viewWidth, double viewHeight)
    {
        scale = Math.Clamp(scale, MinScale, MaxScale);
        double imageX = (atX - X) / Scale, imageY = (atY - Y) / Scale;
        return new ImageZoom(scale, atX - imageX * scale, atY - imageY * scale).Bounded(width, height, viewWidth, viewHeight);
    }

    /// <summary>One step in (<paramref name="steps"/> &gt; 0) or out, around a point.</summary>
    public ImageZoom Zoom(int steps, double atX, double atY, int width, int height, double viewWidth, double viewHeight) =>
        ZoomTo(Scale * Math.Pow(Step, steps), atX, atY, width, height, viewWidth, viewHeight);

    public ImageZoom Pan(double dx, double dy, int width, int height, double viewWidth, double viewHeight) =>
        (this with { X = X + dx, Y = Y + dy }).Bounded(width, height, viewWidth, viewHeight);

    /// <summary>Centred on an axis where the image is smaller than the view; elsewhere kept from showing past its edge.</summary>
    public ImageZoom Bounded(int width, int height, double viewWidth, double viewHeight) =>
        this with { X = Axis(X, width * Scale, viewWidth), Y = Axis(Y, height * Scale, viewHeight) };

    private static double Axis(double at, double size, double view) =>
        size <= view ? (view - size) / 2 : Math.Clamp(at, view - size, 0);
}
