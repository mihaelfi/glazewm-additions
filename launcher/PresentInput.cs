using System.Runtime.InteropServices;

namespace GlazeLauncher;

/// <summary>
/// Turns raw key-down and key-up events into chord presses for present mode. It drops synthetic keys (another program's
/// <c>SendInput</c>, the launcher's own paste), modifier-only presses and auto-repeat (a held key repeats its key-down
/// without a key-up between). It keeps only which keys are held, for the modifiers and the auto-repeat check; nothing
/// else about the keys is kept. Not thread-safe: one input thread.
/// </summary>
internal sealed class KeyTracker
{
    /// <summary>A key-down for a held key this soon after its last one is auto-repeat; a longer gap means its key-up was
    /// missed (the hook was paused, the PC locked), so it's a new press. Windows' longest repeat delay is 1 s.</summary>
    public const long RepeatGapMs = 1100;

    private readonly Dictionary<int, long> _held = [];
    private readonly Func<int, bool>? _physicallyDown;

    /// <param name="physicallyDown">Checks a modifier really is down (<c>GetAsyncKeyState</c>), so one whose key-up was
    /// missed doesn't stick; null in tests.</param>
    public KeyTracker(Func<int, bool>? physicallyDown = null) => _physicallyDown = physicallyDown;

    /// <summary>The modifiers held now (either side).</summary>
    public KeyMods Mods
    {
        get
        {
            var mods = KeyMods.None;
            foreach (var vk in _held.Keys) mods |= PresentKeys.ModifierOf(vk);
            return mods;
        }
    }

    /// <summary>A key event; the chord it completes, or null (a key-up, a modifier, auto-repeat or a synthetic key).</summary>
    public Chord? OnKey(int vk, bool down, bool injected, long timeMs)
    {
        if (injected || vk <= 0 || vk > 0xFE) return null;
        if (!down)
        {
            _held.Remove(vk);
            return null;
        }
        if (_held.TryGetValue(vk, out long last) && Elapsed(last, timeMs) <= RepeatGapMs)
        {
            _held[vk] = timeMs;
            return null;
        }
        _held[vk] = timeMs;
        if (PresentKeys.IsModifier(vk)) return null;
        DropStaleModifiers(timeMs);
        return new Chord(Mods, vk);
    }

    /// <summary>Milliseconds from <paramref name="from"/> to <paramref name="to"/> on Windows' 32-bit tick count, which wraps.</summary>
    private static long Elapsed(long from, long to) => unchecked((uint)(to - from));

    /// <summary>Forgets every held key (present mode turned off, or the hook was reinstalled).</summary>
    public void Reset() => _held.Clear();

    /// <summary>Seeds the modifiers already held when the hook starts.</summary>
    public void Seed(IEnumerable<int> heldModifiers, long timeMs)
    {
        foreach (var vk in heldModifiers) _held[vk] = timeMs;
    }

    private void DropStaleModifiers(long timeMs)
    {
        if (_physicallyDown is null) return;
        List<int>? stale = null;
        foreach (var (vk, at) in _held)
            if (PresentKeys.IsModifier(vk) && Elapsed(at, timeMs) > RepeatGapMs && !_physicallyDown(vk)) (stale ??= []).Add(vk);
        if (stale is not null) foreach (var vk in stale) _held.Remove(vk);
    }
}

/// <summary>A mouse button pressed down, at screen pixel (X, Y).</summary>
internal enum MouseButton { Left, Right, Middle }

internal interface IPresentInput
{
    bool Mouse { get; set; }
    bool MouseAvailable { get; }
    event Action<bool>? Reinstalled;
    bool Start();
    void Stop();
    void Reinstall();
}

/// <summary>
/// Present mode's low-level keyboard (<c>WH_KEYBOARD_LL</c>) and mouse (<c>WH_MOUSE_LL</c>) hooks, on one thread of their
/// own with a message loop, installed only while present mode is on. A hook procedure only posts the event to that
/// thread's queue and returns <c>CallNextHookEx</c> at once, so the work (the <see cref="KeyTracker"/>, the catalog) runs
/// after the key has already gone on to its window: present mode never adds input lag, and Windows never drops the hook
/// for being slow. Key events are never logged.
/// </summary>
internal sealed class InputHooks : IDisposable, IPresentInput
{
    private const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
    private const int WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_SYSKEYDOWN = 0x0104, WM_SYSKEYUP = 0x0105;
    private const int WM_LBUTTONDOWN = 0x0201, WM_RBUTTONDOWN = 0x0204, WM_MBUTTONDOWN = 0x0207;
    private const int WM_QUIT = 0x0012;
    private const int WM_APP_KEY = 0x8000 + 0x71, WM_APP_MOUSE = 0x8000 + 0x72, WM_APP_REINSTALL = 0x8000 + 0x73;
    private const uint LLKHF_INJECTED = 0x10, LLMHF_INJECTED = 0x01;

    private readonly Action<Chord> _onChord;
    private readonly Action<MouseButton, int, int> _onClick;
    private readonly HookProc _keyboardProc, _mouseProc;
    private readonly ManualResetEventSlim _started = new();
    private readonly KeyTracker _tracker = new(Native.IsKeyDown);
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _keyboardHook, _mouseHook;
    private volatile bool _mouse, _stopping;

    /// <param name="onChord">A recognised press (on the hook thread; keep it quick).</param>
    /// <param name="onClick">A mouse button went down (on the hook thread), while <see cref="Mouse"/> is on.</param>
    public InputHooks(Action<Chord> onChord, Action<MouseButton, int, int> onClick)
    {
        _onChord = onChord;
        _onClick = onClick;
        _keyboardProc = KeyboardProc;
        _mouseProc = MouseProc;
    }

    public event Action<bool>? Reinstalled;
    public bool MouseAvailable => _mouseHook != IntPtr.Zero;
    public bool Running => _thread is not null;

    /// <summary>Whether the mouse hook is wanted (the click ripple). Changing it reinstalls the hooks.</summary>
    public bool Mouse
    {
        get => _mouse;
        set
        {
            if (_mouse == value) return;
            _mouse = value;
            Reinstall();
        }
    }

    /// <summary>Starts the hook thread; false (logged) when Windows refused the keyboard hook.</summary>
    public bool Start()
    {
        if (_thread is not null) return true;
        bool ok = false;
        _stopping = false;
        _started.Reset();
        _thread = new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            ok = Install();
            _started.Set();
            if (!ok || _stopping) { Uninstall(); return; }
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                try { Handle(msg); }
                catch (Exception e) { Log.Error("present mode input", e); }
            }
            Uninstall();
        })
        { IsBackground = true, Name = "present-mode input" };
        _thread.Start();
        if (!_started.Wait(TimeSpan.FromSeconds(5))) { Stop(); return false; }
        if (!ok)
        {
            _thread.Join(1000);
            _thread = null;
        }
        return ok;
    }

    /// <summary>Removes the hooks and ends the thread.</summary>
    public void Stop()
    {
        var thread = _thread;
        if (thread is null) return;
        _stopping = true;
        PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        thread.Join(2000);
        _thread = null;
    }

    /// <summary>Installs the hooks again, so they're called before hooks installed since (GlazeWM's, after it restarted:
    /// it swallows the keys it binds, and a hook called after it never sees them).</summary>
    public void Reinstall()
    {
        if (_thread is not null) PostThreadMessage(_threadId, WM_APP_REINSTALL, IntPtr.Zero, IntPtr.Zero);
    }

    public void Dispose() => Stop();

    private bool Install()
    {
        var module = Native.GetModuleHandle(null);
        _keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, _keyboardProc, module, 0);
        if (_keyboardHook == IntPtr.Zero)
        {
            Log.Error($"present mode: the keyboard hook was refused (error {Marshal.GetLastWin32Error()})");
            return false;
        }
        if (_mouse)
        {
            _mouseHook = SetWindowsHookEx(WH_MOUSE_LL, _mouseProc, module, 0);
            if (_mouseHook == IntPtr.Zero) Log.Error($"present mode: the mouse hook was refused (error {Marshal.GetLastWin32Error()})");
        }
        _tracker.Reset();
        _tracker.Seed(HeldModifiers(), unchecked((uint)Environment.TickCount));
        return true;
    }

    private void Uninstall()
    {
        if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
        if (_mouseHook != IntPtr.Zero) UnhookWindowsHookEx(_mouseHook);
        _keyboardHook = _mouseHook = IntPtr.Zero;
        _tracker.Reset();
    }

    private static IEnumerable<int> HeldModifiers()
    {
        foreach (var vk in new[] { PresentKeys.VK_LSHIFT, PresentKeys.VK_RSHIFT, PresentKeys.VK_LCONTROL, PresentKeys.VK_RCONTROL,
                     PresentKeys.VK_LMENU, PresentKeys.VK_RMENU, PresentKeys.VK_LWIN, PresentKeys.VK_RWIN })
            if (Native.IsKeyDown(vk)) yield return vk;
    }

    private void Handle(MSG msg)
    {
        switch (msg.message)
        {
            case WM_APP_KEY:
                long packed = msg.wParam.ToInt64();
                var chord = _tracker.OnKey((int)(packed & 0xFF), (packed & 0x100) != 0, (packed & 0x200) != 0, msg.lParam.ToInt64());
                if (chord is { } c) _onChord(c);
                break;
            case WM_APP_MOUSE:
                long point = msg.lParam.ToInt64();
                _onClick((MouseButton)msg.wParam.ToInt32(), (short)(point & 0xFFFF), (short)((point >> 16) & 0xFFFF));
                break;
            case WM_APP_REINSTALL:
                Uninstall();
                Reinstalled?.Invoke(Install());
                break;
        }
    }

    // The hook procedures: read the event, post it, pass it on. Nothing else.

    private IntPtr KeyboardProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int message = wParam.ToInt32();
            bool down = message is WM_KEYDOWN or WM_SYSKEYDOWN;
            if (down || message is WM_KEYUP or WM_SYSKEYUP)
            {
                var data = Marshal.PtrToStructure<KBDLLHOOKSTRUCT>(lParam);
                long packed = (data.vkCode & 0xFF) | (down ? 0x100u : 0) | ((data.flags & LLKHF_INJECTED) != 0 ? 0x200u : 0);
                PostThreadMessage(_threadId, WM_APP_KEY, new IntPtr(packed), new IntPtr(data.time));
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private IntPtr MouseProc(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0)
        {
            int message = wParam.ToInt32();
            if (message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN)
            {
                var data = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
                if ((data.flags & LLMHF_INJECTED) == 0)
                {
                    var button = message switch { WM_RBUTTONDOWN => MouseButton.Right, WM_MBUTTONDOWN => MouseButton.Middle, _ => MouseButton.Left };
                    long point = (uint)(data.pt.X & 0xFFFF) | ((long)(uint)(data.pt.Y & 0xFFFF) << 16);
                    PostThreadMessage(_threadId, WM_APP_MOUSE, new IntPtr((int)button), new IntPtr(point));
                }
            }
        }
        return CallNextHookEx(IntPtr.Zero, code, wParam, lParam);
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct KBDLLHOOKSTRUCT { public uint vkCode, scanCode, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT { public Native.POINT pt; public uint mouseData, flags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public int message; public IntPtr wParam, lParam; public uint time; public Native.POINT pt; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint threadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, int msg, IntPtr wParam, IntPtr lParam);
}
