using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlazeLauncher;

/// <summary>A decoded copied image: its PNG bytes as stored, a small PNG thumbnail, its size and a content hash of its
/// pixels (the same picture copied as PNG or as a bitmap gets the same hash).</summary>
internal sealed record ClipboardImage(byte[] Png, byte[] Thumbnail, int Width, int Height, byte[] Hash);

/// <summary>
/// Image work for the clipboard history, done on its writer thread (never the UI thread): decoding the clipboard's
/// <c>PNG</c> or <c>CF_DIB</c> bytes, hashing the pixels, encoding PNG and the row thumbnail. WPF imaging (WIC) only.
/// </summary>
internal static class ClipboardImages
{
    /// <summary>The thumbnail's longest side, in pixels (a row icon is 32 px at 100 %, so this is sharp up to 200 %).</summary>
    public const int ThumbnailSize = 64;
    /// <summary>Larger images aren't kept (64 MP is 256 MB of pixels while decoding).</summary>
    public const long MaxPixels = 64_000_000;

    /// <summary>The width and height from a PNG's IHDR or a DIB's header, without decoding; null if unreadable.</summary>
    public static (int Width, int Height)? PeekSize(byte[] data, bool png)
    {
        if (png)
        {
            if (data.Length < 24 || data[1] != 'P' || data[2] != 'N' || data[3] != 'G') return null;
            return (BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(16)), BinaryPrimitives.ReadInt32BigEndian(data.AsSpan(20)));
        }
        if (data.Length < 16) return null;
        int headerSize = BitConverter.ToInt32(data, 0);
        if (headerSize == 12) return (BitConverter.ToUInt16(data, 4), BitConverter.ToUInt16(data, 6));
        if (headerSize < 40) return null;
        return (BitConverter.ToInt32(data, 4), Math.Abs(BitConverter.ToInt32(data, 8)));
    }

    public static bool TooLarge(byte[] data, bool png) =>
        PeekSize(data, png) is not var (w, h) || w <= 0 || h <= 0 || (long)w * h > MaxPixels;

    /// <summary>Decodes the clipboard bytes, hashes the pixels, and makes the PNG to store and the thumbnail. A PNG from
    /// the clipboard is stored as it came; a bitmap is encoded. Null when it can't be decoded or is too large.</summary>
    public static ClipboardImage? Process(byte[] data, bool png)
    {
        if (TooLarge(data, png)) return null;
        BitmapSource frame;
        try { frame = Decode(png ? data : DibToBmp(data)); }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or InvalidOperationException
                                      or System.Runtime.InteropServices.COMException or OverflowException)
        {
            Log.Info($"clipboard: image not decoded ({e.GetType().Name})");
            return null;
        }
        int width = frame.PixelWidth, height = frame.PixelHeight;
        if ((long)width * height > MaxPixels) return null;
        var hash = Hash(frame);
        var stored = png ? data : Encode(frame);
        return new ClipboardImage(stored, Thumbnail(frame), width, height, hash);
    }

    private static BitmapSource Decode(byte[] bytes)
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(bytes), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        frame.Freeze();
        return frame;
    }

    /// <summary>SHA-256 of the pixels as 32-bit BGRA, with the size: equal for the same picture in any format.</summary>
    private static byte[] Hash(BitmapSource frame)
    {
        var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        int stride = frame.PixelWidth * 4;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[9];
        header[0] = (byte)ClipboardKind.Image;
        BinaryPrimitives.WriteInt32LittleEndian(header[1..], frame.PixelWidth);
        BinaryPrimitives.WriteInt32LittleEndian(header[5..], frame.PixelHeight);
        sha.AppendData(header);
        // A band of rows at a time: a 4K screenshot is 33 MB of pixels.
        int band = Math.Max(1, (4 << 20) / Math.Max(1, stride));
        var buffer = new byte[stride * Math.Min(band, frame.PixelHeight)];
        for (int y = 0; y < frame.PixelHeight; y += band)
        {
            int rows = Math.Min(band, frame.PixelHeight - y);
            bgra.CopyPixels(new System.Windows.Int32Rect(0, y, frame.PixelWidth, rows), buffer, stride, 0);
            // Bitmaps without alpha (Bgr32, 24-bit) read as opaque, so the same picture hashes the same either way.
            sha.AppendData(buffer, 0, stride * rows);
        }
        return sha.GetHashAndReset();
    }

    public static byte[] Encode(BitmapSource source)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static byte[] Thumbnail(BitmapSource frame)
    {
        double scale = Math.Min(1.0, (double)ThumbnailSize / Math.Max(frame.PixelWidth, frame.PixelHeight));
        BitmapSource small = scale < 1 ? new TransformedBitmap(frame, new ScaleTransform(scale, scale)) : frame;
        return Encode(small);
    }

    /// <summary>A BMP file from <c>CF_DIB</c> bytes: the 14-byte file header in front, with the offset of the pixels
    /// (after the header, the colour masks of BI_BITFIELDS and the palette).</summary>
    public static byte[] DibToBmp(byte[] dib)
    {
        if (dib.Length < 16) throw new ArgumentException("DIB too short");
        int headerSize = BitConverter.ToInt32(dib, 0);
        int bitCount, compression = 0, colorsUsed = 0;
        if (headerSize == 12) bitCount = BitConverter.ToUInt16(dib, 10);
        else
        {
            if (headerSize < 40 || dib.Length < 40) throw new ArgumentException("DIB header");
            bitCount = BitConverter.ToUInt16(dib, 14);
            compression = BitConverter.ToInt32(dib, 16);
            colorsUsed = BitConverter.ToInt32(dib, 32);
        }
        const int BI_BITFIELDS = 3, BI_ALPHABITFIELDS = 6;
        int masks = headerSize == 40 ? compression switch { BI_BITFIELDS => 12, BI_ALPHABITFIELDS => 16, _ => 0 } : 0;
        int paletteEntries = colorsUsed != 0 ? colorsUsed : bitCount <= 8 ? 1 << bitCount : 0;
        int entrySize = headerSize == 12 ? 3 : 4;
        int offset = 14 + headerSize + masks + paletteEntries * entrySize;
        var bmp = new byte[14 + dib.Length];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length);
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), offset);
        dib.CopyTo(bmp, 14);
        return bmp;
    }

    /// <summary>A frozen image from PNG bytes (a row's thumbnail); null if broken. Any thread.</summary>
    public static ImageSource? Load(byte[] png)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(png);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException
                                      or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }

    /// <summary>A stored image file decoded at most <paramref name="maxWidth"/> pixels wide (the preview), frozen; null if
    /// it's gone or broken. Any thread.</summary>
    public static ImageSource? LoadFile(string path, int width, int maxWidth)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = new MemoryStream(File.ReadAllBytes(path));
            if (width > maxWidth) image.DecodePixelWidth = maxWidth;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is NotSupportedException or FileFormatException or ArgumentException or IOException
                                      or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return null;
        }
    }
}
