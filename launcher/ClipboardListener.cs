using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>
/// Listens for clipboard changes on the launcher's own window (<c>AddClipboardFormatListener</c>, no polling) and hands
/// each change to <see cref="ClipboardHistory.Add"/>. First checks the formats programs use to keep something out of
/// clipboard history (<c>ExcludeClipboardContentFromMonitorProcessing</c>, <c>CanIncludeInClipboardHistory</c> = 0 and
/// <c>Clipboard Viewer Ignore</c>) and <c>clipboard.excludedApps</c>; then reads copied files (<c>CF_HDROP</c>), else
/// Unicode text (with its <c>HTML Format</c> and <c>Rich Text Format</c> when <c>clipboard.richText</c> is on), else an
/// image (the <c>PNG</c> format, else <c>CF_DIB</c>) as raw bytes.
/// <para>The reading happens on a reader thread of its own (<c>OpenClipboard(NULL)</c>): Office renders HTML and RTF
/// only when they're asked for, which can take a while for a big selection, and the UI thread must never wait for it.
/// The UI thread only notes the change. Decoding, compressing and hashing happen on the history's writer thread.</para>
/// </summary>
internal sealed class ClipboardListener : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const uint CF_UNICODETEXT = 13, CF_DIB = 8, CF_HDROP = 15;
    /// <summary>Larger image data isn't copied out (a 64 MP image is 256 MB as a bitmap).</summary>
    private const long MaxImageBytes = 260L << 20;
    private const int ReadAttempts = 8;

    private static readonly uint ExcludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint HistoryFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint ViewerIgnoreFormat = RegisterClipboardFormat("Clipboard Viewer Ignore");
    private static readonly uint PngFormat = RegisterClipboardFormat("PNG");
    private static readonly uint HtmlFormat = RegisterClipboardFormat("HTML Format");
    private static readonly uint RtfFormat = RegisterClipboardFormat("Rich Text Format");

    private readonly IntPtr _hwnd;
    private readonly Action<ClipboardCapture> _captured;
    private readonly HwndSource _source;
    private readonly Func<ClipboardSettings> _options;
    private readonly Thread _reader;
    private readonly AutoResetEvent _changed = new(false);
    private volatile bool _listening, _disposed;
    private uint _lastSequence;

    public ClipboardListener(IntPtr hwnd, Action<ClipboardCapture> captured, Func<ClipboardSettings>? options = null)
    {
        _hwnd = hwnd;
        _captured = captured;
        _options = options ?? (() => new ClipboardSettings());
        _source = HwndSource.FromHwnd(hwnd)!;
        _source.AddHook(Hook);
        _reader = new Thread(ReaderLoop) { IsBackground = true, Name = "clipboard reader" };
        _reader.Start();
    }

    /// <summary>Starts or stops listening (the provider's switch). UI thread.</summary>
    public void SetListening(bool on)
    {
        if (on == _listening) return;
        _listening = on && AddClipboardFormatListener(_hwnd);
        if (!on) RemoveClipboardFormatListener(_hwnd);
        if (on && !_listening) Log.Info($"clipboard: AddClipboardFormatListener failed ({Marshal.GetLastWin32Error()})");
        else Log.Info(on ? "clipboard: listening" : "clipboard: not listening");
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE && _listening) _changed.Set();
        return IntPtr.Zero;
    }

    private void ReaderLoop()
    {
        while (true)
        {
            _changed.WaitOne();
            if (_disposed) return;
            try { Read(GetClipboardSequenceNumber()); }
            catch (Exception e) { Log.Error("clipboard: reading a change", e); }
        }
    }

    /// <summary>Reads the clipboard, retrying briefly while another program has it open.</summary>
    private void Read(uint sequence)
    {
        if (sequence == _lastSequence) return;
        for (int attempt = 1; attempt <= ReadAttempts; attempt++)
        {
            // A newer change came in meanwhile: its own signal reads it.
            if (!_listening || _disposed || GetClipboardSequenceNumber() != sequence) return;
            if (TryRead(out var capture))
            {
                _lastSequence = sequence;
                try { _captured(capture); }
                catch (Exception e) { Log.Error("clipboard: recording a change", e); }
                return;
            }
            Thread.Sleep(25 * attempt);
        }
        Log.Info("clipboard: couldn't open the clipboard to read a change");
    }

    private bool TryRead(out ClipboardCapture capture)
    {
        capture = default;
        // NULL: opened for this thread, not a window (reading needs no owner).
        if (!OpenClipboard(IntPtr.Zero)) return false;
        try
        {
            if (IsClipboardFormatAvailable(ExcludeFormat) || IsClipboardFormatAvailable(ViewerIgnoreFormat) || !AllowedInHistory())
            {
                capture = new ClipboardCapture(null, Excluded: true);
                return true;
            }
            var (owner, own) = Owner();
            var options = _options();
            if (options.IsExcluded(owner))
            {
                capture = new ClipboardCapture(null, Excluded: true, Source: owner);
                return true;
            }
            if (options.Files && ReadFiles() is { Count: > 0 } files)
            {
                capture = new ClipboardCapture(null, Source: owner) { Files = files };
                return true;
            }
            var text = ReadText();
            if (text is null && options.Images)
            {
                bool png = IsClipboardFormatAvailable(PngFormat);
                if (ReadBytes(png ? PngFormat : CF_DIB, MaxImageBytes) is { } image)
                {
                    capture = new ClipboardCapture(null, Source: owner) { Image = image, ImageIsPng = png };
                    return true;
                }
            }
            byte[]? html = null, rtf = null;
            if (text is not null && options.RichText)
            {
                html = ReadRich(HtmlFormat, "HTML");
                rtf = ReadRich(RtfFormat, "RTF");
            }
            capture = new ClipboardCapture(text, Source: owner) { Html = html, Rtf = rtf, FromLauncher = own };
            return true;
        }
        finally { CloseClipboard(); }
    }

    /// <summary>A rich format's data, or null (absent, or over <see cref="RichText.MaxFormatBytes"/>: the text is kept alone).</summary>
    private static byte[]? ReadRich(uint format, string name)
    {
        if (!IsClipboardFormatAvailable(format)) return null;
        var data = ReadBytes(format, RichText.MaxFormatBytes, out long size);
        if (data is null && size > RichText.MaxFormatBytes) Log.Info($"clipboard: {name} of {size / 1048576} MB not kept (text only)");
        return data;
    }

    /// <summary><c>CanIncludeInClipboardHistory</c> holds a DWORD; 0 means "not in history".</summary>
    private static bool AllowedInHistory()
    {
        if (!IsClipboardFormatAvailable(HistoryFormat)) return true;
        var handle = GetClipboardData(HistoryFormat);
        if (handle == IntPtr.Zero) return true;
        var data = GlobalLock(handle);
        if (data == IntPtr.Zero) return true;
        try { return GlobalSize(handle) < 4 || Marshal.ReadInt32(data) != 0; }
        finally { GlobalUnlock(handle); }
    }

    private static string? ReadText()
    {
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return null;
        var handle = GetClipboardData(CF_UNICODETEXT);
        if (handle == IntPtr.Zero) return null;
        long bytes = (long)GlobalSize(handle);
        // Too long to keep anyway: don't copy it out.
        if (bytes > (ClipboardHistory.MaxTextLength + 1) * 2L) return null;
        var data = GlobalLock(handle);
        if (data == IntPtr.Zero) return null;
        try
        {
            int chars = (int)(bytes / 2);
            var text = Marshal.PtrToStringUni(data, chars);
            int end = text.IndexOf('\0');
            return end >= 0 ? text[..end] : text;
        }
        finally { GlobalUnlock(handle); }
    }

    /// <summary>The paths of copied files (Explorer's Ctrl+C), or null.</summary>
    private static List<string>? ReadFiles()
    {
        if (!IsClipboardFormatAvailable(CF_HDROP)) return null;
        var drop = GetClipboardData(CF_HDROP);
        if (drop == IntPtr.Zero) return null;
        uint count = DragQueryFile(drop, uint.MaxValue, null, 0);
        var files = new List<string>((int)Math.Min(count, ClipboardHistory.MaxFiles));
        for (uint i = 0; i < count && files.Count < ClipboardHistory.MaxFiles; i++)
        {
            uint length = DragQueryFile(drop, i, null, 0);
            if (length == 0) continue;
            var buffer = new char[length + 1];
            if (DragQueryFile(drop, i, buffer, length + 1) > 0) files.Add(new string(buffer, 0, (int)length));
        }
        return files;
    }

    /// <summary>A format's data copied out (at most <paramref name="max"/> bytes), or null.</summary>
    private static byte[]? ReadBytes(uint format, long max) => ReadBytes(format, max, out _);

    private static byte[]? ReadBytes(uint format, long max, out long size)
    {
        size = 0;
        if (!IsClipboardFormatAvailable(format)) return null;
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero) return null;
        size = (long)GlobalSize(handle);
        if (size <= 0 || size > max) return null;
        var data = GlobalLock(handle);
        if (data == IntPtr.Zero) return null;
        try
        {
            var bytes = new byte[size];
            Marshal.Copy(data, bytes, 0, (int)size);
            return bytes;
        }
        finally { GlobalUnlock(handle); }
    }

    /// <summary>The program that put the text there (its file name without .exe); null for the launcher itself.</summary>
    /// <summary>The program that put the data there (its file name without .exe; null for the launcher itself or when
    /// unknown), and whether it was the launcher.</summary>
    private static (string? Name, bool Own) Owner()
    {
        var owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) return (null, false);
        Native.GetWindowThreadProcessId(owner, out uint pid);
        if (pid == Environment.ProcessId) return (null, true);
        if (pid == 0) return (null, false);
        var (exe, _) = Native.GetProcessIdentity(owner);
        return (exe is null ? null : Path.GetFileNameWithoutExtension(exe), false);
    }

    public void Dispose()
    {
        SetListening(false);
        _source.RemoveHook(Hook);
        _disposed = true;
        _changed.Set();
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr mem);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr mem);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFile(IntPtr drop, uint index, char[]? file, uint length);
}

/// <summary>Puts text on the clipboard.</summary>
