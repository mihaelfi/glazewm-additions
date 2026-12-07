using System.Runtime.InteropServices;

namespace GlazeLauncher;

internal static partial class Native
{
    // ---- DWM -----------------------------------------------------------------
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAKED = 14;

    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    /// <summary>Why DWM cloaks the window (0: it doesn't). GlazeWM hides the windows of workspaces that aren't displayed
    /// this way.</summary>
    public static int Cloaked(IntPtr hwnd) => DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int reason, sizeof(int)) == 0 ? reason : 0;

    /// <summary>Hidden by DWM cloaking (how GlazeWM hides windows of workspaces that aren't displayed).</summary>
    public static bool IsCloaked(IntPtr hwnd) => Cloaked(hwnd) != 0;

    /// <summary>The window's visible frame on screen, without the invisible resize borders (physical pixels).</summary>
    public static bool TryExtendedFrame(IntPtr hwnd, out RECT frame) =>
        DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out frame, Marshal.SizeOf<RECT>()) == 0;

    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33, DWMWA_BORDER_COLOR = 34;
    private const int DWMWCP_DONOTROUND = 1;
    private const int DWMWA_COLOR_NONE = unchecked((int)0xFFFFFFFE);

    /// <summary>No DWM rounding and no DWM border: the window draws its own chamfered frame and is clipped to it
    /// with <see cref="SetChamferRegion"/>.</summary>
    public static void SquareWindow(IntPtr hwnd)
    {
        int corner = DWMWCP_DONOTROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref corner, sizeof(int));
        int none = DWMWA_COLOR_NONE;
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref none, sizeof(int));
    }

    [DllImport("gdi32.dll")] private static extern IntPtr CreatePolygonRgn(POINT[] points, int count, int fillMode);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    /// <summary>Clips the window to a rectangle with its corners cut by <paramref name="cut"/> pixels.
    /// The system owns the region afterwards.</summary>
    public static void SetChamferRegion(IntPtr hwnd, int width, int height, int cut)
    {
        if (width <= 0 || height <= 0) return;
        cut = Math.Clamp(cut, 0, Math.Min(width, height) / 2);
        POINT[] points =
        [
            new() { X = cut, Y = 0 }, new() { X = width - cut, Y = 0 }, new() { X = width, Y = cut },
            new() { X = width, Y = height - cut }, new() { X = width - cut, Y = height }, new() { X = cut, Y = height },
            new() { X = 0, Y = height - cut }, new() { X = 0, Y = cut },
        ];
        var region = CreatePolygonRgn(points, points.Length, 1 /* ALTERNATE */);
        if (region != IntPtr.Zero && SetWindowRgn(hwnd, region, true) == 0) DeleteObject(region);
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20, DWMWA_CAPTION_COLOR = 35;

    /// <summary>A dark title bar in the launcher's background colour and a steel edge, for normal windows (the settings window).</summary>
    public static void DarkTitleBar(IntPtr hwnd)
    {
        int on = 1;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref on, sizeof(int));
        int caption = 0x0A | (0x11 << 8) | (0x1B << 16); // #0a111b as COLORREF (0x00BBGGRR)
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
        int border = 0x24 | (0x36 << 8) | (0x4A << 16); // #24364a
        DwmSetWindowAttribute(hwnd, DWMWA_BORDER_COLOR, ref border, sizeof(int));
    }
}
