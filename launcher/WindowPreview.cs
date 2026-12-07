namespace GlazeLauncher;

/// <summary>Something the preview beside the launcher can show: a window (<see cref="PreviewTarget"/>) or a clipboard
/// entry (<see cref="ClipboardPreviewTarget"/>). Compared with <see cref="object.Equals(object, object)"/>, never <c>==</c>.</summary>
internal interface IPreviewSubject;

/// <summary>The window a result's preview shows (<see cref="ResultItem.Preview"/>), and a note when the preview isn't
/// exactly the result (a background tab shows its window's tab in front). With a <paramref name="Picture"/> the preview
/// asks for the item's own picture (a plugin's screenshot of a background tab) and shows it once it comes; until then,
/// or when there is none, the window (<paramref name="Handle"/>, 0 for none).</summary>
internal sealed record PreviewTarget(long Handle, string? Note = null, PreviewPicture? Picture = null) : IPreviewSubject;

/// <summary>An encoded picture (PNG or JPEG) for the preview, and when it was taken (Unix ms; 0 when unknown).</summary>
internal sealed record PreviewImage(byte[] Bytes, long CapturedAt);

/// <summary>
/// A picture of a result that its window doesn't show (a background tab's screenshot), asked for when the row is selected.
/// Equal by <see cref="Key"/>, which should change with the picture (a plugin's <c>capturedAt</c>), so a newer picture is a
/// new target and the shown one is never asked for twice.
/// </summary>
/// <param name="Title">The preview's caption (the item's title).</param>
/// <param name="Source">Who took it (a plugin's or the browser's name), for the caption.</param>
/// <param name="WindowVisible">The item's window is on screen, so a new picture may be taken.</param>
/// <param name="Fetch">Gets the picture; null when there is none.</param>
internal sealed class PreviewPicture(string key, string title, string source, bool windowVisible,
    Func<CancellationToken, Task<PreviewImage?>> fetch) : IEquatable<PreviewPicture>
{
    /// <summary>The largest side, in pixels, of a picture the preview decodes.</summary>
    public const int MaxSide = 4096;

    public string Key { get; } = key;
    public string Title { get; } = title;
    public string Source { get; } = source;
    public bool WindowVisible { get; } = windowVisible;
    public Task<PreviewImage?> Fetch(CancellationToken cancel) => fetch(cancel);

    public bool Equals(PreviewPicture? other) => other is not null && other.Key == Key;
    public override bool Equals(object? obj) => Equals(obj as PreviewPicture);
    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);

    /// <summary>The caption's second line: who sent it and how old it is ("Edge · captured 3 min ago").</summary>
    public static string Age(long capturedAt, DateTimeOffset now)
    {
        if (capturedAt <= 0) return "captured earlier";
        var age = now - DateTimeOffset.FromUnixTimeMilliseconds(capturedAt);
        if (age < TimeSpan.FromMinutes(1)) return "captured just now";
        if (age < TimeSpan.FromHours(1)) return $"captured {(int)age.TotalMinutes} min ago";
        if (age < TimeSpan.FromDays(1)) return $"captured {(int)age.TotalHours} h ago";
        return $"captured {(int)age.TotalDays} d ago";
    }
}

/// <summary>Which window each kind of result previews. Only top-level windows can be previewed (DWM thumbnails), so a
/// tab previews its window, which shows the tab in front.</summary>
internal static class PreviewTargets
{
    public const string BackgroundTabNote = "Background tab: shows the tab in front";

    public static PreviewTarget? ForWindow(long handle) => handle != 0 ? new PreviewTarget(handle) : null;

    public static PreviewTarget? ForWindow(WmWindow? window) => window is null ? null : ForWindow(window.Handle);

    /// <summary>A browser or Explorer tab: its window, with a note unless it's the window's tab in front. A background tab
    /// with a <paramref name="picture"/> (its own screenshot) shows that once it's loaded.</summary>
    public static PreviewTarget? ForTab(WmWindow host, bool isActive, PreviewPicture? picture = null) =>
        host.Handle == 0 ? null : new PreviewTarget(host.Handle, isActive ? null : BackgroundTabNote, isActive ? null : picture);

    /// <summary>A running app: the window Enter focuses (<see cref="Actions.NextAppWindow"/>); none when it isn't running.</summary>
    public static PreviewTarget? ForApp(IReadOnlyList<WmWindow> running, WmSnapshot wm)
    {
        if (running.Count == 0) return null;
        var window = Actions.NextAppWindow(running, wm);
        if (window.Handle == 0) return null;
        return new PreviewTarget(window.Handle, running.Count > 1 ? $"1 of {running.Count} windows: the one Enter focuses" : null);
    }

    /// <summary>A plugin item: the managed window its <c>window</c> reference resolved to, else the handle it named. An item
    /// that isn't in front in its window but has a <paramref name="picture"/> asks for it, showing its window meanwhile.</summary>
    public static PreviewTarget? ForPlugin(WmWindow? resolved, WindowRef? reference, PreviewPicture? picture = null, bool front = false)
    {
        var window = ForWindow(resolved) ?? (reference?.Hwnd is { } hwnd ? ForWindow(hwnd) : null);
        if (picture is null || front) return window;
        return new PreviewTarget(window?.Handle ?? 0, window is null ? null : BackgroundTabNote, picture);
    }
}

/// <summary>Where the preview goes relative to the launcher.</summary>
internal enum PreviewSide { Right, Left, Below }

/// <summary>The preview window's rectangle on screen and the thumbnail's inside it, all in physical pixels.</summary>
internal readonly record struct PreviewPlacement(PreviewSide Side, int X, int Y, int Width, int Height,
    int ThumbLeft, int ThumbTop, int ThumbWidth, int ThumbHeight);

/// <summary>
/// Fits the window preview beside the launcher: the preferred side (right in <c>auto</c>), then the other side, then below;
/// none when nothing fits. Its width is the setting at most and shrinks down to <see cref="PreviewSettings.MinWidth"/> before
/// the next place is tried; its height follows the window's shape (a caption line on top), top-aligned with the launcher
/// on the sides; it always stays inside the work area.
/// </summary>
internal static class PreviewFit
{
    /// <summary>Space between the launcher and the preview, in DIPs.</summary>
    public const double Gap = 10;
    /// <summary>The frame around the thumbnail and the caption above it, in DIPs.</summary>
    public const double Pad = 8, CaptionHeight = 40;
    /// <summary>A shorter thumbnail isn't worth showing.</summary>
    public const double MinThumbHeight = 90;
    /// <summary>Height / width of very wide or very tall windows is kept within these.</summary>
    public const double MinAspect = 0.3, MaxAspect = 1.6;
    /// <summary>The shape used when DWM doesn't report the window's size.</summary>
    public const double DefaultAspect = 10.0 / 16;

    public static IReadOnlyList<PreviewSide> Order(string position) => position switch
    {
        PreviewSettings.Right => [PreviewSide.Right],
        PreviewSettings.Left => [PreviewSide.Left],
        PreviewSettings.Below => [PreviewSide.Below],
        _ => [PreviewSide.Right, PreviewSide.Left, PreviewSide.Below],
    };

    /// <param name="launcher">The launcher's window rectangle (px).</param>
    /// <param name="work">The work area of the launcher's monitor (px).</param>
    /// <param name="scale">The monitor's DPI / 96.</param>
    /// <param name="sourceWidth">The previewed window's width (px); 0 when unknown.</param>
    /// <param name="sourceHeight">The previewed window's height (px); 0 when unknown.</param>
    /// <param name="widthSetting">The preview's width setting (DIPs).</param>
    /// <param name="position">The position setting (<see cref="PreviewSettings.Position"/>).</param>
    public static PreviewPlacement? For(PixelRect launcher, PixelRect work, double scale, int sourceWidth, int sourceHeight,
        double widthSetting, string position)
    {
        if (scale <= 0) scale = 1;
        double aspect = sourceWidth > 0 && sourceHeight > 0 ? (double)sourceHeight / sourceWidth : DefaultAspect;
        aspect = Math.Clamp(aspect, MinAspect, MaxAspect);
        foreach (var side in Order(position))
            if (TryPlace(side, launcher, work, scale, aspect, widthSetting) is { } placement) return placement;
        return null;
    }

    private static PreviewPlacement? TryPlace(PreviewSide side, PixelRect launcher, PixelRect work, double scale, double aspect,
        double widthSetting)
    {
        double margin = LauncherFit.Margin;
        double Dip(int px) => px / scale;

        // The room available, in DIPs, and where the preview's top is.
        double roomWidth, top;
        switch (side)
        {
            case PreviewSide.Right:
                roomWidth = Dip(work.Right - launcher.Right) - Gap - margin;
                top = Dip(launcher.Top);
                break;
            case PreviewSide.Left:
                roomWidth = Dip(launcher.Left - work.Left) - Gap - margin;
                top = Dip(launcher.Top);
                break;
            default:
                roomWidth = Dip(work.Width) - 2 * margin;
                top = Dip(launcher.Bottom) + Gap;
                break;
        }
        double roomHeight = Dip(work.Bottom) - margin - top;

        double width = Math.Min(widthSetting, roomWidth);
        if (width < PreviewSettings.MinWidth) return null;
        double thumbWidth = width - 2 * Pad, thumbHeight = thumbWidth * aspect;
        double maxThumbHeight = roomHeight - CaptionHeight - 2 * Pad;
        if (thumbHeight > maxThumbHeight)
        {
            // Too tall for the room: the same shape, narrower.
            thumbHeight = maxThumbHeight;
            thumbWidth = thumbHeight / aspect;
            width = thumbWidth + 2 * Pad;
        }
        if (thumbHeight < MinThumbHeight || width < PreviewSettings.MinWidth) return null;
        double height = CaptionHeight + thumbHeight + 2 * Pad;

        int Px(double dip) => (int)Math.Round(dip * scale);
        int widthPx = Px(width), heightPx = Px(height), gapPx = Px(Gap), marginPx = Px(margin);
        int x = side switch
        {
            PreviewSide.Right => launcher.Right + gapPx,
            PreviewSide.Left => launcher.Left - gapPx - widthPx,
            // Centred under the launcher, kept inside the work area.
            _ => Math.Clamp(launcher.Left + (launcher.Width - widthPx) / 2, work.Left + marginPx, Math.Max(work.Left + marginPx, work.Right - marginPx - widthPx)),
        };
        int y = side == PreviewSide.Below ? launcher.Bottom + gapPx : launcher.Top;
        y = Math.Max(y, work.Top + marginPx);

        int padPx = Px(Pad), thumbTop = Px(CaptionHeight) + padPx;
        int thumbWidthPx = Math.Max(1, widthPx - 2 * padPx), thumbHeightPx = Math.Max(1, heightPx - thumbTop - padPx);
        return new PreviewPlacement(side, x, y, widthPx, heightPx, padPx, thumbTop, thumbWidthPx, thumbHeightPx);
    }
}

/// <summary>
/// How long the preview waits before following the selection, so arrowing through the list doesn't flicker: the first
/// preview after <see cref="FirstDelay"/> of no movement, and changing or hiding a shown one after <see cref="SwapDelay"/>.
/// The window stays up between rows that both have a preview; only the thumbnail changes.
/// </summary>
internal static class PreviewTiming
{
    public static readonly TimeSpan FirstDelay = TimeSpan.FromMilliseconds(150), SwapDelay = TimeSpan.FromMilliseconds(60);

    /// <summary>The wait before showing <paramref name="wanted"/>; null when there's nothing to change.</summary>
    public static TimeSpan? DelayFor(IPreviewSubject? shown, IPreviewSubject? wanted)
    {
        if (Equals(shown, wanted)) return null;
        return shown is null ? FirstDelay : SwapDelay;
    }
}
