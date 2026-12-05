using System.Windows.Media.Imaging;

namespace GlazeLauncher.Tests;

/// <summary>The tray icon's drawn mark (TrayIcon.cs): a PNG of the requested size that Windows accepts as an icon.</summary>
public sealed class TrayIconTests
{
    /// <summary>WPF drawing needs an STA thread; xUnit's are MTA.</summary>
    private static T OnSta<T>(Func<T> work)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = work(); }
            catch (Exception e) { error = e; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("STA work failed", error);
        return result;
    }

    [Theory]
    [InlineData(16)]
    [InlineData(20)]
    [InlineData(24)]
    [InlineData(32)]
    public void Icon_is_drawn_at_the_requested_size_with_transparent_cut_corners(int size)
    {
        var (width, height, corner, middle) = OnSta(() =>
        {
            var png = TrayIcon.RenderPng(size);
            var frame = new PngBitmapDecoder(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            var pixels = new byte[size * size * 4];
            new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(pixels, size * 4, 0);
            byte Alpha(int x, int y) => pixels[(y * size + x) * 4 + 3];
            return (frame.PixelWidth, frame.PixelHeight, Alpha(0, 0), Alpha(size / 2, size / 2));
        });
        Assert.Equal(size, width);
        Assert.Equal(size, height);
        Assert.Equal(0, corner);
        Assert.Equal(255, middle);
    }

    [Fact]
    public void Windows_accepts_the_drawing_as_an_icon()
    {
        var icon = OnSta(() => TrayIcon.CreateIcon(16));
        Assert.NotEqual(IntPtr.Zero, icon);
        DestroyIcon(icon);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);
}
