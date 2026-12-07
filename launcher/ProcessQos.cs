using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlazeLauncher;

/// <summary>
/// Windows throttles a background process on its own (EcoQoS: efficient cores at a low clock on a hybrid CPU) when it
/// doesn't count as part of a foreground app. Started by GlazeWM, the launcher counts as part of GlazeWM, and while it's
/// hidden its work (indexing apps, the clipboard, getting ready to open) ran about a third slower. The resident instance
/// opts out at start, as GlazeIndex does (indexer/src/qos.rs).
/// </summary>
internal static class ProcessQos
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct PowerThrottlingState
    {
        public uint Version, ControlMask, StateMask;
    }

    private const int ProcessPowerThrottling = 4;
    private const uint ExecutionSpeed = 1;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessInformation(IntPtr process, int infoClass, ref PowerThrottlingState info, int size);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>No power throttling, and at least normal priority (an idle or below-normal parent's class is inherited).
    /// Returns a line for the log; a failure is reported there, not thrown.</summary>
    public static string FullSpeed()
    {
        var state = new PowerThrottlingState { Version = 1, ControlMask = ExecutionSpeed, StateMask = 0 };
        string result = SetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>())
            ? "power throttling off"
            : $"power throttling: error {Marshal.GetLastWin32Error()}";
        try
        {
            using var self = Process.GetCurrentProcess();
            if (self.PriorityClass is ProcessPriorityClass.Idle or ProcessPriorityClass.BelowNormal)
            {
                result += $", priority class {self.PriorityClass} raised to normal";
                self.PriorityClass = ProcessPriorityClass.Normal;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            result += $", priority class: {e.Message}";
        }
        return result;
    }

    /// <summary>This process's explicit throttling state (for tests).</summary>
    internal static PowerThrottlingState Current()
    {
        var state = new PowerThrottlingState { Version = 1 };
        if (!GetProcessInformation(GetCurrentProcess(), ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>()))
            throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        return state;
    }
}
