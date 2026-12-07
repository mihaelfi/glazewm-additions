using System.Runtime.InteropServices;

namespace GlazeLauncher;

internal static partial class Native
{
    // ---- GDI -----------------------------------------------------------------
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr h);
    [DllImport("gdi32.dll")] public static extern int GetObject(IntPtr h, int size, out BITMAP bmp);
    [DllImport("gdi32.dll")] public static extern int GetDIBits(IntPtr hdc, IntPtr hbm, uint start, uint lines, byte[] bits, ref BITMAPINFOHEADER bi, uint usage);

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public ushort bmPlanes, bmBitsPixel; public IntPtr bmBits; }

    [StructLayout(LayoutKind.Sequential)]
    public struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
        // GetDIBits writes colour masks/table after the header for some formats; pad generously.
        public long pad0, pad1;
    }

    /// <summary>The plain 40-byte header <see cref="CreateDib32"/> passes (biSize must be exactly its size).</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct DibHeader
    {
        public int biSize, biWidth, biHeight;
        public ushort biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateDIBSection(IntPtr dc, ref DibHeader info, uint usage, out IntPtr bits, IntPtr section, uint offset);

    /// <summary>A top-down 32-bit DIB section of <paramref name="width"/> × <paramref name="height"/> pixels for
    /// <paramref name="dc"/> (BGRA rows, <paramref name="bits"/> points at the first). Zero when Windows refuses; delete it
    /// with <see cref="DeleteObject"/>.</summary>
    public static IntPtr CreateDib32(IntPtr dc, int width, int height, out IntPtr bits)
    {
        var header = new DibHeader { biSize = Marshal.SizeOf<DibHeader>(), biWidth = width, biHeight = -height, biPlanes = 1, biBitCount = 32 };
        return CreateDIBSection(dc, ref header, 0 /* DIB_RGB_COLORS */, out bits, IntPtr.Zero, 0);
    }
}
