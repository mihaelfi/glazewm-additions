using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace GlazeLauncher;

/// <summary>
/// The launcher's notification-area (tray) icon: shows that the launcher is running and gives a way in that doesn't
/// need the hotkey. A left click (or Enter on the icon) opens Settings; a right click opens a menu with Open launcher,
/// Settings, Keyboard shortcuts, Present mode (checked while on) and Quit. Plain <c>Shell_NotifyIcon</c> on a hidden window of its own, no WinForms.
/// The icon is drawn here (the launcher's steel tile and lens) at the taskbar's small-icon size, so it stays sharp at
/// any scaling, and is added again when Explorer restarts (<c>TaskbarCreated</c>) or the displays change.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    public enum Command { OpenLauncher = 1, Settings, Keys, Quit, Present, Pause, Clear, Replay }

    private const int CallbackMessage = 0x8000 + 0x54; // WM_APP + n
    private const uint IconId = 1;

    private readonly HwndSource _source;
    private readonly int _taskbarCreated;
    private readonly Action<Command> _run;
    private readonly Func<string> _hotkeyText;
    private readonly Func<bool> _presenting, _paused;
    private readonly Func<string?> _status;
    private IntPtr _icon;
    private int _iconSize;
    private bool _added;

    public TrayIcon(Action<Command> run, Func<string> hotkeyText, Func<bool>? presenting = null, Func<bool>? paused = null, Func<string?>? status = null)
    {
        _run = run;
        _hotkeyText = hotkeyText;
        _paused = paused ?? (() => false);
        _status = status ?? (() => null);
        _presenting = presenting ?? (() => false);
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // Never shown: a 0×0 hidden tool window that receives the icon's messages and Explorer's TaskbarCreated
        // broadcast (a message-only window would miss the broadcast).
        _source = new HwndSource(new HwndSourceParameters("GlazeLauncher tray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = 0x00000080,         // WS_EX_TOOLWINDOW
        });
        _source.AddHook(Hook);
        Add();
    }

    /// <summary>The hotkey or present mode changed: the tooltip says so.</summary>
    public void Refresh()
    {
        if (!_added) { Add(); return; }
        var data = NewData(NIF_TIP | NIF_SHOWTIP);
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    /// <summary>A notification from the tray icon (a restart that did or didn't happen); Windows shows it as a toast or
    /// balloon.</summary>
    public void Notify(string title, string text, bool warning = true)
    {
        if (!_added) return;
        var data = NewData(NIF_INFO);
        data.szInfoTitle = title.Length > 63 ? title[..63] : title;
        data.szInfo = text.Length > 255 ? text[..255] : text;
        data.dwInfoFlags = warning ? NIIF_WARNING : NIIF_INFO;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private string Tip()
    {
        var key = _hotkeyText();
        var tip = string.IsNullOrEmpty(key) ? "GlazeLauncher" : $"GlazeLauncher ({key})";
        return _presenting() ? tip + " · " + (_status() ?? "presenting") : tip;
    }

    private void Add()
    {
        EnsureIcon();
        var data = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        // An icon left by a previous instance of this window (Explorer restarted) is replaced, not doubled.
        Shell_NotifyIcon(NIM_DELETE, ref data);
        _added = Shell_NotifyIcon(NIM_ADD, ref data);
        if (!_added)
        {
            // Explorer isn't up yet (an early start at sign-in): TaskbarCreated adds it when the taskbar appears.
            Log.Info("tray icon: not added yet (no taskbar); waiting for TaskbarCreated");
            return;
        }
        data.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    /// <summary>Draws the icon again if the taskbar's small-icon size changed (scaling or the taskbar's monitor).</summary>
    private void EnsureIcon()
    {
        int size = SmallIconSize();
        if (_icon != IntPtr.Zero && size == _iconSize) return;
        var icon = CreateIcon(size);
        if (icon == IntPtr.Zero) return;
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = icon;
        _iconSize = size;
    }

    /// <summary>The small-icon size at the taskbar's DPI (Explorer is per-monitor aware; our system DPI is fixed at start).</summary>
    private static int SmallIconSize()
    {
        uint dpi = 0;
        var taskbar = FindWindow("Shell_TrayWnd", null);
        if (taskbar != IntPtr.Zero) dpi = Native.GetDpiForWindow(taskbar);
        if (dpi == 0) dpi = GetDpiForSystem();
        int size = GetSystemMetricsForDpi(49 /* SM_CXSMICON */, dpi);
        return size > 0 ? size : 16;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == _taskbarCreated)
        {
            Log.Info("tray icon: taskbar created; adding the icon again");
            Add();
        }
        else if (msg is WM_DISPLAYCHANGE or WM_DPICHANGED)
        {
            int before = _iconSize;
            EnsureIcon();
            if (_added && _iconSize != before)
            {
                var data = NewData(NIF_ICON);
                Shell_NotifyIcon(NIM_MODIFY, ref data);
            }
        }
        else if (msg == CallbackMessage)
        {
            // NOTIFYICON_VERSION_4: the event is in lParam's low word, the anchor point (screen pixels) in wParam.
            int notification = (int)(lParam.ToInt64() & 0xFFFF);
            switch (notification)
            {
                case NIN_SELECT or NIN_KEYSELECT:
                    _run(Command.Settings);
                    break;
                case WM_CONTEXTMENU:
                    long anchor = wParam.ToInt64();
                    ShowMenu((short)(anchor & 0xFFFF), (short)((anchor >> 16) & 0xFFFF));
                    break;
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private void ShowMenu(int x, int y)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            var key = _hotkeyText();
            AppendMenu(menu, MF_STRING, (nuint)Command.OpenLauncher, string.IsNullOrEmpty(key) ? "Open launcher" : $"Open launcher\t{key}");
            AppendMenu(menu, MF_STRING, (nuint)Command.Settings, "Settings…");
            AppendMenu(menu, MF_STRING, (nuint)Command.Keys, "Keyboard shortcuts");
            AppendMenu(menu, MF_STRING | (_presenting() ? MF_CHECKED : 0), (nuint)Command.Present, "Present mode");
            if (_presenting())
            {
                AppendMenu(menu, MF_STRING, (nuint)Command.Pause, _paused() ? "Resume presenting" : "Pause presenting");
                if (!_paused())
                {
                    AppendMenu(menu, MF_STRING, (nuint)Command.Clear, "Clear cards");
                    AppendMenu(menu, MF_STRING, (nuint)Command.Replay, "Replay last shortcut");
                }
            }
            AppendMenu(menu, MF_SEPARATOR, 0, null);
            AppendMenu(menu, MF_STRING, (nuint)Command.Quit, "Quit GlazeLauncher");
            SetMenuDefaultItem(menu, (uint)Command.Settings, 0);

            // The menu closes when it loses focus only if its owner is in front (documented TrackPopupMenu behaviour);
            // the shell let this process take the foreground for the click.
            var owner = _source.Handle;
            Native.SetForegroundWindow(owner);
            uint picked = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, x, y, owner, IntPtr.Zero);
            Native.PostMessage(owner, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero);
            if (picked != 0) _run((Command)picked);
        }
        finally { DestroyMenu(menu); }
    }

    private NOTIFYICONDATA NewData(uint flags) => new()
    {
        cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _source.Handle,
        uID = IconId,
        uFlags = flags,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = Tip(),
    };

    public void Dispose()
    {
        if (_added)
        {
            var data = NewData(0);
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }
        _source.RemoveHook(Hook);
        _source.Dispose();
        if (_icon != IntPtr.Zero) DestroyIcon(_icon);
        _icon = IntPtr.Zero;
    }

    // ---- the icon ---------------------------------------------------------------

    /// <summary>The launcher's mark at <paramref name="size"/> pixels: a chamfered steel tile (the launcher window's
    /// cut corners) with an accent lens. Rendered with WPF and handed to Windows as a PNG icon.</summary>
    internal static IntPtr CreateIcon(int size)
    {
        var png = RenderPng(size);
        return CreateIconFromResourceEx(png, (uint)png.Length, true, 0x00030000, size, size, 0);
    }

    internal static byte[] RenderPng(int size)
    {
        double s = size;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            double edge = Math.Max(1, Math.Round(s / 16));
            double h = edge / 2; // stroke centred on the pixel grid
            double cut = Math.Round(s * 0.25);
            var tile = new StreamGeometry();
            using (var g = tile.Open())
            {
                g.BeginFigure(new Point(cut, h), true, true);
                g.LineTo(new Point(s - cut, h), true, false);
                g.LineTo(new Point(s - h, cut), true, false);
                g.LineTo(new Point(s - h, s - cut), true, false);
                g.LineTo(new Point(s - cut, s - h), true, false);
                g.LineTo(new Point(cut, s - h), true, false);
                g.LineTo(new Point(h, s - cut), true, false);
                g.LineTo(new Point(h, cut), true, false);
            }
            tile.Freeze();
            var face = new LinearGradientBrush(Color.FromRgb(0x1F, 0x38, 0x51), Color.FromRgb(0x0F, 0x19, 0x26), 90);
            dc.DrawGeometry(face, new Pen(new SolidColorBrush(Color.FromRgb(0x5D, 0x9F, 0xC7)), edge), tile);

            var accent = new SolidColorBrush(Color.FromRgb(0x8F, 0xD3, 0xFF));
            double lens = s * 0.19;
            var centre = new Point(s * 0.44, s * 0.44);
            dc.DrawEllipse(null, new Pen(accent, Math.Max(1.25, s * 0.095)), centre, lens, lens);
            var handle = new Pen(accent, Math.Max(1.5, s * 0.125)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            double from = 0.44 + 0.19 * 0.75, to = 0.72;
            dc.DrawLine(handle, new Point(s * from, s * from), new Point(s * to, s * to));
        }
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    // ---- Win32 ------------------------------------------------------------------

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80, NIIF_INFO = 0x1, NIIF_WARNING = 0x2;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const int NIN_SELECT = 0x400, NIN_KEYSELECT = 0x401, WM_CONTEXTMENU = 0x7B;
    private const int WM_DISPLAYCHANGE = 0x7E, WM_DPICHANGED = 0x2E0;
    private const uint MF_STRING = 0, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_NONOTIFY = 0x80, TPM_RETURNCMD = 0x100;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "Shell_NotifyIconW")]
    private static extern bool Shell_NotifyIcon(uint message, ref NOTIFYICONDATA data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr FindWindow(string className, string? title);
    [DllImport("user32.dll")] private static extern uint GetDpiForSystem();
    [DllImport("user32.dll")] private static extern int GetSystemMetricsForDpi(int index, uint dpi);
    [DllImport("user32.dll")] private static extern IntPtr CreateIconFromResourceEx(byte[] bits, uint size, bool icon, uint version, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr icon);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "AppendMenuW")]
    private static extern bool AppendMenu(IntPtr menu, uint flags, nuint id, string? text);
    [DllImport("user32.dll")] private static extern bool SetMenuDefaultItem(IntPtr menu, uint item, uint byPosition);
    [DllImport("user32.dll")] private static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr owner, IntPtr parameters);
}
