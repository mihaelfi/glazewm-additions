using System.Runtime.InteropServices;
using System.Windows.Automation;
using BrowserTab = GlazeLauncher.BrowserTabSearchProvider.BrowserTab;

namespace GlazeLauncher;

/// <summary>The live browser calls the favorites' check at Enter makes (<see cref="BrowserTabReader"/>; tests fake them).
/// All blocking: call them off the UI thread.</summary>
internal interface IBrowserTabControl
{
    string? ReadAddress(WmWindow window);
    IReadOnlyList<BrowserTab> TabsOf(WmWindow window);
    bool Select(BrowserTab tab);
    /// <summary>The window's browser profile (<see cref="WindowProfile.Unknown"/> when it can't be told).</summary>
    WindowProfile ProfileOf(WmWindow window) => WindowProfile.Unknown;
}

/// <summary>
/// The open tabs of every Chrome and Edge window GlazeWM manages (<see cref="BrowserProfile.All"/>), read from each
/// window's accessibility tab strip on a background thread when the launcher opens. Shared by browser tab results and
/// favorites: requests for the snapshot already being read join that read, so a launcher open walks each window once.
/// The address bar (the active tab's URL) is read when the caller or a registered demand (<see cref="WantAddress"/>)
/// needs it.
/// </summary>
internal sealed class BrowserTabReader(IReadOnlyList<BrowserProfile>? browsers = null) : IBrowserTabControl
{
    private static readonly Condition BrowserContainers = new OrCondition(
        WithType(ControlType.Pane), WithType(ControlType.Group), WithType(ControlType.Custom),
        WithType(ControlType.ToolBar), WithType(ControlType.TitleBar), WithType(ControlType.Tab));
    private static readonly Condition BrowserContainersAndEdits = new OrCondition(BrowserContainers, WithType(ControlType.Edit));
    private static readonly Condition TabItems = WithType(ControlType.TabItem);
    private static readonly Condition ContainersAndButtons = new OrCondition(BrowserContainers, WithType(ControlType.Button));

    private readonly object _gate = new();
    /// <summary>Windows whose profile is known, by handle (with the process, in case a handle is reused): a browser
    /// window's profile never changes, so it's worked out once.</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<long, (uint ProcessId, string WindowId, WindowProfile Profile)> _profiles = new();
    private readonly List<Func<bool>> _addressDemands = [];
    private IReadOnlyList<BrowserTab> _tabs = [];
    private WmSnapshot? _pending, _reading;
    private bool _pendingAddress, _readingAddress, _running;
    private Task _refresh = Task.CompletedTask;

    /// <summary>The browsers whose tabs are read (<see cref="BrowserProfile.All"/>; tests use their own data folders).</summary>
    public IReadOnlyList<BrowserProfile> Browsers => browsers ?? BrowserProfile.All;

    /// <summary>The tab cache (tests set it; the app fills it from UI Automation in <see cref="RefreshAsync"/>).</summary>
    public IReadOnlyList<BrowserTab> Tabs { get => _tabs; set => _tabs = value; }

    /// <summary>Test seam: reads the tabs of a snapshot (with the address bar or not), on a pool thread.</summary>
    internal Func<WmSnapshot, bool, IReadOnlyList<BrowserTab>>? ReadOverride { get; init; }

    /// <summary>Another reader of the cache that may need the active tabs' URLs (asked at the start of each read).</summary>
    public void WantAddress(Func<bool> demand)
    {
        lock (_gate) _addressDemands.Add(demand);
    }

    /// <summary>Reads the tabs of the snapshot's browser windows in the background. A request for the snapshot being
    /// read or last read (with the address bar, if asked for) joins that read; anything else is read next. Each launcher
    /// open has a snapshot of its own, so a later open always reads again.</summary>
    public Task RefreshAsync(WmSnapshot snapshot, bool readAddress)
    {
        lock (_gate)
        {
            readAddress |= _addressDemands.Any(demand => demand());
            if (ReferenceEquals(snapshot, _reading) && (_readingAddress || !readAddress)) return _refresh;
            if (ReferenceEquals(snapshot, _pending)) _pendingAddress |= readAddress;
            else (_pending, _pendingAddress) = (snapshot, readAddress);
            if (_running) return _refresh;
            _running = true;
            return _refresh = RunAsync();
        }
    }

    private async Task RunAsync()
    {
        while (true)
        {
            WmSnapshot snapshot;
            bool address;
            lock (_gate)
            {
                if (_pending is null)
                {
                    _running = false;
                    return;
                }
                (snapshot, address) = (_pending, _pendingAddress);
                (_pending, _reading, _readingAddress) = (null, snapshot, address);
            }
            var read = ReadOverride ?? ((s, a) => ReadTabs(s, a));
            try { _tabs = await Task.Run(() => read(snapshot, address)); }
            catch
            {
                lock (_gate) (_running, _reading, _pending) = (false, null, null);
                throw;
            }
        }
    }

    private List<BrowserTab> ReadTabs(WmSnapshot snapshot, bool readAddress)
    {
        var tabs = new List<BrowserTab>();
        var open = new HashSet<long>();
        foreach (var host in snapshot.Windows)
        {
            open.Add(host.Handle);
            if (BrowserProfile.For(host.ProcessName, Browsers) is { } browser) ReadWindow(host, browser, readAddress, tabs);
        }
        foreach (var gone in _profiles.Keys.Where(handle => !open.Contains(handle)).ToList()) _profiles.TryRemove(gone, out _);
        return tabs;
    }

    private void ReadWindow(WmWindow host, BrowserProfile browser, bool readAddress, List<BrowserTab> tabs)
    {
        if (host.Handle == 0) return;
        try
        {
            var hwnd = new IntPtr(host.Handle);
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return;
            var profile = Profile(host, browser, hwnd, pid);
            var (strip, addressBar) = FindChrome(hwnd, browser, readAddress);
            var url = addressBar is null ? null : ReadValue(addressBar);
            foreach (AutomationElement tab in FindTabs(strip))
            {
                var title = browser.CleanTitle(tab.Cached.Name);
                if (title.Length == 0 || RuntimeId(tab) is not { } runtimeId) continue;
                bool active = tab.GetCachedPropertyValue(SelectionItemPattern.IsSelectedProperty, ignoreDefaultValue: true) is true;
                tabs.Add(new BrowserTab(host, pid, runtimeId, title, active, active ? url : null, profile));
            }
        }
        catch (Exception e) when (BrowserUnavailable(e)) { }
    }

    /// <summary>The window's profile now (see <see cref="BrowserWindowProfiles"/>). Blocking.</summary>
    public WindowProfile ProfileOf(WmWindow window)
    {
        if (BrowserProfile.For(window.ProcessName, Browsers) is not { } browser || window.Handle == 0) return WindowProfile.Unknown;
        try
        {
            var hwnd = new IntPtr(window.Handle);
            Native.GetWindowThreadProcessId(hwnd, out uint pid);
            return pid == 0 ? WindowProfile.Unknown : Profile(window, browser, hwnd, pid);
        }
        catch (Exception e) when (BrowserUnavailable(e)) { return WindowProfile.Unknown; }
    }

    /// <summary>Reads an already identified profile without UI Automation or disk access.</summary>
    public WindowProfile CachedProfile(WmWindow window) =>
        _profiles.TryGetValue(window.Handle, out var known) && known.WindowId == window.Id ? known.Profile : WindowProfile.Unknown;

    /// <summary>The window's profile: remembered once settled; otherwise from its title and accessible name, then (several
    /// profiles, the title didn't say) its profile button.</summary>
    private WindowProfile Profile(WmWindow host, BrowserProfile browser, IntPtr hwnd, uint pid)
    {
        if (_profiles.TryGetValue(host.Handle, out var known) && known.ProcessId == pid && known.WindowId == host.Id) return known.Profile;
        if (browser.UserDataDirectory is null) return WindowProfile.Unknown;
        var folders = BrowserData.Profiles(browser.UserDataDirectory);
        string?[] texts = [Native.WindowText(hwnd), AutomationElement.FromHandle(hwnd).Current.Name];
        var profile = BrowserWindowProfiles.Identify(folders, texts);
        if (!profile.Settled && profile.MultipleProfiles) profile = BrowserWindowProfiles.Identify(folders, texts, AvatarName(hwnd));
        if (profile.MultipleProfiles && folders.FirstOrDefault(folder => folder.Directory == profile.Directory) is { } folder)
            profile = profile with { Avatar = BrowserData.LoadAvatar(browser.UserDataDirectory, folder) };
        if (profile.Settled) _profiles[host.Handle] = (pid, host.Id, profile);
        return profile;
    }

    /// <summary>The profile button's accessible name ("Work Profile"), from a bounded walk of the toolbar; null when not found.</summary>
    private static string? AvatarName(IntPtr hwnd)
    {
        var cache = new CacheRequest();
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.ClassNameProperty);
        cache.Add(AutomationElement.NameProperty);
        using (cache.Activate())
        {
            var pending = new Queue<(AutomationElement Node, int Depth)>();
            pending.Enqueue((AutomationElement.FromHandle(hwnd), 0));
            for (int visited = 0; visited < 220 && pending.TryDequeue(out var entry); visited++)
            {
                var node = entry.Node;
                if (node.Cached.ControlType == ControlType.Button)
                {
                    if (node.Cached.ClassName.EndsWith("AvatarToolbarButton", StringComparison.Ordinal)) return node.Cached.Name;
                    continue;
                }
                if (entry.Depth < 12 && node.Cached.ControlType != ControlType.Tab)
                    foreach (AutomationElement child in node.FindAll(TreeScope.Children, ContainersAndButtons))
                        pending.Enqueue((child, entry.Depth + 1));
            }
        }
        return null;
    }

    /// <summary>The window's tabs read now (no URLs). Blocking.</summary>
    public IReadOnlyList<BrowserTab> TabsOf(WmWindow window)
    {
        var tabs = new List<BrowserTab>();
        if (BrowserProfile.For(window.ProcessName, Browsers) is { } browser) ReadWindow(window, browser, readAddress: false, tabs);
        return tabs;
    }

    /// <summary>The window's address bar now (its active tab's URL), or null. Blocking.</summary>
    public string? ReadAddress(WmWindow window)
    {
        if (BrowserProfile.For(window.ProcessName, Browsers) is not { } browser || window.Handle == 0) return null;
        try
        {
            return FindChrome(new IntPtr(window.Handle), browser, readAddress: true).AddressBar is { } bar ? ReadValue(bar) : null;
        }
        catch (Exception e) when (BrowserUnavailable(e)) { return null; }
    }

    /// <summary>Selects the tab by its runtime ID within its original window (same process). Blocking; false when it's
    /// gone or can't be selected.</summary>
    public bool Select(BrowserTab target)
    {
        try
        {
            if (BrowserProfile.For(target.Host.ProcessName, Browsers) is not { } browser) return false;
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
        error is ElementNotAvailableException or ElementNotEnabledException or COMException or ArgumentException or InvalidOperationException
        or UnauthorizedAccessException or TimeoutException; // UIA_E_TIMEOUT: a browser too busy to answer
}
