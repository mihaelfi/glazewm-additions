using System.Text.Json;
using System.Text.Json.Nodes;

namespace GlazeLauncher;

/// <summary>
/// The browser extension's native messaging host is <c>GlazeBrowserHost.exe</c> (repository folder <c>browser-host/</c>),
/// not the launcher: the browser keeps the host running as long as the extension's port is open, so a host started from the
/// launcher's folder would lock its files against updates. The host is deployed next to the launcher and copied from there
/// into a folder of its own, <c>%LOCALAPPDATA%\GlazeLauncher\browser-host\</c>, which the host manifest
/// (<c>browser\com.glazelauncher.browser.json</c>, written by the installer or <c>Register-Host.ps1</c>) names.
/// <see cref="Refresh"/> keeps that copy current: a copy a browser is running is renamed aside (Windows allows renaming a
/// running exe) and the new one takes its name, so the next port the browser opens runs the new host; leftovers are
/// deleted once nothing runs them. Nothing happens while the host isn't registered (no manifest).
/// </summary>
internal static class BrowserHostSetup
{
    public const string ExeName = "GlazeBrowserHost.exe";
    public const string HostName = "com.glazelauncher.browser";
    private const string LauncherExe = "GlazeLauncher.exe";
    private const string OldSuffix = ".old-";

    public static string Folder(string dataDir) => Path.Combine(dataDir, "browser-host");
    public static string ManifestPath(string dataDir) => Path.Combine(dataDir, "browser", HostName + ".json");

    /// <summary>The browser starts its native host with the extension's origin as the first argument. Older builds were
    /// the host themselves, so a browser may still start the launcher this way until its manifest is moved.</summary>
    public static bool IsBrowserLaunch(IReadOnlyList<string> args) =>
        args.Count >= 1 && args[0].StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase);

    /// <summary>When the host is registered: copies <see cref="ExeName"/> from <paramref name="launcherDir"/> into
    /// <see cref="Folder"/> if it differs, and points a manifest that still names the launcher (an older build) at the copy.
    /// Never throws; returns what it did, for the log.</summary>
    public static string Refresh(string launcherDir, string dataDir, DateTime now)
    {
        try
        {
            var manifest = ManifestPath(dataDir);
            if (!File.Exists(manifest)) return "not registered";
            var source = Path.Combine(launcherDir, ExeName);
            if (!File.Exists(source)) return $"{ExeName} isn't next to the launcher; the host manifest is left as it is";
            var folder = Folder(dataDir);
            var target = Path.Combine(folder, ExeName);
            var done = new List<string>();
            if (!SameContent(source, target))
            {
                Directory.CreateDirectory(folder);
                done.Add(Replace(source, target, now) ? "updated (the running copy moved aside)" : "updated");
            }
            DeleteLeftovers(folder);
            if (MoveManifest(manifest, target)) done.Add("manifest moved from the launcher to the host");
            return done.Count == 0 ? "current" : string.Join("; ", done);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            return $"not refreshed ({e.Message})";
        }
    }

    private static bool SameContent(string a, string b)
    {
        var (infoA, infoB) = (new FileInfo(a), new FileInfo(b));
        return infoB.Exists && infoA.Length == infoB.Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
    }

    /// <summary>Puts a copy of <paramref name="source"/> at <paramref name="target"/>. True when the old copy was running
    /// (locked) and was renamed aside first.</summary>
    private static bool Replace(string source, string target, DateTime now)
    {
        var staged = target + ".new";
        File.Copy(source, staged, overwrite: true);
        try
        {
            File.Move(staged, target, overwrite: true);
            return false;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            File.Move(target, $"{target}{OldSuffix}{now:yyyyMMdd-HHmmss}", overwrite: true);
            File.Move(staged, target);
            return true;
        }
    }

    private static void DeleteLeftovers(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var old in Directory.EnumerateFiles(folder, ExeName + OldSuffix + "*"))
        {
            try { File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still running; next time
        }
    }

    /// <summary>A manifest from an older build names the launcher itself; it now names the host's copy. A manifest naming
    /// anything else (a host built by hand, for development) is left alone.</summary>
    private static bool MoveManifest(string manifest, string host)
    {
        var json = JsonNode.Parse(File.ReadAllText(manifest)) as JsonObject;
        var path = json?["path"]?.GetValue<string>();
        if (json is null || path is null || !string.Equals(Path.GetFileName(path), LauncherExe, StringComparison.OrdinalIgnoreCase)) return false;
        json["path"] = host;
        var staged = manifest + ".new";
        File.WriteAllText(staged, json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        File.Move(staged, manifest, overwrite: true);
        return true;
    }
}
