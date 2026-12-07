using System.Runtime.InteropServices;
using System.Text.Json;

namespace GlazeLauncher;

/// <summary>The older history file (<c>clipboard.dat</c>, DPAPI-encrypted JSON for the current Windows user), read once
/// to import it into the database.</summary>
internal static class DpapiClipboardVault
{
    private static readonly byte[] Entropy = "GlazeLauncher clipboard history v1"u8.ToArray();

    internal sealed record LegacyEntry(string Text, DateTime Copied, string? Source);

    public static IReadOnlyList<LegacyEntry> Load(string path)
    {
        var json = Dpapi.Unprotect(File.ReadAllBytes(path), Entropy);
        return JsonSerializer.Deserialize<List<LegacyEntry>>(json) ?? [];
    }

    /// <summary>Writes a file in the old format (tests).</summary>
    public static void Save(string path, IEnumerable<LegacyEntry> entries) =>
        File.WriteAllBytes(path, Dpapi.Protect(JsonSerializer.SerializeToUtf8Bytes(entries.ToList()), Entropy));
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
