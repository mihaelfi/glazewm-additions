using System.Runtime.InteropServices;

namespace GlazeLauncher;

internal static partial class Native
{
    // ---- shell items ---------------------------------------------------------
    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr phbm);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SIZE { public int cx, cy; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory ppv);

    /// <summary>The same item as an <see cref="OpenWith.IShellItem"/> (Open with binds its data object).</summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHCreateItemFromParsingName")]
    public static extern int ShellItemFromParsingName(string path, IntPtr pbc, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out OpenWith.IShellItem item);

    [DllImport("shell32.dll", ExactSpelling = true)]
    public static extern int SHGetKnownFolderItem(in Guid folderId, uint flags, IntPtr token, in Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItemImageFactory item);

    /// <summary>A known folder's path; free it with <see cref="Marshal.FreeCoTaskMem"/> (<see cref="KnownFolder.PathOf"/>).</summary>
    [DllImport("shell32.dll", ExactSpelling = true)]
    public static extern int SHGetKnownFolderPath(in Guid folderId, uint flags, IntPtr token, out IntPtr path);

    public const int SIIGBF_BIGGERSIZEOK = 0x1, SIIGBF_ICONONLY = 0x4;
}
