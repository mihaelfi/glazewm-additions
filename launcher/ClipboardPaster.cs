using System.Runtime.InteropServices;

namespace GlazeLauncher;

/// <summary>Puts text, an image or a file list on the clipboard.</summary>
internal interface IClipboardWriter
{
    void SetText(string text);
    /// <summary>Text with its formatted versions (raw <c>HTML Format</c> and <c>Rich Text Format</c> data), all at once,
    /// so the program pasting picks the richest it understands. A writer without formats puts the text alone.</summary>
    void SetRich(string text, byte[]? html, byte[]? rtf) => SetText(text);
    /// <summary>A PNG as a bitmap (CF_BITMAP, so Windows also offers CF_DIB) and as the <c>PNG</c> format.</summary>
    void SetImage(byte[] png);
    /// <summary>Copied files, as Explorer's Ctrl+C puts them (CF_HDROP, a copy, not a move).</summary>
    void SetFiles(IReadOnlyList<string> paths);
}

/// <summary>The window in front and the keyboard: what pasting needs from Windows.</summary>
internal interface IPasteInput
{
    IntPtr Foreground();
    bool IsWindow(IntPtr hwnd);
    /// <summary>Releases Shift and Win if they're held, then sends Ctrl+V to the window in front.</summary>
    void SendPaste();
}

/// <summary>
/// Pastes a history entry: puts it on the clipboard, waits for the window that was in front when the launcher opened to
/// be in front again (the launcher gives it back as it closes), then sends Ctrl+V. If that window is gone or doesn't come
/// back within <see cref="FocusTimeout"/>, nothing is typed (never into the wrong window); the text stays on the clipboard.
/// An elevated window ignores the keys (Windows doesn't let a normal program type into it); the text is on the clipboard then too.
/// </summary>
internal sealed class ClipboardPaster(IClipboardWriter clipboard, IPasteInput input, Func<TimeSpan, Task>? delay = null)
{
    public static readonly TimeSpan FocusTimeout = TimeSpan.FromMilliseconds(600);
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(20);
    private readonly Func<TimeSpan, Task> _delay = delay ?? (wait => Task.Delay(wait));

    public void Copy(string text) => clipboard.SetText(text);

    public void Copy(Action<IClipboardWriter> set) => set(clipboard);

    /// <summary>True when Ctrl+V was sent.</summary>
    public Task<bool> PasteAsync(string text, IntPtr target) => PasteAsync(c => c.SetText(text), target);

    /// <summary>Puts something on the clipboard with <paramref name="set"/>, then pastes it; true when Ctrl+V was sent.</summary>
    public async Task<bool> PasteAsync(Action<IClipboardWriter> set, IntPtr target)
    {
        set(clipboard);
        if (target == IntPtr.Zero || !input.IsWindow(target))
        {
            Log.Info("clipboard: no window to paste into; the text is on the clipboard");
            return false;
        }
        var waited = TimeSpan.Zero;
        while (input.Foreground() != target)
        {
            if (waited >= FocusTimeout)
            {
                Log.Info("clipboard: the previous window didn't come back to the front; the text is on the clipboard");
                return false;
            }
            await _delay(Poll);
            waited += Poll;
        }
        // Let the window finish activating (some apps drop keys sent in the same instant).
        await _delay(Poll);
        if (input.Foreground() != target) return false;
        input.SendPaste();
        return true;
    }
}

internal sealed class WpfClipboardWriter : IClipboardWriter
{
    public void SetText(string text) => Actions.CopyText(text);

    public void SetRich(string text, byte[]? html, byte[]? rtf)
    {
        if (html is null && rtf is null) { SetText(text); return; }
        var data = new System.Windows.DataObject();
        data.SetData(System.Windows.DataFormats.UnicodeText, text);
        // As streams, WPF writes the bytes as they are: CF_HTML's header offsets stay right, RTF keeps its encoding.
        if (html is not null) data.SetData(System.Windows.DataFormats.Html, new MemoryStream(html));
        if (rtf is not null) data.SetData(System.Windows.DataFormats.Rtf, new MemoryStream(rtf));
        Set(data);
    }

    public void SetImage(byte[] png)
    {
        if (ClipboardImages.Load(png) is not System.Windows.Media.Imaging.BitmapSource image)
        {
            Log.Info("clipboard: the image file couldn't be read");
            return;
        }
        var data = new System.Windows.DataObject();
        data.SetImage(image);
        data.SetData("PNG", new MemoryStream(png));
        Set(data);
    }

    public void SetFiles(IReadOnlyList<string> paths)
    {
        var data = new System.Windows.DataObject();
        var list = new System.Collections.Specialized.StringCollection();
        list.AddRange(paths.ToArray());
        data.SetFileDropList(list);
        // DROPEFFECT_COPY: pasting copies the files (Ctrl+X would have said move).
        data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(1)));
        Set(data);
    }

    private static void Set(System.Windows.DataObject data) => ClipboardRetry.Set(() => System.Windows.Clipboard.SetDataObject(data, copy: true));
}

/// <summary>Writing the clipboard fails while another program has it open (<c>CLIPBRD_E_CANT_OPEN</c>, often a clipboard
/// manager reading the last copy): try a few more times, 30 ms apart, then let the error through.</summary>
internal static class ClipboardRetry
{
    public static void Set(Action set)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { set(); return; }
            catch (COMException) when (attempt < 4) { Thread.Sleep(30); }
        }
    }
}

/// <summary><see cref="IPasteInput"/> through <c>SendInput</c>.</summary>
internal sealed class Win32PasteInput : IPasteInput
{
    public IntPtr Foreground() => Native.GetForegroundWindow();

    public bool IsWindow(IntPtr hwnd) => Native.IsWindow(hwnd);

    public void SendPaste()
    {
        var inputs = new List<INPUT>();
        // Keys still held from the launcher (Shift from a Shift+click) would turn Ctrl+V into something else.
        foreach (ushort held in new ushort[] { VK_LSHIFT, VK_RSHIFT, VK_LWIN, VK_RWIN })
            if (Native.IsKeyDown(held)) inputs.Add(Key(held, up: true));
        inputs.Add(Key(VK_CONTROL, up: false));
        inputs.Add(Key(VK_V, up: false));
        inputs.Add(Key(VK_V, up: true));
        inputs.Add(Key(VK_CONTROL, up: true));
        var array = inputs.ToArray();
        uint sent = SendInput((uint)array.Length, array, Marshal.SizeOf<INPUT>());
        if (sent != array.Length) Log.Info($"clipboard: SendInput sent {sent} of {array.Length} keys ({Marshal.GetLastWin32Error()})");
    }

    private const ushort VK_CONTROL = 0x11, VK_V = 0x56, VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LWIN = 0x5B, VK_RWIN = 0x5C;
    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_KEYUP = 0x2;

    private static INPUT Key(ushort vk, bool up) => new()
    {
        Type = INPUT_KEYBOARD,
        Keyboard = new KEYBDINPUT { Vk = vk, Flags = up ? KEYEVENTF_KEYUP : 0 },
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort Vk;
        public ushort Scan;
        public uint Flags;
        public uint Time;
        public IntPtr ExtraInfo;
    }

    /// <summary>INPUT with its union sized for the largest member (MOUSEINPUT), as SendInput checks cbSize.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint Type;
        public InputUnion Union;

        public KEYBDINPUT Keyboard { set => Union.Keyboard = value; }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public KEYBDINPUT Keyboard;
        [FieldOffset(0)] public MouseInputPad Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInputPad
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public IntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern uint SendInput(uint count, INPUT[] inputs, int size);
}
