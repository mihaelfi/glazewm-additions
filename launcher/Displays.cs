using System.Runtime.InteropServices;

namespace GlazeLauncher;

/// <summary>A connected display. <see cref="Id"/> is the monitor's device path (stable across restarts and display
/// changes, unlike <c>\\.\DISPLAY2</c> or an index), <see cref="Name"/> its friendly name from its EDID ("DELL U2720Q"),
/// <see cref="Number"/> the number in <c>\\.\DISPLAYn</c> (what Windows' display settings usually show).</summary>
internal sealed record DisplayInfo(string Id, int Number, string Name, PixelRect Bounds, double Scale, bool Primary)
{
    /// <summary>"2 · DELL U2720Q · 2560×1440 · 150 %", with " · primary" on the primary display.</summary>
    public string Label
    {
        get
        {
            var parts = new List<string> { Number.ToString() };
            if (Name.Length > 0) parts.Add(Name);
            parts.Add($"{Bounds.Width}×{Bounds.Height}");
            parts.Add($"{Math.Round(Scale * 100)} %");
            if (Primary) parts.Add("primary");
            return string.Join(" · ", parts);
        }
    }


    public WmMonitor ToMonitor() => new(Bounds.Left, Bounds.Top, Bounds.Width, Bounds.Height, Scale, false);
}

/// <summary>
/// Which display present mode draws on (<c>presentMode.display</c>): <see cref="Focus"/> (the screen you're working on,
/// the default), <see cref="Primary"/>, or one display by its <see cref="DisplayInfo.Id"/>. A display that isn't
/// connected falls back to following focus until it's back. Pure apart from <see cref="List"/>.
/// </summary>
internal static class Displays
{
    public const string Focus = "focus", Primary = "primary";

    /// <summary>The display a setting picks: null to follow focus. <c>Missing</c>: a specific display was chosen but
    /// isn't connected (so focus is followed). Matched by device path only: a second monitor of the same model has the
    /// same hardware ID, so a model match could pick the wrong one; a monitor moved to another port is chosen again.</summary>
    public static (DisplayInfo? Display, bool Missing) Resolve(string? setting, IReadOnlyList<DisplayInfo> displays)
    {
        var value = setting?.Trim() ?? "";
        if (value.Length == 0 || value.Equals(Focus, StringComparison.OrdinalIgnoreCase)) return (null, false);
        if (value.Equals(Primary, StringComparison.OrdinalIgnoreCase))
            return (displays.FirstOrDefault(d => d.Primary) ?? displays.FirstOrDefault(), false);
        if (displays.FirstOrDefault(d => string.Equals(d.Id, value, StringComparison.OrdinalIgnoreCase)) is { } exact) return (exact, false);
        return (null, true);
    }

    /// <summary>Whether a click at (x, y) gets a ripple: everywhere while following focus (<paramref name="area"/> null),
    /// otherwise only on the display the overlay is on.</summary>
    public static bool RippleShows(PixelRect? area, int x, int y) =>
        area is not { } r || x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    /// <summary>Where a display sits, for telling two of the same model apart: "on the left", "in the middle", "on the
    /// right" (displays side by side), or "2nd from the left".</summary>
    public static string Position(DisplayInfo display, IReadOnlyList<DisplayInfo> displays)
    {
        if (displays.Count <= 1) return "the only display";
        var order = displays.OrderBy(d => d.Bounds.Left).ThenBy(d => d.Bounds.Top).ToList();
        int i = order.FindIndex(d => d.Id == display.Id);
        if (i < 0) return "";
        if (i == 0) return "on the left";
        if (i == order.Count - 1) return "on the right";
        if (order.Count == 3) return "in the middle";
        return i switch { 1 => "2nd from the left", 2 => "3rd from the left", _ => $"{i + 1}th from the left" };
    }

    /// <summary>The connected displays, by number. Empty if Windows can't say.</summary>
    public static List<DisplayInfo> List()
    {
        var names = TargetNames();
        var list = new List<DisplayInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (!GetMonitorInfo(monitor, ref info)) return true;
            var gdi = info.szDevice ?? "";
            names.TryGetValue(gdi, out var target);
            int number = int.TryParse(new string(gdi.Reverse().TakeWhile(char.IsAsciiDigit).Reverse().ToArray()), out int n) ? n : list.Count + 1;
            double scale = GetDpiForMonitor(monitor, 0, out uint dpi, out _) == 0 && dpi > 0 ? dpi / 96.0 : 1.0;
            var r = info.rcMonitor;
            list.Add(new DisplayInfo(target.Path is { Length: > 0 } path ? path : gdi, number, target.Name ?? "",
                new PixelRect(r.Left, r.Top, r.Right, r.Bottom), scale, (info.dwFlags & 1) != 0));
            return true;
        }, IntPtr.Zero);
        return list.OrderBy(d => d.Number).ToList();
    }

    /// <summary>For each active display source (<c>\\.\DISPLAY2</c>), its monitor's device path and friendly name.</summary>
    private static Dictionary<string, (string? Path, string? Name)> TargetNames()
    {
        var result = new Dictionary<string, (string?, string?)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out uint pathCount, out uint modeCount) != 0) return result;
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            if (QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero) != 0) return result;
            for (int i = 0; i < pathCount; i++)
            {
                var source = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
                {
                    header = new() { type = 1, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(), adapterId = paths[i].sourceAdapter, id = paths[i].sourceId },
                };
                if (DisplayConfigGetDeviceInfo(ref source) != 0 || result.ContainsKey(source.viewGdiDeviceName)) continue;
                var target = new DISPLAYCONFIG_TARGET_DEVICE_NAME
                {
                    header = new() { type = 2, size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(), adapterId = paths[i].targetAdapter, id = paths[i].targetId },
                };
                result[source.viewGdiDeviceName] = DisplayConfigGetDeviceInfo(ref target) == 0
                    ? (target.monitorDevicePath, target.monitorFriendlyDeviceName?.Trim())
                    : (null, null);
            }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
        return result;
    }

    private const uint QDC_ONLY_ACTIVE_PATHS = 2;

    [StructLayout(LayoutKind.Sequential)] private struct LUID { public uint Low; public int High; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_PATH_INFO
    {
        public LUID sourceAdapter; public uint sourceId, sourceModeIdx, sourceStatus;
        public LUID targetAdapter; public uint targetId, targetModeIdx, outputTechnology, rotation, scaling;
        public uint refreshNumerator, refreshDenominator, scanLineOrdering; public int targetAvailable; public uint targetStatus;
        public uint flags;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct DISPLAYCONFIG_MODE_INFO { [FieldOffset(0)] public uint infoType; }

    [StructLayout(LayoutKind.Sequential)]
    private struct DISPLAYCONFIG_DEVICE_INFO_HEADER { public uint type, size; public LUID adapterId; public uint id; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_SOURCE_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAYCONFIG_TARGET_DEVICE_NAME
    {
        public DISPLAYCONFIG_DEVICE_INFO_HEADER header;
        public uint flags, outputTechnology;
        public ushort edidManufactureId, edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public Native.RECT rcMonitor, rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern int GetDisplayConfigBufferSizes(uint flags, out uint paths, out uint modes);
    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(uint flags, ref uint pathCount, [Out] DISPLAYCONFIG_PATH_INFO[] paths,
        ref uint modeCount, [Out] DISPLAYCONFIG_MODE_INFO[] modes, IntPtr topology);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_SOURCE_DEVICE_NAME request);
    [DllImport("user32.dll")] private static extern int DisplayConfigGetDeviceInfo(ref DISPLAYCONFIG_TARGET_DEVICE_NAME request);
    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFOEX info);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint dpiX, out uint dpiY);
}
