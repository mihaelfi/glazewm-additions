using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlazeLauncher;

/// <summary>
/// A review link (roadmap W6): pages whose address starts with <see cref="Url"/> (a pull request list,
/// <c>https://github.com/owner/repo/pull/</c>) belong to the local checkout <see cref="Folder"/>. The user writes each one;
/// nothing is guessed from names. Kept in <c>settings.json</c> (<c>reviewLinks</c>).
/// </summary>
internal sealed class ReviewLink
{
    public const int Max = 50;
    public const string Separator = "=>";

    public string Url { get; set; } = "";
    public string Folder { get; set; } = "";

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>An http(s) address without a user name or password in it.</summary>
    public static bool ValidUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0
        && uri.Host.Length > 0;

    /// <summary>A fully qualified folder (local or a share), not a device path.</summary>
    public static bool ValidFolder(string? folder) =>
        !string.IsNullOrWhiteSpace(folder) && Path.IsPathFullyQualified(folder) && !folder.StartsWith(@"\\?\", StringComparison.Ordinal)
        && !folder.StartsWith(@"\\.\", StringComparison.Ordinal);

    /// <summary>Valid links only, trimmed, each pair once, at most <see cref="Max"/>.</summary>
    public static List<ReviewLink> Clean(List<ReviewLink>? links)
    {
        var clean = new List<ReviewLink>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in links ?? [])
        {
            if (link is null) continue;
            var url = link.Url?.Trim() ?? "";
            var folder = link.Folder?.Trim().TrimEnd('\\') ?? "";
            if (folder.Length == 2 && folder[1] == ':') folder += "\\";
            if (!ValidUrl(url) || !ValidFolder(folder) || !seen.Add(url + "|" + folder) || clean.Count >= Max) continue;
            clean.Add(new ReviewLink { Url = url, Folder = folder, Unknown = link.Unknown });
        }
        return clean;
    }

    /// <summary>The settings box's text: one <c>address prefix =&gt; folder</c> per line.</summary>
    public static string Format(IEnumerable<ReviewLink> links) =>
        string.Join(Environment.NewLine, links.Select(l => $"{l.Url} {Separator} {l.Folder}"));

    /// <summary>Reads the settings box: one <c>address prefix =&gt; folder</c> per line; blank lines are skipped and each
    /// line that isn't valid is named in <paramref name="problems"/> (it isn't saved).</summary>
    public static List<ReviewLink> Parse(string text, List<string> problems)
    {
        var links = new List<ReviewLink>();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            int at = line.IndexOf(Separator, StringComparison.Ordinal);
            if (at < 0) { problems.Add($"line {i + 1}: no {Separator} between the address and the folder"); continue; }
            var url = line[..at].Trim();
            var folder = line[(at + Separator.Length)..].Trim().Trim('"');
            if (!ValidUrl(url)) { problems.Add($"line {i + 1}: the address must start with http:// or https://"); continue; }
            if (!ValidFolder(folder)) { problems.Add($"line {i + 1}: the folder must be a full path"); continue; }
            links.Add(new ReviewLink { Url = url, Folder = folder });
        }
        return Clean(links);
    }

    /// <summary>Whether <paramref name="url"/> is under the link's address: the same scheme, host (any case) and port, and a
    /// path that starts with the link's path at a whole segment (any case; <c>/repo</c> doesn't cover <c>/repo2</c>).</summary>
    public static bool Matches(string? url, string prefix)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var page) || !Uri.TryCreate(prefix, UriKind.Absolute, out var link)) return false;
        if (page.Scheme != link.Scheme || !string.Equals(page.Host, link.Host, StringComparison.OrdinalIgnoreCase) || page.Port != link.Port)
            return false;
        var path = page.AbsolutePath;
        var start = link.AbsolutePath;
        if (start == "/") return true;
        if (!path.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return false;
        return start.EndsWith('/') || path.Length == start.Length || path[start.Length] == '/';
    }

    /// <summary>Whether an editor's folder and a checkout are the same place: equal, or one inside the other (a window on a
    /// subfolder of the checkout, or on a folder that holds it). Whole path segments, any case.</summary>
    public static bool Related(string editorFolder, string checkout)
    {
        static string Norm(string p) => p.Replace('/', '\\').TrimEnd('\\') + "\\";
        var a = Norm(editorFolder);
        var b = Norm(checkout);
        return a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The <c>#</c> list's review rows (roadmap W6). Over a browser window whose tab in front is under a review link's
/// address: <b>Focus local checkout</b> (the editor window that has that folder open, from plugins that say which
/// folders they have; several: a list to pick from; none: Open local checkout with ›). Over an editor window whose folder
/// is a review link's checkout: <b>Back to review</b> for each live tab under that link's address (from the browser
/// extension; nothing is opened). Only the user's own links are used; a page's content is never read.
/// </summary>
internal sealed class ReviewLinkActions(Func<LauncherSettings> settings, PluginHost host, Actions actions,
    Func<long, IEnumerable<string>>? builtInFrontUrls = null, Func<string, bool>? folderExists = null)
{
    /// <summary>The instance the <c>#</c> list uses (set at start).</summary>
    public static ReviewLinkActions? Shared { get; set; }

    private readonly Func<string, bool> _exists = folderExists ?? Directory.Exists;

    public IEnumerable<ResultAction> For(FrontWindow front, ActionContext ctx)
    {
        var links = settings().ReviewLinks;
        if (links.Count == 0) yield break;
        long hwnd = front.Hwnd.ToInt64();
        var wm = ctx.Wm;
        var items = host.ItemsWithUrl();

        // The browser in front: the address of its tab in front, from the extension or the launcher's own reading.
        var urls = items.Where(i => i.Row.Item.Preview?.Front == true && PluginWindows.Resolve(i.Row.Item.Window, wm, requireUnique: true)?.Handle == hwnd)
            .Select(i => i.Row.Item.Url!).ToList();
        if (builtInFrontUrls is not null)
            urls.AddRange(builtInFrontUrls(hwnd).Select(u => u.Contains("://", StringComparison.Ordinal) ? u : "https://" + u));
        foreach (var link in links.Where(l => urls.Any(u => ReviewLink.Matches(u, l.Url))).DistinctBy(l => l.Folder, StringComparer.OrdinalIgnoreCase))
            yield return Checkout(link, wm);

        // The editor in front: its folders' review tabs.
        var shown = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (_, instance, folders) in host.Projects())
        {
            if (host.InstanceWindow(instance, wm)?.Handle != hwnd) continue;
            foreach (var link in links.Where(l => folders.Any(f => ReviewLink.Related(f, l.Folder))))
                foreach (var (row, search) in items.Where(i => ReviewLink.Matches(i.Row.Item.Url, link.Url)))
                    if (shown.Add($"{row.Instance.Order}:{search}:{row.Item.Id}") && BackToReview(row, search, ctx) is { } back)
                        yield return back;
        }
    }

    private ResultAction Checkout(ReviewLink link, WmSnapshot wm)
    {
        var folder = link.Folder;
        const string Title = "Focus local checkout";
        if (!folder.StartsWith(@"\\", StringComparison.Ordinal) && !_exists(folder))
            return new ResultAction(Title, Glyphs.Folder, null, Detail: $"not found: {folder}", Flags: ActionFlags.Disabled, Id: "review.checkout");
        var windows = host.Projects().Where(p => p.Folders.Any(f => ReviewLink.Related(f, folder)))
            .Select(p => host.InstanceWindow(p.Instance, wm)).OfType<WmWindow>().DistinctBy(w => w.Handle).ToList();
        if (windows.Count == 1)
        {
            var window = windows[0];
            return new ResultAction(Title, Glyphs.Switch, () => actions.FocusWindow(window), Detail: folder, Glance: Title, Id: "review.checkout");
        }
        if (windows.Count > 1)
            return new ResultAction(Title, Glyphs.Switch, null, Detail: folder, Id: "review.checkout",
                Children: () => windows.Select(w => new ResultAction(w.Title, Glyphs.Switch, () => actions.FocusWindow(w),
                    Detail: "ws " + wm.LabelFor(w.WorkspaceName), Id: "review.checkout.window")).ToList());
        // No editor says it has the folder open: open it with an app for folders.
        return OpenWith.Shared is { } openWith
            ? openWith.FolderMenu(folder) with { Title = "Open local checkout with", Detail = folder, Id = "review.checkout" }
            : new ResultAction("Open local checkout", Glyphs.Folder, () => { Actions.OpenPath(folder); return Task.CompletedTask; },
                Detail: folder, Id: "review.checkout");
    }

    /// <summary>The tab's own Enter (Switch to tab, which waits for the extension and then focuses its window), named for
    /// what it's for here.</summary>
    private ResultAction? BackToReview(PluginRow row, string search, ActionContext ctx)
    {
        var own = PluginActions.Build(host, row, search, ctx, "", host.Services);
        return own.Count == 0 ? null
            : own[0] with { Title = "Back to review", Glyph = Glyphs.Web, Detail = row.Item.Title, Glance = "Back to review", Shortcut = null,
                AlsoShortcut = null, Id = "review.back" };
    }
}
