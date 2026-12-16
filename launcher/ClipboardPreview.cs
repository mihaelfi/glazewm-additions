using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>A clipboard row's preview (<see cref="ResultItem.ContentPreview"/>): the entry and how to load what it shows.
/// Two targets for the same entry are equal, so the preview stays up while the results refresh.</summary>
internal sealed record ClipboardPreviewTarget(ClipboardEntry Entry, Func<ClipboardPreviewContent?> Load) : IPreviewSubject
{
    /// <summary>An image entry at its full size, for the large view (<see cref="ImageViewWindow"/>); null for other kinds.</summary>
    public Func<ImageSource?>? Full { get; init; }

    public bool Equals(ClipboardPreviewTarget? other) => other is not null && other.Entry.Id == Entry.Id;
    public override int GetHashCode() => Entry.Id.GetHashCode();
}

/// <summary>What the clipboard preview shows, built off the UI thread (<see cref="ClipboardPreview.Build"/>).</summary>
internal sealed record ClipboardPreviewContent
{
    public required ClipboardKind Kind { get; init; }
    /// <summary>The caption: "Text", "Formatted text", "Image 1920×1080", "3 files".</summary>
    public required string Title { get; init; }
    /// <summary>The caption's second line: lines, size, age, program.</summary>
    public required string Detail { get; init; }
    /// <summary>The text shown (the start of a text entry, or the file paths one per line).</summary>
    public string Text { get; init; } = "";
    public bool Monospace { get; init; }
    /// <summary>Under the text when it's cut: "First 200 of 1,234 lines".</summary>
    public string? Footer { get; init; }
    /// <summary>Above the text: "Formatted (HTML): shown as plain text".</summary>
    public string? Note { get; init; }
    /// <summary>RTF to render as a page (small enough; WPF's own reader: no scripts, nothing loaded from the network).</summary>
    public byte[]? Rtf { get; init; }
    public ImageSource? Image { get; init; }
    /// <summary>Height / width the content wants (the preview's shape follows it, within <see cref="PreviewFit"/>'s limits).</summary>
    public double Aspect { get; init; } = PreviewFit.DefaultAspect;
}

/// <summary>
/// Builds a clipboard entry's preview: the start of a long text (its first <see cref="MaxLines"/> lines or
/// <see cref="MaxChars"/> characters, in a monospace font when it looks like code), an image at the preview's size, a file
/// list, or a rich entry's RTF rendered as a page (an entry with only HTML shows its plain text with a note: HTML is never
/// rendered). Reads from the database and the image file only here, when the row is previewed. Any thread but the UI's.
/// </summary>
internal static class ClipboardPreview
{
    public const int MaxLines = 200, MaxChars = 20_000, MaxFiles = 30;
    /// <summary>Larger RTF shows as plain text (parsing it on the UI thread would take too long).</summary>
    public const int MaxRtfBytes = 512 * 1024;
    /// <summary>The widest an image is decoded (the preview is at most 720 DIPs wide; 2× for a high-DPI screen).</summary>
    public const int MaxImagePixels = 1440;
    /// <summary>The widest an image is decoded for the large view (wider ones are scaled down to this).</summary>
    public const int MaxFullPixels = 8192;

    /// <summary>Programs whose text is code or terminal output: shown in a monospace font.</summary>
    private static readonly HashSet<string> CodeApps = new(StringComparer.OrdinalIgnoreCase)
    {
        "Code", "Code - Insiders", "Cursor", "devenv", "rider64", "idea64", "pycharm64", "notepad++", "sublime_text", "Zed",
        "WindowsTerminal", "OpenConsole", "conhost", "cmd", "pwsh", "powershell", "powershell_ise", "nvim-qt", "gvim",
    };

    public static ClipboardPreviewContent? Build(ClipboardEntry entry, ClipboardHistory history, DateTime now)
    {
        var detail = Detail(entry, now);
        switch (entry.Kind)
        {
            case ClipboardKind.Image:
                var path = history.ImagePath(entry);
                var image = path is null ? null : ClipboardImages.LoadFile(path, entry.Width, MaxImagePixels);
                return new ClipboardPreviewContent
                {
                    Kind = entry.Kind, Title = $"Image {entry.Width}×{entry.Height}", Detail = detail, Image = image,
                    Note = image is null ? "The image file couldn't be read" : null,
                    Aspect = entry.Width > 0 && entry.Height > 0 ? (double)entry.Height / entry.Width : PreviewFit.DefaultAspect,
                };
            case ClipboardKind.Files:
                var files = entry.Files;
                var shown = string.Join("\n", files.Take(MaxFiles));
                return new ClipboardPreviewContent
                {
                    Kind = entry.Kind, Title = files.Count == 1 ? "1 file" : $"{files.Count:N0} files", Detail = detail,
                    Text = shown, Footer = files.Count > MaxFiles ? $"+ {files.Count - MaxFiles:N0} more" : null,
                    Aspect = TextAspect(shown, monospace: false),
                };
            default:
                var (text, footer) = Cut(history.TextHead(entry, MaxChars), entry.LineCount, entry.FullLength);
                byte[]? rtf = null;
                string? note = null;
                if (entry.IsRich)
                {
                    var formats = history.Formats(entry);
                    var stored = formats?.Stored.FirstOrDefault(f => f.Format == RichFormat.Rtf);
                    if (stored is not null && stored.RawSize <= MaxRtfBytes) rtf = RichText.Decompress(stored);
                    if (rtf is null) note = entry.Rich.HasFlag(RichFormat.Html) ? "Formatted (HTML): shown as plain text" : "Formatted (RTF): shown as plain text";
                }
                bool mono = rtf is null && LooksLikeCode(text, entry.Source);
                return new ClipboardPreviewContent
                {
                    Kind = entry.Kind, Title = entry.IsRich ? "Formatted text" : "Text", Detail = detail, Text = text,
                    Monospace = mono, Footer = footer, Note = note, Rtf = rtf, Aspect = TextAspect(text, mono),
                };
        }
    }

    /// <summary>The row's subtitle without "Clipboard · ".</summary>
    internal static string Detail(ClipboardEntry entry, DateTime now)
    {
        var describe = ClipboardSearchProvider.Describe(entry, now);
        var prefix = ClipboardSearchProvider.Source + " · ";
        return describe.StartsWith(prefix, StringComparison.Ordinal) ? describe[prefix.Length..] : describe;
    }

    /// <summary>The first <see cref="MaxLines"/> lines of <paramref name="head"/> (at most <see cref="MaxChars"/>
    /// characters), and a footer when that isn't the whole text.</summary>
    internal static (string Text, string? Footer) Cut(string head, int totalLines, int totalChars)
    {
        var text = head.Length > MaxChars ? head[..MaxChars] : head;
        int lines = 0, end = text.Length;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\n') continue;
            if (++lines == MaxLines) { end = i; break; }
        }
        text = text[..end].TrimEnd('\r', '\n');
        int shownLines = ClipboardEntry.CountLines(text);
        if (shownLines < totalLines) return (text, $"First {shownLines:N0} of {totalLines:N0} lines");
        if (totalChars > Math.Min(head.Length, MaxChars)) return (text, $"First {text.Length:N0} of {totalChars:N0} characters");
        return (text, null);
    }

    /// <summary>Code or terminal output: from an editor or terminal, or text whose lines are mostly indented, end in
    /// <c>;</c>, <c>{</c> or <c>}</c>, or are dense with brackets and operators.</summary>
    internal static bool LooksLikeCode(string text, string? source)
    {
        if (source is { Length: > 0 } && CodeApps.Contains(source)) return true;
        int lines = 0, indented = 0, endings = 0, symbols = 0, chars = 0;
        foreach (var raw in text.AsSpan().EnumerateLines())
        {
            var line = raw.TrimEnd();
            if (line.IsEmpty) continue;
            lines++;
            if (line[0] == '\t' || line.StartsWith("  ")) indented++;
            if (line[^1] is ';' or '{' or '}') endings++;
            foreach (char c in line)
            {
                if (char.IsWhiteSpace(c)) continue;
                chars++;
                if (c is '{' or '}' or '[' or ']' or '(' or ')' or ';' or '=' or '<' or '>') symbols++;
            }
        }
        if (lines < 2) return false;
        return indented * 10 >= lines * 3 || endings * 10 >= lines * 3 || symbols * 100 >= chars * 8;
    }

    /// <summary>The shape text wants in the default-width preview: its lines (long ones wrapped, unless
    /// <paramref name="wrap"/> is off) up to about 32 rows.</summary>
    internal static double TextAspect(string text, bool monospace, bool wrap = true)
    {
        const double Width = PreviewSettings.DefaultWidth - 2 * PreviewFit.Pad, LineHeight = 17, Chrome = 40;
        int perLine = monospace ? 48 : 56;
        int rows = 0;
        foreach (var line in text.AsSpan().EnumerateLines())
        {
            rows += wrap ? Math.Max(1, (line.Length + perLine - 1) / perLine) : 1;
            if (rows >= 32) break;
        }
        return Math.Clamp((Math.Min(rows, 32) * LineHeight + Chrome) / Width, PreviewFit.MinAspect, PreviewFit.MaxAspect);
    }
}
