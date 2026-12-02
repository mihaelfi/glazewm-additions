using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows.Interop;

namespace GlazeLauncher;

/// <summary>One copied text. <paramref name="Copied"/> is UTC; <paramref name="Source"/> the program that copied it, when known.</summary>
internal sealed record ClipboardEntry(long Id, string Text, DateTime Copied, string? Source);

/// <summary>What the clipboard held after a change: its text (null when it had none), whether the program that put it
/// there asked to keep it out of clipboard history (password managers do), and that program's name.</summary>
internal readonly record struct ClipboardCapture(string? Text, bool Excluded = false, string? Source = null);

/// <summary>
/// The launcher's clipboard history: text only, newest first, kept in memory and (with <c>clipboard.persist</c>) in a
/// DPAPI-encrypted file. Identical text moves to the top instead of repeating. Entries a program marks as excluded from
/// clipboard history, whitespace-only text and text over <see cref="MaxTextLength"/> are never kept. Thread-safe.
/// </summary>
internal sealed class ClipboardHistory : IDisposable
{
    /// <summary>Longer text isn't kept (about 2 MB of memory per entry).</summary>
    public const int MaxTextLength = 1_000_000;
    /// <summary>All entries together: the oldest go first when more is kept (about 32 MB).</summary>
    public const long MaxTotalLength = 16_000_000;

    private readonly object _gate = new();
    private readonly Func<ClipboardSettings> _options;
    private readonly IClipboardVault? _vault;
    private readonly Func<DateTime> _now;
    private readonly Timer? _saveTimer;
    private List<ClipboardEntry> _entries = [];
    private long _nextId = 1;
    private bool _enabled = true;
    private bool _persist;

    /// <param name="saveDelay">How long after a change the file is written (a burst of copies is one write).</param>
    public ClipboardHistory(Func<ClipboardSettings> options, IClipboardVault? vault = null, Func<DateTime>? now = null,
        TimeSpan? saveDelay = null)
    {
        _options = options;
        _vault = vault;
        _now = now ?? (() => DateTime.UtcNow);
        SaveDelay = saveDelay ?? TimeSpan.FromSeconds(2);
        if (vault is not null) _saveTimer = new Timer(_ => SaveNow(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public TimeSpan SaveDelay { get; }

    /// <summary>The history changed (an entry added, deleted, or all cleared). On the thread that changed it.</summary>
    public event Action? Changed;

    /// <summary>The entries, newest first, without those past <c>clipboard.maxAgeDays</c>.</summary>
    public IReadOnlyList<ClipboardEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                Prune();
                return _entries.ToArray();
            }
        }
    }

    /// <summary>Applies the switch and <c>clipboard.persist</c> (at start and on every settings change). Off forgets the
    /// history, in memory and on disk; persist off deletes the file; persist on writes it (or, at start, reads it).</summary>
    public void Configure(bool enabled, bool persist)
    {
        bool load = false, save = false, delete = false, cleared = false;
        lock (_gate)
        {
            bool wasPersist = _persist;
            _enabled = enabled;
            _persist = enabled && persist && _vault is not null;
            if (!enabled && _entries.Count > 0) { _entries = []; cleared = true; }
            if (!_persist) delete = true;
            else if (!wasPersist) { load = _entries.Count == 0; save = !load; }
        }
        if (delete) DeleteFile();
        if (load) Load();
        if (save) SaveSoon();
        if (cleared) Changed?.Invoke();
    }

    /// <summary>Records a clipboard change; false when it isn't kept (excluded, no text, too long, or off).</summary>
    public bool Add(ClipboardCapture capture)
    {
        if (capture.Excluded || capture.Text is not { } text) return false;
        if (text.Length > MaxTextLength || string.IsNullOrWhiteSpace(text)) return false;
        lock (_gate)
        {
            if (!_enabled) return false;
            int existing = _entries.FindIndex(e => e.Text == text);
            // The same text again (or pasted from the history): to the top, keeping where it first came from.
            string? source = capture.Source ?? (existing >= 0 ? _entries[existing].Source : null);
            if (existing >= 0) _entries.RemoveAt(existing);
            _entries.Insert(0, new ClipboardEntry(_nextId++, text, _now(), source));
            Prune();
        }
        SaveSoon();
        Changed?.Invoke();
        return true;
    }

    public bool Delete(long id)
    {
        bool removed;
        lock (_gate) removed = _entries.RemoveAll(e => e.Id == id) > 0;
        if (!removed) return false;
        SaveSoon();
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        lock (_gate) _entries = [];
        // Gone from disk too, at once (not after the save delay).
        if (_persist) SaveNow();
        Changed?.Invoke();
    }

    /// <summary>Drops entries past the age limit, the count limit and the total size (newest kept). Under the lock.</summary>
    private void Prune()
    {
        var options = _options();
        if (options.MaxAgeDays > 0)
        {
            var oldest = _now() - TimeSpan.FromDays(options.MaxAgeDays);
            _entries.RemoveAll(e => e.Copied < oldest);
        }
        if (_entries.Count > options.MaxEntries) _entries.RemoveRange(options.MaxEntries, _entries.Count - options.MaxEntries);
        long total = 0;
        for (int i = 0; i < _entries.Count; i++)
        {
            total += _entries[i].Text.Length;
            if (total <= MaxTotalLength) continue;
            _entries.RemoveRange(i, _entries.Count - i);
            break;
        }
    }

    private void Load()
    {
        if (_vault is null) return;
        IReadOnlyList<ClipboardEntry> loaded;
        try { loaded = _vault.Load(); }
        catch (Exception e)
        {
            Log.Info($"clipboard: history file not read ({e.Message}); starting empty");
            return;
        }
        lock (_gate)
        {
            if (!_persist) return;
            var known = _entries.Select(e => e.Text).ToHashSet(StringComparer.Ordinal);
            _entries.AddRange(loaded.Where(e => !string.IsNullOrEmpty(e.Text) && e.Text.Length <= MaxTextLength && known.Add(e.Text))
                .OrderByDescending(e => e.Copied)
                .Select(e => e with { Id = _nextId++ }));
            Prune();
        }
        Log.Info($"clipboard: {loaded.Count} entries read from the history file");
    }

    private void SaveSoon()
    {
        lock (_gate) if (!_persist) return;
        _saveTimer?.Change(SaveDelay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Writes the history file now (when persisting): at quit, and after <see cref="SaveDelay"/>.</summary>
    public void SaveNow()
    {
        if (_vault is null) return;
        ClipboardEntry[] snapshot;
        lock (_gate)
        {
            if (!_persist) return;
            Prune();
            snapshot = _entries.ToArray();
        }
        try { _vault.Save(snapshot); }
        catch (Exception e) { Log.Error("clipboard: saving the history file", e); }
    }

    private void DeleteFile()
    {
        _saveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        try { _vault?.Delete(); }
        catch (Exception e) { Log.Error("clipboard: deleting the history file", e); }
    }

    public void Dispose() => _saveTimer?.Dispose();
}

/// <summary>Where the history is kept between runs.</summary>
internal interface IClipboardVault
{
    IReadOnlyList<ClipboardEntry> Load();
    void Save(IReadOnlyList<ClipboardEntry> entries);
    void Delete();
}

/// <summary>The history file, encrypted with DPAPI for the current Windows user (only this user on this PC can read it).
/// Written to a temporary file and moved over the old one.</summary>
internal sealed class DpapiClipboardVault(string path) : IClipboardVault
{
    private static readonly byte[] Entropy = "GlazeLauncher clipboard history v1"u8.ToArray();
    private readonly object _gate = new();

    public string FilePath => path;

    public IReadOnlyList<ClipboardEntry> Load()
    {
        lock (_gate)
        {
            if (!File.Exists(path)) return [];
            var json = Dpapi.Unprotect(File.ReadAllBytes(path), Entropy);
            return JsonSerializer.Deserialize<List<ClipboardEntry>>(json) ?? [];
        }
    }

    public void Save(IReadOnlyList<ClipboardEntry> entries)
    {
        lock (_gate)
        {
            if (entries.Count == 0) { Delete(); return; }
            var data = Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(entries), Entropy);
            var tmp = path + ".tmp";
            File.WriteAllBytes(tmp, data);
            File.Move(tmp, path, overwrite: true);
        }
    }

    public void Delete()
    {
        lock (_gate)
        {
            File.Delete(path);
            File.Delete(path + ".tmp");
        }
    }
}

/// <summary>CryptProtectData / CryptUnprotectData for the current user (no extra package).</summary>
internal static class Dpapi
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Blob
    {
        public int Size;
        public IntPtr Data;
    }

    private const int CRYPTPROTECT_UI_FORBIDDEN = 0x1;

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(ref Blob input, string? description, ref Blob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out Blob output);

    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(ref Blob input, IntPtr description, ref Blob entropy, IntPtr reserved,
        IntPtr prompt, int flags, out Blob output);

    [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr mem);

    public static byte[] Protect(byte[] data, byte[] entropy) => Run(data, entropy, protect: true);

    public static byte[] Unprotect(byte[] data, byte[] entropy) => Run(data, entropy, protect: false);

    private static byte[] Run(byte[] data, byte[] entropy, bool protect)
    {
        var dataHandle = GCHandle.Alloc(data, GCHandleType.Pinned);
        var entropyHandle = GCHandle.Alloc(entropy, GCHandleType.Pinned);
        try
        {
            var input = new Blob { Size = data.Length, Data = dataHandle.AddrOfPinnedObject() };
            var salt = new Blob { Size = entropy.Length, Data = entropyHandle.AddrOfPinnedObject() };
            bool ok = protect
                ? CryptProtectData(ref input, null, ref salt, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out var output)
                : CryptUnprotectData(ref input, IntPtr.Zero, ref salt, IntPtr.Zero, IntPtr.Zero, CRYPTPROTECT_UI_FORBIDDEN, out output);
            if (!ok) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                var result = new byte[output.Size];
                Marshal.Copy(output.Data, result, 0, output.Size);
                return result;
            }
            finally { LocalFree(output.Data); }
        }
        finally
        {
            dataHandle.Free();
            entropyHandle.Free();
        }
    }
}

/// <summary>
/// Listens for clipboard changes on the launcher's own window (<c>AddClipboardFormatListener</c>, no polling) and hands
/// each change to <see cref="ClipboardHistory.Add"/>. Reads only Unicode text, and first checks the formats programs use to
/// keep something out of clipboard history: <c>ExcludeClipboardContentFromMonitorProcessing</c>,
/// <c>CanIncludeInClipboardHistory</c> = 0 and <c>Clipboard Viewer Ignore</c>.
/// </summary>
internal sealed class ClipboardListener : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const uint CF_UNICODETEXT = 13;
    private const int ReadAttempts = 8;

    private static readonly uint ExcludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint HistoryFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint ViewerIgnoreFormat = RegisterClipboardFormat("Clipboard Viewer Ignore");

    private readonly IntPtr _hwnd;
    private readonly Action<ClipboardCapture> _captured;
    private readonly HwndSource _source;
    private bool _listening;
    private uint _lastSequence;

    public ClipboardListener(IntPtr hwnd, Action<ClipboardCapture> captured)
    {
        _hwnd = hwnd;
        _captured = captured;
        _source = HwndSource.FromHwnd(hwnd)!;
        _source.AddHook(Hook);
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
        if (msg == WM_CLIPBOARDUPDATE && _listening) _ = ReadAsync(GetClipboardSequenceNumber());
        return IntPtr.Zero;
    }

    /// <summary>Reads the clipboard, retrying briefly while another program has it open.</summary>
    private async Task ReadAsync(uint sequence)
    {
        if (sequence == _lastSequence) return;
        for (int attempt = 1; attempt <= ReadAttempts; attempt++)
        {
            // A newer change came in meanwhile: its own message reads it.
            if (!_listening || GetClipboardSequenceNumber() != sequence) return;
            if (TryRead(out var capture))
            {
                _lastSequence = sequence;
                try { _captured(capture); }
                catch (Exception e) { Log.Error("clipboard: recording a change", e); }
                return;
            }
            await Task.Delay(25 * attempt);
        }
        Log.Info("clipboard: couldn't open the clipboard to read a change");
    }

    private bool TryRead(out ClipboardCapture capture)
    {
        capture = default;
        if (!OpenClipboard(_hwnd)) return false;
        try
        {
            if (IsClipboardFormatAvailable(ExcludeFormat) || IsClipboardFormatAvailable(ViewerIgnoreFormat) || !AllowedInHistory())
            {
                capture = new ClipboardCapture(null, Excluded: true);
                return true;
            }
            capture = new ClipboardCapture(ReadText(), Source: OwnerName());
            return true;
        }
        finally { CloseClipboard(); }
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

    /// <summary>The program that put the text there (its file name without .exe); null for the launcher itself.</summary>
    private static string? OwnerName()
    {
        var owner = GetClipboardOwner();
        if (owner == IntPtr.Zero) return null;
        Native.GetWindowThreadProcessId(owner, out uint pid);
        if (pid == 0 || pid == Environment.ProcessId) return null;
        var (exe, _) = Native.GetProcessIdentity(owner);
        return exe is null ? null : Path.GetFileNameWithoutExtension(exe);
    }

    public void Dispose()
    {
        SetListening(false);
        _source.RemoveHook(Hook);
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
}

/// <summary>Puts text on the clipboard.</summary>
internal interface IClipboardWriter
{
    void SetText(string text);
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

    /// <summary>True when Ctrl+V was sent.</summary>
    public async Task<bool> PasteAsync(string text, IntPtr target)
    {
        clipboard.SetText(text);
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
            if ((GetAsyncKeyState(held) & 0x8000) != 0) inputs.Add(Key(held, up: true));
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
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int vk);
}
