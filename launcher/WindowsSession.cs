using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace GlazeLauncher;

/// <summary>What the Windows actions do (<see cref="WindowsActionSearchProvider"/>).</summary>
internal enum SessionAction { Lock, Sleep, Hibernate, ShutDown, Restart, SignOut, ScreenOff, EmptyRecycleBin }

/// <summary>What's in the Recycle Bin on every drive. A class, so the background refresh replaces it in one step.</summary>
internal sealed record RecycleBinInfo(long Items, long Bytes);

/// <summary>The power and session calls behind the Windows actions: the real one is <see cref="WindowsSession"/>; tests use
/// a fake, so nothing ever locks, sleeps, shuts down or empties the Recycle Bin during a test.</summary>
internal interface IWindowsSession
{
    /// <summary>Sleep is offered: S1–S3 sleep, or Modern Standby (S0 low power idle).</summary>
    bool CanSleep { get; }
    /// <summary>Hibernate is turned on in Windows (<c>powercfg /h on</c>).</summary>
    bool CanHibernate { get; }
    /// <summary>Null when Windows can't say.</summary>
    RecycleBinInfo? RecycleBin();
    Task Run(SessionAction action);
}

/// <summary>
/// The Win32 calls, none of which needs administrator rights: <c>LockWorkStation</c>, <c>SetSuspendState</c>,
/// <c>ExitWindowsEx</c> (with the shutdown privilege every user holds, enabled on the launcher's own token first),
/// <c>SHEmptyRecycleBin</c> and <c>SC_MONITORPOWER</c>. Shutting down, restarting and signing out ask every app to close
/// as the Start menu does (no <c>EWX_FORCE</c>): an app with unsaved work can still stop it.
/// </summary>
internal sealed class WindowsSession(Func<IntPtr> window) : IWindowsSession
{
    /// <summary>Lets the Enter that ran the action come up first, or its key-up would wake the screen at once.</summary>
    private static readonly TimeSpan ScreenOffDelay = TimeSpan.FromMilliseconds(500);

    public bool CanSleep => IsPwrSuspendAllowed() || ModernStandby;
    public bool CanHibernate => IsPwrHibernateAllowed();

    /// <summary>S0 low power idle: no S3 sleep, and <c>SetSuspendState</c> fails (or hibernates). Windows enters this
    /// standby when the screen turns off, so Sleep turns the screen off there.</summary>
    internal static bool ModernStandby
    {
        get
        {
            var caps = new byte[128]; // SYSTEM_POWER_CAPABILITIES is 76 bytes
            return GetPwrCapabilities(caps) && caps[AoAcOffset] != 0;
        }
    }

    public RecycleBinInfo? RecycleBin()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        return SHQueryRecycleBin(null, ref info) == 0 ? new RecycleBinInfo(info.i64NumItems, info.i64Size) : null;
    }

    public Task Run(SessionAction action)
    {
        Log.Info($"windows action: {action}");
        return action switch
        {
            SessionAction.Lock => Check(LockWorkStation(), "LockWorkStation"),
            SessionAction.Sleep when IsPwrSuspendAllowed() => Task.Run(() => Check(SetSuspendState(false, false, false), "SetSuspendState")),
            SessionAction.Sleep => ScreenOff(),
            SessionAction.Hibernate => Task.Run(() => Check(SetSuspendState(true, false, false), "SetSuspendState")),
            SessionAction.ShutDown => Task.Run(() => Exit(EWX_SHUTDOWN | EWX_POWEROFF | (FastStartup() ? EWX_HYBRID_SHUTDOWN : 0))),
            SessionAction.Restart => Task.Run(() => Exit(EWX_REBOOT)),
            SessionAction.SignOut => Task.Run(() => Exit(EWX_LOGOFF)),
            SessionAction.ScreenOff => ScreenOff(),
            SessionAction.EmptyRecycleBin => EmptyRecycleBin(),
            _ => Task.CompletedTask,
        };
    }

    private static Task Check(bool ok, string call)
    {
        if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error(), call + " failed");
        return Task.CompletedTask;
    }

    /// <summary>Posted to the launcher's own window (hidden by now, but a top-level window whose default handling turns the
    /// screens off), not broadcast: a broadcast waits on every window, hung ones too.</summary>
    private async Task ScreenOff()
    {
        await Task.Delay(ScreenOffDelay);
        var hwnd = window();
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("no window for SC_MONITORPOWER");
        Native.PostMessage(hwnd, WM_SYSCOMMAND, SC_MONITORPOWER, MonitorOff);
    }

    /// <summary>Our second Enter is the confirmation, so Windows doesn't ask again; its progress window and sound stay.
    /// On a thread of its own (STA, as the shell wants): emptying a big bin takes a while, and the launcher's UI and its
    /// shell worker must not wait for it.</summary>
    private static Task EmptyRecycleBin()
    {
        var done = new TaskCompletionSource();
        var thread = new Thread(() =>
        {
            int hr = SHEmptyRecycleBin(IntPtr.Zero, null, SHERB_NOCONFIRMATION);
            // S_FALSE or E_UNEXPECTED when it was already empty.
            if (hr is 0 or 1 or unchecked((int)0x8000FFFF)) done.SetResult();
            else done.SetException(Marshal.GetExceptionForHR(hr) ?? new Win32Exception(hr));
        }) { IsBackground = true, Name = "empty recycle bin" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Fast Startup: Shut down then works like the Start menu's (a hybrid shutdown).</summary>
    private static bool FastStartup()
    {
        try
        {
            return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Power",
                "HiberbootEnabled", 0) is int on && on != 0;
        }
        catch (Exception e) when (e is System.Security.SecurityException or IOException)
        {
            return false;
        }
    }

    private static void Exit(uint flags)
    {
        if (flags != EWX_LOGOFF) EnableShutdownPrivilege();
        if (!ExitWindowsEx(flags, SHTDN_REASON_FLAG_PLANNED))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "ExitWindowsEx failed");
    }

    private static void EnableShutdownPrivilege()
    {
        if (!OpenProcessToken(GetCurrentProcess(), TOKEN_ADJUST_PRIVILEGES | TOKEN_QUERY, out var token))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenProcessToken failed");
        try
        {
            if (!LookupPrivilegeValue(null, "SeShutdownPrivilege", out long luid))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "LookupPrivilegeValue failed");
            var privileges = new TOKEN_PRIVILEGES { PrivilegeCount = 1, Luid = luid, Attributes = SE_PRIVILEGE_ENABLED };
            bool ok = AdjustTokenPrivileges(token, false, ref privileges, 0, IntPtr.Zero, IntPtr.Zero);
            int error = Marshal.GetLastWin32Error();
            // Succeeds without assigning when the account doesn't hold the privilege.
            if (!ok || error == ERROR_NOT_ALL_ASSIGNED) throw new Win32Exception(error, "this account can't shut down Windows");
        }
        finally { CloseHandle(token); }
    }

    // ---- interop -----------------------------------------------------------------

    private const int WM_SYSCOMMAND = 0x0112;
    private static readonly IntPtr SC_MONITORPOWER = new(0xF170), MonitorOff = new(2);
    private const uint EWX_LOGOFF = 0, EWX_SHUTDOWN = 0x1, EWX_REBOOT = 0x2, EWX_POWEROFF = 0x8, EWX_HYBRID_SHUTDOWN = 0x400000;
    private const uint SHTDN_REASON_FLAG_PLANNED = 0x80000000;
    private const uint TOKEN_ADJUST_PRIVILEGES = 0x20, TOKEN_QUERY = 0x8, SE_PRIVILEGE_ENABLED = 0x2;
    private const int ERROR_NOT_ALL_ASSIGNED = 1300;
    private const int SHERB_NOCONFIRMATION = 0x1;
    /// <summary>SYSTEM_POWER_CAPABILITIES.AoAc: fifteen BOOLEANs, two throttle BYTEs, FastSystemS4, Hiberboot,
    /// WakeAlarmPresent, then AoAc.</summary>
    private const int AoAcOffset = 20;

    [StructLayout(LayoutKind.Sequential)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct TOKEN_PRIVILEGES { public uint PrivilegeCount; public long Luid; public uint Attributes; }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool LockWorkStation();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool ExitWindowsEx(uint flags, uint reason);
    [DllImport("powrprof.dll", SetLastError = true)] private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);
    [DllImport("powrprof.dll")] private static extern bool IsPwrSuspendAllowed();
    [DllImport("powrprof.dll")] private static extern bool IsPwrHibernateAllowed();
    [DllImport("powrprof.dll")] private static extern bool GetPwrCapabilities([Out] byte[] capabilities);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? rootPath, int flags);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? rootPath, ref SHQUERYRBINFO info);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool LookupPrivilegeValue(string? system, string name, out long luid);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AdjustTokenPrivileges(IntPtr token, bool disableAll, ref TOKEN_PRIVILEGES state, uint length, IntPtr previous, IntPtr returnLength);
}
