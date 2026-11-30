using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace GlazeLauncher;

/// <summary>
/// Open tabs of every Chrome and Edge window GlazeWM manages (<see cref="BrowserProfile.All"/>), read from each window's
/// accessibility tab strip on a background thread when the launcher opens. Titles lose the browser's status suffixes
/// (" - Sleeping"); with <c>browserTabs.matchUrls</c> the window's address bar gives its active tab's URL, which is
/// matched and shown too. Enter selects the tab by its runtime ID within its original window.
/// </summary>
internal sealed class BrowserTabSearchProvider(GlazeClient glaze, WindowIdentity identity, Actions actions, SettingsStore? settings = null,
    SiteIcons? siteIcons = null, IReadOnlyList<BrowserProfile>? browsers = null)
    : IRefreshableSearchProvider
{
    /// <param name="IsActive">The window's selected tab.</param>
    /// <param name="Url">The address bar's text, on the active tab only, and only when it was read.</param>
    internal sealed record BrowserTab(WmWindow Host, uint ProcessId, string RuntimeId, string Title, bool IsActive = false, string? Url = null);

    private static readonly Condition BrowserContainers = new OrCondition(
        WithType(ControlType.Pane), WithType(ControlType.Group), WithType(ControlType.Custom),
        WithType(ControlType.ToolBar), WithType(ControlType.TitleBar), WithType(ControlType.Tab));
    private static readonly Condition BrowserContainersAndEdits = new OrCondition(BrowserContainers, WithType(ControlType.Edit));
    private static readonly Condition TabItems = WithType(ControlType.TabItem);

    private IReadOnlyList<BrowserTab> _tabs = [];
    private WmSnapshot? _requestedSnapshot;
    private Task? _refresh;

    /// <summary>The tab cache (tests set it; the app fills it from UI Automation in <see cref="RefreshAsync"/>).</summary>
    internal IReadOnlyList<BrowserTab> Tabs { get => _tabs; set => _tabs = value; }

    public int Priority => 72;
    public ResultKind Kind => ResultKind.Tab;
    public string SettingKey => ProviderSwitches.TabsKey;

    private BrowserTabSettings Options => settings?.Current.BrowserTabs ?? new();

    /// <summary>The browsers whose tabs are read (<see cref="BrowserProfile.All"/>; tests use their own data folders).</summary>
    private IReadOnlyList<BrowserProfile> Browsers => browsers ?? BrowserProfile.All;

    public Task RefreshAsync(WmSnapshot snapshot)
    {
        _requestedSnapshot = snapshot;
        return _refresh is { IsCompleted: false } ? _refresh : _refresh = RefreshPendingAsync();
    }

    private async Task RefreshPendingAsync()
    {
        while (_requestedSnapshot is { } snapshot)
        {
            _requestedSnapshot = null;
            var options = Options;
            bool readAddress = options.MatchUrls || options.SiteIcons && siteIcons is not null;
            var tabs = _tabs = await Task.Run(() => ReadTabs(snapshot, readAddress, Browsers));
            // Look the site icons up now (on their own thread), so most are ready by the time something is typed.
            if (options.SiteIcons && siteIcons is not null)
                foreach (var tab in tabs)
                    if (BrowserProfile.For(tab.Host.ProcessName, Browsers) is { } browser) siteIcons.Request(browser, tab.Url, tab.Title);
        }
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if ((context.IsHome && !context.ListAll) || context.Query.WorkspaceToken is not null || _tabs.Count == 0) yield break;

        bool matchUrls = Options.MatchUrls;
        var icons = Options.SiteIcons ? siteIcons : null;
        var urlQuery = context.Query.Text.Contains("://", StringComparison.Ordinal)
            ? UrlMatch.WithoutScheme(context.Query.Text)
            : context.Query.Text;
        var windows = context.Wm.Windows.ToDictionary(window => window.Id, StringComparer.Ordinal);
        foreach (var tab in _tabs)
        {
            var url = matchUrls && tab.IsActive && tab.Url is { } raw && UrlMatch.WithoutScheme(raw) is { Length: > 0 } shown ? shown : null;
            var match = context.IsHome ? default : Fuzzy.Match(context.Query.Text, tab.Title);
            bool matchedUrl = false;
            if (!context.IsHome && url is not null && urlQuery.Length > 0)
            {
                // The URL finds the active tab by its site or path; a title match of similar quality wins.
                var byUrl = Fuzzy.Match(urlQuery, url);
                byUrl = byUrl with { Score = byUrl.Score - 60 };
                if (byUrl.CompareTo(match) > 0)
                {
                    match = byUrl;
                    matchedUrl = true;
                }
            }
            // Long tab titles match almost anything letter by letter; in the mixed results that's noise. A scope
            // (^ or <) still shows those loose matches, below the better ones.
            if (context.Scope == SearchScope.All && match.Quality == MatchQuality.Subsequence) continue;
            if (!context.IsHome && !match.Found || !windows.TryGetValue(tab.Host.Id, out var host) || host.Handle != tab.Host.Handle) continue;

            var browserProfile = BrowserProfile.For(host.ProcessName, Browsers);
            var browser = browserProfile?.Name ?? host.ProcessName;
            var prefix = url is null ? $"{browser} tab" : $"{browser} tab (active) · ";
            yield return new ProviderResult(new ResultItem
            {
                Id = $"tab:{host.Id}:{tab.RuntimeId}",
                Title = tab.Title,
                Subtitle = url is null ? prefix : prefix + url,
                SubtitleMatchStart = matchedUrl ? prefix.Length : null,
                Badge = "ws " + context.Wm.LabelFor(host.WorkspaceName),
                UsageKey = "browser-tabs:" + host.ProcessName.ToLowerInvariant(),
                // The tab glyph says "tab" at a glance (the row's own icon); the browser is the badge on its corner.
                SourceIconPath = identity.ExePath(host),
                Glyph = "\uE774",
                // With site icons, the page's own icon replaces the glyph once found; the browser stays the badge.
                PreferredIcon = icons is not null && browserProfile is not null
                    ? new ResultIcon(() => icons.Cached(browserProfile, tab.Url, tab.Title),
                        loaded => icons.Request(browserProfile, tab.Url, tab.Title, loaded))
                    : null,
                Actions = ctx => [new ResultAction("Switch to tab", "\uE774", () => ActivateTabAsync(tab),
                    Glance: ctx.Wm.FocusedWorkspace is { } here && host.WorkspaceName is { } ws && ws != here.Name
                        ? $"Switch to tab · ws {ctx.Wm.LabelFor(ws)}" : null)],
                BadgeHere = host.WorkspaceName is not null && host.WorkspaceName == context.Wm.FocusedWorkspace?.Name,
            }, match, host);
        }
    }

    private static List<BrowserTab> ReadTabs(WmSnapshot snapshot, bool readAddress, IReadOnlyList<BrowserProfile> browsers)
    {
        var tabs = new List<BrowserTab>();
        foreach (var host in snapshot.Windows)
        {
            if (BrowserProfile.For(host.ProcessName, browsers) is not { } browser || host.Handle == 0) continue;

            try
            {
                var hwnd = new IntPtr(host.Handle);
                Native.GetWindowThreadProcessId(hwnd, out uint pid);
                if (pid == 0) continue;
                var (strip, addressBar) = FindChrome(hwnd, browser, readAddress);
                var url = addressBar is null ? null : ReadValue(addressBar);
                foreach (AutomationElement tab in FindTabs(strip))
                {
                    var title = browser.CleanTitle(tab.Cached.Name);
                    if (title.Length == 0 || RuntimeId(tab) is not { } runtimeId) continue;
                    bool active = tab.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty, ignoreDefaultValue: true) is true;
                    tabs.Add(new BrowserTab(host, pid, runtimeId, title, active, active ? url : null));
                }
            }
            catch (Exception e) when (BrowserUnavailable(e)) { }
        }
        return tabs;
    }

    private async Task ActivateTabAsync(BrowserTab tab)
    {
        var host = glaze.Snapshot.Windows.FirstOrDefault(window => window.Id == tab.Host.Id && window.Handle == tab.Host.Handle);
        if (host is null) return;

        await actions.FocusWindow(host);
        if (!await Task.Run(() => SelectTab(tab, Browsers))) Log.Info("browser tab is no longer available");
    }

    private static bool SelectTab(BrowserTab target, IReadOnlyList<BrowserProfile> browsers)
    {
        try
        {
            if (BrowserProfile.For(target.Host.ProcessName, browsers) is not { } browser) return false;
            var hwnd = new IntPtr(target.Host.Handle);
            Native.GetWindowThreadProcessId(hwnd, out uint currentPid);
            if (currentPid != target.ProcessId) return false;

            foreach (AutomationElement tab in FindTabs(FindChrome(hwnd, browser, readAddress: false).Strip))
            {
                if (RuntimeId(tab) != target.RuntimeId) continue;
                if (!tab.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern)) return false;
                ((SelectionItemPattern)pattern).Select();
                return true;
            }
        }
        catch (Exception e) when (BrowserUnavailable(e)) { }
        return false;
    }

    private static IEnumerable<AutomationElement> FindTabs(AutomationElement? strip)
    {
        if (strip is null) return [];

        var cache = new CacheRequest();
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.RuntimeIdProperty);
        cache.Add(SelectionItemPattern.Pattern);
        cache.Add(SelectionItemPattern.IsSelectedProperty);
        using (cache.Activate()) return strip.FindAll(TreeScope.Descendants, TabItems).Cast<AutomationElement>();
    }

    /// <summary>The window's tab strip and, when asked, its address bar, in one walk of the browser's own chrome.</summary>
    private static (AutomationElement? Strip, AutomationElement? AddressBar) FindChrome(IntPtr hwnd, BrowserProfile browser, bool readAddress)
    {
        AutomationElement? strip = null, addressBar = null;
        var cache = new CacheRequest();
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        using (cache.Activate())
        {
            var children = readAddress ? BrowserContainersAndEdits : BrowserContainers;
            var pending = new Queue<(AutomationElement Node, int Depth)>();
            pending.Enqueue((AutomationElement.FromHandle(hwnd), 0));
            // Walk the browser's chrome only. Document controls and the page content beneath them are skipped.
            for (int visited = 0; visited < 180 && pending.TryDequeue(out var entry); visited++)
            {
                var node = entry.Node;
                var type = node.Cached.ControlType;
                if (type == ControlType.Tab)
                {
                    if (strip is null && browser.IsTabStrip(node.Cached.ClassName)) strip = node;
                }
                else if (type == ControlType.Edit)
                {
                    if (addressBar is null && node.Cached.ClassName == browser.AddressBarClassName) addressBar = node;
                }
                else if (entry.Depth < 12)
                {
                    foreach (AutomationElement child in node.FindAll(TreeScope.Children, children))
                        pending.Enqueue((child, entry.Depth + 1));
                }
                if (strip is not null && (!readAddress || addressBar is not null)) break;
            }
        }
        return (strip, addressBar);
    }

    private static string? ReadValue(AutomationElement addressBar) =>
        addressBar.TryGetCurrentPattern(ValuePattern.Pattern, out var pattern)
        && ((ValuePattern)pattern).Current.Value?.Trim() is { Length: > 0 } value
            ? value
            : null;

    private static string? RuntimeId(AutomationElement tab) =>
        tab.GetCachedPropertyValue(AutomationElement.RuntimeIdProperty) is int[] { Length: > 0 } id
            ? string.Join('.', id)
            : null;

    private static Condition WithType(ControlType type) => new PropertyCondition(AutomationElement.ControlTypeProperty, type);

    private static bool BrowserUnavailable(Exception error) =>
        error is ElementNotAvailableException or COMException or ArgumentException or InvalidOperationException or UnauthorizedAccessException;
}
