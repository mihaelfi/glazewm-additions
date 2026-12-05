#requires -Version 5.1
$ErrorActionPreference = 'Stop'

# Check the same Win32 monitor properties GlazeWM checks before creating workspaces.
if (!('GlazeSetupDisplay' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;

public static class GlazeSetupDisplay {
    [StructLayout(LayoutKind.Sequential)]
    private struct Rect {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo {
        public int Size;
        public Rect Bounds, WorkArea;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Adapter;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string Description;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    private delegate bool MonitorCallback(IntPtr monitor, IntPtr dc, IntPtr bounds, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorCallback callback, IntPtr data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string adapter, uint index, ref DisplayDevice device, uint flags);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr monitor, int kind, out uint x, out uint y);

    public static string[] Check() {
        var monitors = new List<IntPtr>();
        if (!EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, dc, bounds, data) => {
            monitors.Add(monitor);
            return true;
        }, IntPtr.Zero)) {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "EnumDisplayMonitors failed.");
        }

        var lines = new List<string>();
        lines.Add("Windows monitor handles: " + monitors.Count);
        foreach (IntPtr monitor in monitors) {
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (!GetMonitorInfo(monitor, ref info)) {
                lines.Add("GetMonitorInfo failed: " + Marshal.GetLastWin32Error());
                continue;
            }

            const uint Active = 1;
            const uint GetDeviceInterfaceName = 1;
            uint deviceCount = 0;
            uint activeCount = 0;
            while (true) {
                var device = new DisplayDevice { Size = Marshal.SizeOf(typeof(DisplayDevice)) };
                if (!EnumDisplayDevices(info.Adapter, deviceCount, ref device, GetDeviceInterfaceName)) break;
                deviceCount++;
                if ((device.Flags & Active) != 0) activeCount++;
            }

            uint dpiX, dpiY;
            int dpiResult = GetDpiForMonitor(monitor, 0, out dpiX, out dpiY);
            lines.Add(String.Format("{0}: active monitor devices {1}/{2}; DPI {3}",
                info.Adapter, activeCount, deviceCount,
                dpiResult == 0 ? dpiY.ToString() : "failed (0x" + dpiResult.ToString("X8") + ")"));
        }
        return lines.ToArray();
    }
}
'@
}

Write-Host "Windows build $([Environment]::OSVersion.Version.Build). Session $env:SESSIONNAME."
[GlazeSetupDisplay]::Check() | Write-Host
