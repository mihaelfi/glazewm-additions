using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace GlazeLauncher;

/// <summary>The formatted versions a text copy can have besides its plain text, as bit flags (also the
/// <c>entry_formats.format</c> values).</summary>
[Flags]
internal enum RichFormat { None = 0, Html = 1, Rtf = 2 }

/// <summary>One stored format: its data as kept in the database (Brotli-compressed when that saved space,
/// <see cref="Compressed"/>) and its size before compression.</summary>
internal sealed record StoredFormat(RichFormat Format, bool Compressed, int RawSize, byte[] Data);

/// <summary>A copy's formats ready to store (on the writer thread), or read back for pasting (<see cref="Html"/>,
/// <see cref="Rtf"/> raw).</summary>
internal sealed record RichFormats(IReadOnlyList<StoredFormat> Stored)
{
    public RichFormat Flags => Stored.Aggregate(RichFormat.None, (all, f) => all | f.Format);
    /// <summary>What the formats take in the database.</summary>
    public long Bytes => Stored.Sum(f => (long)f.Data.Length);

    public byte[]? Html => Raw(RichFormat.Html);
    public byte[]? Rtf => Raw(RichFormat.Rtf);

    private byte[]? Raw(RichFormat format) =>
        Stored.FirstOrDefault(f => f.Format == format) is { } f ? RichText.Decompress(f) : null;
}

/// <summary>
/// Rich clipboard formats (<c>HTML Format</c>, CF_HTML, and <c>Rich Text Format</c>) kept next to a text copy so pasting
/// into Word or Outlook keeps the formatting. Pure helpers: trimming, dropping HTML that only wraps the plain text, and
/// compression. Nothing here renders HTML or follows its links.
/// </summary>
internal static partial class RichText
{
    /// <summary>A format larger than this (before compression) isn't kept; the plain text still is.</summary>
    public const int MaxFormatBytes = 8 << 20;
    /// <summary>Smaller data is stored as it is (compressing saves too little).</summary>
    private const int CompressFrom = 256;

    /// <summary>The formats to store for a copy: trailing NULs trimmed, HTML that only wraps the text dropped, oversize
    /// ones dropped, each compressed when that saves space. Null when nothing is left.</summary>
    public static RichFormats? Prepare(byte[]? html, byte[]? rtf)
    {
        var stored = new List<StoredFormat>(2);
        if (Trim(html) is { Length: > 0 } h && h.Length <= MaxFormatBytes && !IsWrapperOnly(h)) stored.Add(Pack(RichFormat.Html, h));
        if (Trim(rtf) is { Length: > 0 } r && r.Length <= MaxFormatBytes) stored.Add(Pack(RichFormat.Rtf, r));
        return stored.Count == 0 ? null : new RichFormats(stored);
    }

    /// <summary>Clipboard data is often padded with NULs to its allocation size.</summary>
    internal static byte[]? Trim(byte[]? data)
    {
        if (data is null) return null;
        int end = data.Length;
        while (end > 0 && data[end - 1] == 0) end--;
        return end == data.Length ? data : data[..end];
    }

    internal static StoredFormat Pack(RichFormat format, byte[] raw)
    {
        if (raw.Length >= CompressFrom)
        {
            var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(raw.Length)];
            // Quality 5: most of the gain at a fraction of the time of the higher levels.
            if (BrotliEncoder.TryCompress(raw, buffer, out int written, quality: 5, window: 22) && written < raw.Length)
                return new StoredFormat(format, Compressed: true, raw.Length, buffer[..written]);
        }
        return new StoredFormat(format, Compressed: false, raw.Length, raw);
    }

    public static byte[]? Decompress(StoredFormat format)
    {
        if (!format.Compressed) return format.Data;
        var raw = new byte[format.RawSize];
        return BrotliDecoder.TryDecompress(format.Data, raw, out int written) && written == raw.Length ? raw : null;
    }

    // ------------------------------------------------------------ CF_HTML

    /// <summary>The fragment of a CF_HTML buffer (between <c>StartFragment</c> and <c>EndFragment</c>, byte offsets into
    /// the UTF-8 data), or the part after the header when the offsets are missing or wrong.</summary>
    internal static string Fragment(byte[] cfHtml)
    {
        int start = Offset(cfHtml, "StartFragment:"), end = Offset(cfHtml, "EndFragment:");
        if (start >= 0 && end > start && end <= cfHtml.Length) return Encoding.UTF8.GetString(cfHtml, start, end - start);
        var all = Encoding.UTF8.GetString(cfHtml);
        int html = all.IndexOf('<');
        return html >= 0 ? all[html..] : all;
    }

    /// <summary>The whole HTML document of a CF_HTML buffer (from its first tag).</summary>
    internal static string Document(byte[] cfHtml)
    {
        int start = Offset(cfHtml, "StartHTML:");
        if (start >= 0 && start < cfHtml.Length) return Encoding.UTF8.GetString(cfHtml, start, cfHtml.Length - start);
        var all = Encoding.UTF8.GetString(cfHtml);
        int html = all.IndexOf('<');
        return html >= 0 ? all[html..] : all;
    }

    /// <summary>The number after a header key in the first few hundred bytes (the header is ASCII); -1 if none.</summary>
    private static int Offset(byte[] data, string key)
    {
        var header = Encoding.ASCII.GetString(data, 0, Math.Min(data.Length, 512));
        int at = header.IndexOf(key, StringComparison.OrdinalIgnoreCase);
        if (at < 0) return -1;
        int i = at + key.Length, value = 0, digits = 0;
        while (i < header.Length && header[i] == ' ') i++;
        for (; i < header.Length && char.IsAsciiDigit(header[i]) && digits < 10; i++, digits++) value = value * 10 + (header[i] - '0');
        return digits == 0 ? -1 : value;
    }

    /// <summary>HTML that adds nothing to the plain text: a fragment without formatting tags (bold, links, lists, tables,
    /// headings, images, code …) and without <c>style</c> attributes, nor classes that a <c>&lt;style&gt;</c> block
    /// styles. Line structure alone (<c>p</c>, <c>div</c>, <c>br</c>, <c>span</c>) doesn't count.</summary>
    internal static bool IsWrapperOnly(byte[] cfHtml)
    {
        var fragment = Fragment(cfHtml);
        if (FormattingTag().IsMatch(fragment) || StyleAttribute().IsMatch(fragment)) return false;
        return !(ClassAttribute().IsMatch(fragment) && StyleBlock().IsMatch(Document(cfHtml)));
    }

    [GeneratedRegex(@"<\s*(b|strong|i|em|u|s|strike|del|ins|a|img|table|tr|td|th|ul|ol|li|dl|h[1-6]|pre|code|kbd|blockquote|sup|sub|mark|font|hr|svg|picture|video|figure)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FormattingTag();

    [GeneratedRegex(@"\sstyle\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StyleAttribute();

    [GeneratedRegex(@"\sclass\s*=", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ClassAttribute();

    [GeneratedRegex(@"<\s*style\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex StyleBlock();
}
