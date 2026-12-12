using System.Runtime.InteropServices;
using System.Text;

namespace GlazeLauncher;

/// <summary>
/// Which program's window a path or address opens in, by its process name ("explorer", "msedge", "Code"), so an
/// "open on workspace N" can tell its new window from the others. Null when Windows doesn't say (the caller then takes the
/// next new window).
/// </summary>
internal static class Associations
{
    public static string? ProcessFor(string target)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(target)) return null;
            if (target.StartsWith("::", StringComparison.Ordinal) || target.StartsWith("shell:", StringComparison.OrdinalIgnoreCase))
                return "explorer";
            if (Uri.TryCreate(target, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
                return ExeName(Query("http"));
            if (!Path.IsPathFullyQualified(target)) return null;
            if (Directory.Exists(target)) return "explorer";
            var ext = Path.GetExtension(target);
            if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)) return Path.GetFileNameWithoutExtension(target);
            return ext.Length > 1 && !ext.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? ExeName(Query(ext)) : null;
        }
        catch (Exception e) when (e is ArgumentException or IOException or COMException)
        {
            return null;
        }
    }

    private static string? ExeName(string? exe) =>
        exe is { Length: > 0 } && Path.GetExtension(exe).Equals(".exe", StringComparison.OrdinalIgnoreCase)
            ? Path.GetFileNameWithoutExtension(exe) : null;

    private const uint AssocStrExecutable = 2;

    /// <summary>The program that opens <paramref name="assoc"/> (an extension or a protocol), per the user's defaults.</summary>
    private static string? Query(string assoc)
    {
        uint size = 0;
        AssocQueryString(0, AssocStrExecutable, assoc, null, null, ref size);
        if (size == 0) return null;
        var buffer = new StringBuilder((int)size);
        return AssocQueryString(0, AssocStrExecutable, assoc, null, buffer, ref size) == 0 ? buffer.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int AssocQueryString(uint flags, uint str, string assoc, string? extra, StringBuilder? output, ref uint size);
}
