using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace GlazeLauncher;

/// <summary>Reads and writes <c>.lnk</c> files through the shell's <c>IShellLinkW</c> (from the older launcher).</summary>
internal static class ShellLink
{
    private const int MaxPath = 32768;
    private const uint FileAttributeDirectory = 0x10;

    /// <summary>
    /// The target stored in a <c>.lnk</c>, read without resolving it (no <c>Resolve</c>), so an unreachable network target
    /// is never contacted. Null for shell items without a file system path (Control Panel pages and the like).
    /// </summary>
    /// <param name="isDirectory">From the attributes saved in the link when it was made, if it has any.</param>
    /// <param name="iconLocation">The link's own icon file, if it names one.</param>
    public static string? ReadTarget(string lnkPath, out bool? isDirectory, out string? iconLocation)
    {
        isDirectory = null;
        iconLocation = null;
        var link = (IShellLinkW)new ShellLinkCoClass();
        try
        {
            ((IPersistFile)link).Load(lnkPath, 0);
            var path = new StringBuilder(MaxPath);
            link.GetPath(path, path.Capacity, out var data, 0);
            if (data.dwFileAttributes != 0) isDirectory = (data.dwFileAttributes & FileAttributeDirectory) != 0;
            var icon = new StringBuilder(MaxPath);
            link.GetIconLocation(icon, icon.Capacity, out _);
            if (icon.Length > 0) iconLocation = Environment.ExpandEnvironmentVariables(icon.ToString());
            return path.Length > 0 ? path.ToString() : null;
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    /// <summary>Saves a <c>.lnk</c> to <paramref name="target"/> (tests make their shortcut folders with it).</summary>
    public static void Create(string lnkPath, string target)
    {
        var link = (IShellLinkW)new ShellLinkCoClass();
        try
        {
            link.SetPath(target);
            ((IPersistFile)link).Save(lnkPath, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLinkCoClass;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindDataW
    {
        public uint dwFileAttributes;
        public FILETIME ftCreationTime;
        public FILETIME ftLastAccessTime;
        public FILETIME ftLastWriteTime;
        public uint nFileSizeHigh;
        public uint nFileSizeLow;
        public uint dwReserved0;
        public uint dwReserved1;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string cFileName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 14)] public string cAlternateFileName;
    }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, out Win32FindDataW pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, int dwReserved);
        void Resolve(IntPtr hwnd, int fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
