using System.Diagnostics;
using System.Text;
using BrowserTab = GlazeLauncher.BrowserTabSearchProvider.BrowserTab;

namespace GlazeLauncher;

/// <summary>
/// Browser favorites as results (from the older launcher): the bookmarks in the folders named in <c>favorites.folders</c>,
/// from every profile of Edge and Chrome (<see cref="BrowserFavorites"/>). They show in the All scope (their own
/// "Favorites" section) and in Tabs (<c>^</c>), never on the home screen or with <c>@N</c>. With
/// <c>favorites.detectOpen</c> the badge says whether the page is already open (<see cref="FavoriteStatus"/>, from the
/// shared tab cache and History titles), and Enter checks live (<see cref="FavoriteLocator.Find"/>) and goes to that tab;
/// otherwise Enter opens the page in a new tab of a window of that browser, and Shift+Enter in a new window.
/// </summary>
internal sealed class FavoriteSearchProvider : IRefreshableSearchProvider, IAliasTargets
{
    private const string StarGlyph = "\uE734";
    private const string TabGlyph = "\uE8A7";
    private const string NewWindowGlyph = "\uE78B";
    private const string CopyGlyph = "\uE8C8";
    private static readonly IReadOnlyDictionary<string, HashSet<string>> NoTitles = new Dictionary<string, HashSet<string>>();

    private readonly GlazeClient _glaze;
    private readonly Actions _actions;
    private readonly SettingsStore? _settings;
    private readonly BrowserTabReader _tabs;
    private readonly IBrowserTabControl _control;
    private readonly SiteIcons? _siteIcons;
    private readonly FavoriteHistory _history;
    private readonly IReadOnlyList<BrowserProfile>? _browsers;
    private readonly BrowserFavorites _reader = new();
    private IReadOnlyList<Favorite> _favorites = [];
    private HashSet<string> _multiProfile = [];
    private IReadOnlyDictionary<string, HashSet<string>> _historyTitles = NoTitles;
    private Expectations? _expected;
    private int _generation;

    public FavoriteSearchProvider(GlazeClient glaze, Actions actions, SettingsStore? settings, BrowserTabReader tabs,
        SiteIcons? siteIcons = null, FavoriteHistory? history = null, IBrowserTabControl? control = null,
        IReadOnlyList<BrowserProfile>? browsers = null)
    {
        _glaze = glaze;
        _actions = actions;
        _settings = settings;
        _tabs = tabs;
        _control = control ?? tabs;
        _siteIcons = siteIcons;
        _history = history ?? new FavoriteHistory();
        _browsers = browsers;
        // Open detection needs the active tabs' URLs, whether or not tab results want them.
        tabs.WantAddress(() => Options.DetectOpen && Switches.Favorites && _favorites.Count > 0);
    }

    public int Priority => 60;
    public ResultKind Kind => ResultKind.Favorite;
    public string SettingKey => ProviderSwitches.FavoritesKey;
    public bool Offers => _favorites.Count > 0;

    /// <summary>History titles arrived after the results were shown (the badges may change). Raised on a pool thread.</summary>
    public event Action? Changed;

    private FavoriteSettings Options => _settings?.Current.Favorites ?? new();
    private ProviderSwitches Switches => _settings?.Current.Search.Providers ?? new();
    private bool SiteIconsOn => _settings?.Current.BrowserTabs.SiteIcons ?? true;
    private IReadOnlyList<BrowserProfile> Browsers => _browsers ?? _tabs.Browsers;

    /// <summary>The favorites read at the last open (tests set them).</summary>
    internal IReadOnlyList<Favorite> Favorites
    {
        get => _favorites;
        set
        {
            _favorites = value;
            _multiProfile = value.GroupBy(f => f.Browser.Name)
                .Where(g => g.Select(f => f.ProfileDirectory).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
                .Select(g => g.Key).ToHashSet(StringComparer.Ordinal);
            _texts = new FavoriteTexts(value, value.Select(f => Text(f, _multiProfile)).ToArray());
        }
    }

    /// <summary>The parts of a favorite's subtitle, worked out once when the favorites are read instead of on every
    /// keystroke for every favorite.</summary>
    private readonly record struct FavoriteText(string Url, string Folder, int PrefixLength, string Subtitle);

    private sealed record FavoriteTexts(IReadOnlyList<Favorite> For, FavoriteText[] Texts);

    private FavoriteTexts? _texts;

    private static FavoriteText Text(Favorite favorite, HashSet<string> multiProfile)
    {
        var url = UrlMatch.WithoutScheme(favorite.Url);
        var prefix = $"{favorite.Browser.Name} favorite"
            + (multiProfile.Contains(favorite.Browser.Name) ? $" ({favorite.ProfileName})" : "") + " · ";
        var folder = favorite.Subfolder.Length > 0 ? favorite.Subfolder + " · " : "";
        return new FavoriteText(url, folder, prefix.Length, prefix + folder + url);
    }

    /// <summary>History titles per favorite (tests set them).</summary>
    internal IReadOnlyDictionary<string, HashSet<string>> HistoryTitles { get => _historyTitles; set => _historyTitles = value; }

    /// <summary>The last History read started by <see cref="RefreshAsync"/> (tests wait for it).</summary>
    internal Task TitlesLoaded { get; private set; } = Task.CompletedTask;

    /// <summary>A favorite's name by its <see cref="Favorite.Key"/> (for aliases), or null when it isn't a current favorite.</summary>
    public string? DescribeAlias(string key) => _favorites.FirstOrDefault(f => f.Key == key)?.Name;

    public async Task RefreshAsync(WmSnapshot snapshot)
    {
        var options = Options;
        bool detect = options.DetectOpen;
        // Join this open's tab read now (one walk per window), when there were favorites last time.
        var tabsRead = detect && _favorites.Count > 0 ? _tabs.RefreshAsync(snapshot, readAddress: true) : Task.CompletedTask;
        var folders = options.Folders;
        var browsers = Browsers;
        IReadOnlyList<Favorite> favorites = folders.Count == 0 ? [] : await Task.Run(() => _reader.Load(browsers, folders));
        Favorites = favorites;
        if (favorites.Count == 0)
        {
            _historyTitles = NoTitles;
            await tabsRead;
            return;
        }

        if (SiteIconsOn && _siteIcons is not null)
            foreach (var favorite in favorites) _siteIcons.Request(favorite.Browser, favorite.Url, null);

        if (!detect)
        {
            _historyTitles = NoTitles;
            return;
        }
        LoadTitles(favorites);
        await _tabs.RefreshAsync(snapshot, readAddress: true);
    }

    private void LoadTitles(IReadOnlyList<Favorite> favorites)
    {
        int generation = Interlocked.Increment(ref _generation);
        TitlesLoaded = Task.Run(() => _history.TitlesFor(favorites)).ContinueWith(task =>
        {
            if (task.Exception is { } error)
            {
                Log.Error("favorites: reading History titles", error.GetBaseException());
                return;
            }
            // The same answer as before (History unchanged): nothing to redraw.
            if (generation != Volatile.Read(ref _generation) || ReferenceEquals(task.Result, _historyTitles)) return;
            _historyTitles = task.Result;
            Changed?.Invoke();
        }, TaskScheduler.Default);
    }

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var favorites = _favorites;
        // The home screen (All, nothing typed): only with home.favorites, and only favorites in Recent's frecency.
        bool recent = context.IsHome && !context.ListAll;
        bool inRecent = _settings?.Current.Home.Favorites ?? false;
        // Off, the home screen still lists a favorite pinned to it.
        if (recent && !inRecent && !favorites.Any(f => context.Recents.GetValueOrDefault(f.Key) >= SearchEngine.PinScore)
            || context.Query.WorkspaceToken is not null && context.IsHome || favorites.Count == 0) yield break;

        bool detect = Options.DetectOpen;
        var icons = SiteIconsOn ? _siteIcons : null;
        var expected = detect ? Expect(favorites) : null;
        var tabs = detect ? _tabs.Tabs : [];
        var windows = context.Wm.Windows.GroupBy(window => window.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var urlQuery = context.Query.Text.Contains("://", StringComparison.Ordinal)
            ? UrlMatch.WithoutScheme(context.Query.Text)
            : context.Query.Text;
        var urlTerms = context.Terms.With(urlQuery);

        var cached = _texts;
        var texts = cached is not null && ReferenceEquals(cached.For, favorites) ? cached.Texts : null;
        var multiProfile = _multiProfile;
        for (int index = 0; index < favorites.Count; index++)
        {
            var favorite = favorites[index];
            if (recent && (inRecent ? !context.Recents.ContainsKey(favorite.Key) : context.Recents.GetValueOrDefault(favorite.Key) < SearchEngine.PinScore))
                continue;
            var text = texts?[index] ?? Text(favorite, multiProfile);
            var (url, folder) = (text.Url, text.Folder);
            int prefixLength = text.PrefixLength;
            var match = default(TextMatch);
            int? subtitleStart = null;
            string? alias = null;
            if (!context.IsHome)
            {
                match = context.Match(favorite.Name);
                // The address finds it by site or path, the subfolder by group; a name match of similar quality wins.
                var byUrl = context.MatchSubtitle(url, urlTerms);
                byUrl = byUrl with { Score = byUrl.Score - 60 };
                if (byUrl.CompareTo(match) > 0)
                {
                    match = byUrl;
                    subtitleStart = prefixLength + folder.Length;
                }
                if (folder.Length > 0)
                {
                    var byFolder = context.MatchSubtitle(favorite.Subfolder);
                    byFolder = byFolder with { Score = byFolder.Score - 80 };
                    if (byFolder.CompareTo(match) > 0)
                    {
                        match = byFolder;
                        subtitleStart = prefixLength;
                    }
                }
                var across = context.SplitsWords ? context.MatchAcross(favorite.Name, folder + url, match) : default;
                if (across.CompareTo(match) > 0)
                {
                    match = across;
                    subtitleStart = prefixLength;
                }
                match = context.WithAlias(favorite.Key, match, out alias);
                if (alias is not null) subtitleStart = null;
            }
            // As for tabs: loose letter-by-letter matches are noise in the mixed results; a scope still shows them.
            if (context.Hides(match, subtitleStart is not null)) continue;
            if (!context.IsHome && !match.Found) continue;

            var status = expected is null
                ? FavoriteStatus.Closed
                : FavoriteStatus.Evaluate(favorite, expected.Titles(favorite), expected.Others(favorite), tabs);
            WmWindow? host = status.Window is { } seen && windows.TryGetValue(seen.Id, out var current) && current.Handle == seen.Handle
                ? current : null;
            bool certain = host is not null && status.Certain;
            var exe = favorite.Browser.ResolveExecutable();

            yield return new ProviderResult(new ResultItem
            {
                Id = favorite.Key,
                Title = favorite.Name,
                Subtitle = text.Subtitle,
                SubtitleMatchStart = subtitleStart,
                Badge = host is null ? "★ favorite" : $"★ {(certain ? "open" : "open?")} · ws {context.Wm.LabelFor(host.WorkspaceName)}",
                BadgeHere = host?.WorkspaceName is { } ws && ws == context.Wm.FocusedWorkspace?.Name,
                UsageKey = favorite.Key,
                MatchedAlias = alias,
                AliasKey = favorite.Key,
                Glyph = StarGlyph,
                // The browser is the badge on the icon's corner; the site's own icon replaces the star once found.
                SourceIconPath = exe is not null && Path.IsPathFullyQualified(exe) ? exe : null,
                PreferredIcon = icons is not null
                    ? new ResultIcon(() => icons.Cached(favorite.Browser, favorite.Url, null),
                        loaded => icons.Request(favorite.Browser, favorite.Url, null, loaded))
                    : null,
                Actions = ctx => FavoriteActions(favorite, certain ? host : null, ctx),
                // "@N" opens it in a new window of its browser there.
                LaunchTarget = exe ?? favorite.Url,
                // Open: its browser window (a tab shows only when it's the one in front).
                Preview = certain ? PreviewTargets.ForTab(host!, status.Active) : null,
                Destination = context.CombinesDuplicates
                    ? Destinations.Page(favorite.Url, favorite.Browser.ProcessName, favorite.ProfileDirectory) : null,
                DestinationSource = "favorite",
            }, match);
        }
    }

    /// <summary>↵ Open (the open tab, else a new tab; Shift+↵ a new window), Ctrl+↵ a new tab even when open, a new window,
    /// Copy URL. <paramref name="openIn"/> is where the snapshot says it's open, for the Enter hint only.</summary>
    internal IReadOnlyList<ResultAction> FavoriteActions(Favorite favorite, WmWindow? openIn, ActionContext ctx)
    {
        var newWindow = new ResultAction("Open in new window", NewWindowGlyph, () =>
        {
            Log.Info($"favorites: opening {favorite.Name} in a new {favorite.Browser.Name} window");
            FavoriteLocator.Open(favorite, newWindow: true);
            return Task.CompletedTask;
        }, Id: "favorite.newWindow");
        string? glance = openIn is null ? null
            : ctx.Wm.FocusedWorkspace is { } here && openIn.WorkspaceName is { } ws && ws != here.Name
                ? $"Switch to tab · ws {ctx.Wm.LabelFor(ws)}" : "Switch to tab";
        return
        [
            new("Open", StarGlyph, () => OpenAsync(favorite), Shifted: newWindow, Glance: glance, Id: "favorite.open"),
            new("Open in new tab", TabGlyph, () => OpenInNewTabAsync(favorite, _glaze.Snapshot), Shortcut: KeyChord.CtrlEnter,
                Id: "favorite.newTab"),
            newWindow,
            new("Copy URL", CopyGlyph, () => { Actions.CopyText(favorite.Url); return Task.CompletedTask; },
                Detail: favorite.Url, Flags: ActionFlags.NoUsage, Id: "url.copy"),
        ];
    }

    private async Task OpenAsync(Favorite favorite)
    {
        var wm = _glaze.Snapshot;
        if (Options.DetectOpen)
        {
            var windows = FavoriteLocator.BrowserWindows(favorite.Browser, wm);
            var titles = Expect(_favorites).Titles(favorite);
            // Live, off the UI thread: the snapshot may be stale and a title can belong to another page.
            var found = windows.Count == 0 ? null : await Task.Run(() => FavoriteLocator.Find(favorite, windows, titles, _control));
            if (found is not null)
            {
                Log.Info($"favorites: {favorite.Name} is open on ws {found.WorkspaceName}; switching to it");
                await _actions.FocusWindow(found);
                return;
            }
        }
        await OpenInNewTabAsync(favorite, wm);
    }

    private async Task OpenInNewTabAsync(Favorite favorite, WmSnapshot wm)
    {
        var windows = FavoriteLocator.BrowserWindows(favorite.Browser, wm);
        var (target, newWindow) = windows.Count == 0 ? (null, false)
            : await Task.Run(() => FavoriteLocator.NewTabTarget(favorite, windows, _control.ProfileOf));
        if (target is not null)
        {
            await _actions.FocusWindow(target);
            // Let the browser see the activation, so the tab opens in this window.
            await Task.Delay(150);
        }
        else if (newWindow)
        {
            // The profile has no window: a new one, which opens on this workspace (else the browser would open the tab
            // in a window it remembers for the profile, or in another profile's window).
            Log.Info($"favorites: no {favorite.Browser.Name} window of profile {favorite.ProfileDirectory}; opening {favorite.Name} in a new window");
            FavoriteLocator.Open(favorite, newWindow: true);
            return;
        }
        Log.Info($"favorites: opening {favorite.Name} in a new {favorite.Browser.Name} tab");
        FavoriteLocator.Open(favorite, newWindow: false);
    }

    private Expectations Expect(IReadOnlyList<Favorite> favorites)
    {
        var history = _historyTitles;
        var expected = _expected;
        if (expected is null || !ReferenceEquals(expected.Favorites, favorites) || !ReferenceEquals(expected.History, history))
            _expected = expected = new Expectations(favorites, history);
        return expected;
    }

    /// <summary>The titles an open tab of each favorite could have, and those other favorites claim too.</summary>
    private sealed class Expectations(IReadOnlyList<Favorite> favorites, IReadOnlyDictionary<string, HashSet<string>> history)
    {
        private readonly Dictionary<string, HashSet<string>> _titles = new(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _others = new(StringComparer.Ordinal);

        public IReadOnlyList<Favorite> Favorites => favorites;
        public IReadOnlyDictionary<string, HashSet<string>> History => history;

        /// <summary>Its name, plus what History saw for its URL and the pages under it.</summary>
        public HashSet<string> Titles(Favorite favorite)
        {
            if (_titles.TryGetValue(favorite.Key, out var titles)) return titles;
            titles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { favorite.Name.Trim() };
            if (history.TryGetValue(favorite.Key, out var seen)) titles.UnionWith(seen);
            return _titles[favorite.Key] = titles;
        }

        /// <summary>The titles of the other favorites, except those for the same page or a page above or below it.</summary>
        public HashSet<string> Others(Favorite favorite)
        {
            if (_others.TryGetValue(favorite.Key, out var others)) return others;
            others = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var other in favorites)
                if (other.Key != favorite.Key && !UrlMatch.IsSameOrUnder(other.Url, favorite.Url) && !UrlMatch.IsSameOrUnder(favorite.Url, other.Url))
                    others.UnionWith(Titles(other));
            return _others[favorite.Key] = others;
        }
    }
}

/// <summary>Whether a favorite looks open, from the tabs read when the launcher opened (from the older launcher).</summary>
/// <param name="Window">The browser window that (probably) has it open.</param>
/// <param name="Certain">The URL itself was seen (an active tab), or a title only this favorite expects; false when another
/// favorite expects that title too.</param>
/// <param name="Active">It's the window's tab in front.</param>
internal sealed record FavoriteStatus(WmWindow? Window, bool Certain, bool Active = false)
{
    public static readonly FavoriteStatus Closed = new(null, false);

    public bool IsOpen => Window is not null;

    public static FavoriteStatus Evaluate(Favorite favorite, IReadOnlySet<string> titles, IReadOnlySet<string> otherTitles,
        IReadOnlyList<BrowserTab> tabs)
    {
        foreach (var tab in tabs)
            if (tab.IsActive && tab.Url is { } url && FavoriteLocator.IsBrowser(tab.Host, favorite.Browser)
                && !FavoriteLocator.OtherProfile(tab.Profile, favorite) && UrlMatch.IsSameOrUnder(url, favorite.Url))
                return new FavoriteStatus(tab.Host, Certain: true, Active: true);

        foreach (var tab in tabs)
        {
            // An active tab whose URL is known shows another page: its title can't mean this favorite.
            bool urlKnown = tab.IsActive && tab.Url is not null;
            if (!urlKnown && FavoriteLocator.IsBrowser(tab.Host, favorite.Browser) && !FavoriteLocator.OtherProfile(tab.Profile, favorite)
                && titles.Contains(tab.Title))
                return new FavoriteStatus(tab.Host, Certain: !otherTitles.Contains(tab.Title), Active: tab.IsActive);
        }
        return Closed;
    }
}

/// <summary>Finding a favorite's open tab live, and opening it (from the older launcher's <c>FavoriteLocator</c>).</summary>
internal static class FavoriteLocator
{
    public static readonly TimeSpan AddressUpdateTimeout = TimeSpan.FromMilliseconds(600);

    public static bool IsBrowser(WmWindow window, BrowserProfile browser) =>
        string.Equals(window.ProcessName, browser.ProcessName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The window is known to belong to another profile than the favorite's (an unknown one may be its own).</summary>
    public static bool OtherProfile(WindowProfile? window, Favorite favorite) =>
        window?.Directory is { } directory && !string.Equals(directory, favorite.ProfileDirectory, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Where a new tab of the favorite goes, from the browser's windows nearest first: the nearest window of the favorite's
    /// own profile (the browser opens the tab in that profile's last active window, which the caller focuses first); else
    /// the nearest whose profile couldn't be told (as before profiles were known); else none, and the page opens in a new
    /// window of its profile, on the current workspace. Blocking (<paramref name="profileOf"/> may read the window).
    /// </summary>
    public static (WmWindow? Window, bool NewWindow) NewTabTarget(Favorite favorite, IReadOnlyList<WmWindow> nearestFirst,
        Func<WmWindow, WindowProfile> profileOf)
    {
        WmWindow? unknown = null;
        bool anyOther = false;
        foreach (var window in nearestFirst)
        {
            var profile = profileOf(window);
            if (profile.IsPrivate) { anyOther = true; continue; } // never a private window
            if (profile.Directory is null) unknown ??= window;
            else if (OtherProfile(profile, favorite)) anyOther = true;
            else return (window, false);
        }
        if (unknown is not null) return (unknown, false);
        return (null, anyOther);
    }

    /// <summary>The browser's windows, nearest first: on the focused workspace, then on a shown one, then the rest.</summary>
    public static List<WmWindow> BrowserWindows(BrowserProfile browser, WmSnapshot wm)
    {
        var here = wm.FocusedWorkspace?.Name;
        int Rank(WmWindow window) =>
            window.WorkspaceName is not { } ws ? 3
            : ws == here ? 0
            : wm.Workspaces.Any(w => w.Name == ws && w.IsDisplayed) ? 1
            : 2;
        return wm.Windows.Where(window => window.Handle != 0 && IsBrowser(window, browser)).OrderBy(Rank).ToList();
    }

    /// <summary>
    /// The window showing the favorite, after selecting its tab, or null. First every window's address bar (its active
    /// tab); then, window by window, each background tab with one of the <paramref name="titles"/> is selected and the
    /// address bar checked, since two pages can share a title. When none matches, the window's original tab is selected
    /// again. Blocking: call it off the UI thread.
    /// </summary>
    public static WmWindow? Find(Favorite favorite, IReadOnlyList<WmWindow> windows, IReadOnlySet<string> titles,
        IBrowserTabControl control, TimeSpan? addressTimeout = null)
    {
        var browserWindows = windows.Where(window => window.Handle != 0 && IsBrowser(window, favorite.Browser)
            && !OtherProfile(control.ProfileOf(window), favorite)).ToList();
        foreach (var window in browserWindows)
            if (UrlMatch.IsSameOrUnder(control.ReadAddress(window), favorite.Url)) return window;

        foreach (var window in browserWindows)
        {
            var tabs = control.TabsOf(window);
            var original = tabs.FirstOrDefault(tab => tab.IsActive);
            bool changed = false;
            foreach (var candidate in tabs.Where(tab => !tab.IsActive && titles.Contains(tab.Title)))
            {
                var before = control.ReadAddress(window);
                if (!control.Select(candidate)) continue;
                changed = true;
                if (AddressMatchesAfterSwitch(window, favorite, before, control, addressTimeout ?? AddressUpdateTimeout)) return window;
            }
            if (changed && original is not null) control.Select(original);
        }
        return null;
    }

    // The address bar follows a tab switch shortly after. Stop as soon as it shows the favorite (found) or any other new
    // URL (another page).
    private static bool AddressMatchesAfterSwitch(WmWindow window, Favorite favorite, string? before, IBrowserTabControl control, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (true)
        {
            var now = control.ReadAddress(window);
            if (UrlMatch.IsSameOrUnder(now, favorite.Url)) return true;
            if (now is not null && now != before) return false;
            if (clock.Elapsed >= timeout) return false;
            Thread.Sleep(40);
        }
    }

    /// <summary><c>--profile-directory=&lt;profile&gt; [--new-window] &lt;url&gt;</c>, quoted for the usual command-line rules.</summary>
    internal static string Arguments(Favorite favorite, bool newWindow) =>
        $"{Quote("--profile-directory=" + favorite.ProfileDirectory)}{(newWindow ? " --new-window" : "")} {Quote(favorite.Url)}";

    /// <summary>Opens the page in the favorite's browser and profile: a new tab of that profile's most recent window (the
    /// caller focuses a window first), or a new window. ShellExecute, so nothing is inherited. When the browser can't be
    /// started, a web page (http or https only) opens in the default browser; anything else (a file, another app's
    /// protocol) is never handed to the shell directly.</summary>
    public static void Open(Favorite favorite, bool newWindow)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (favorite.Browser.ResolveExecutable() is { } exe)
        {
            try
            {
                Process.Start(new ProcessStartInfo(exe, Arguments(favorite, newWindow)) { UseShellExecute = true, WorkingDirectory = home })?.Dispose();
                return;
            }
            catch (System.ComponentModel.Win32Exception e)
            {
                Log.Info($"favorites: starting {exe} failed ({e.Message})");
            }
        }
        if (!IsWebPage(favorite.Url))
        {
            Log.Info($"favorites: not opening {favorite.Name} without {favorite.Browser.Name}: it isn't a web page");
            return;
        }
        Log.Info($"favorites: opening {favorite.Name} with the default browser");
        Process.Start(new ProcessStartInfo(favorite.Url) { UseShellExecute = true, WorkingDirectory = home })?.Dispose();
    }

    /// <summary>An http or https address: the only kind handed to the default browser.</summary>
    internal static bool IsWebPage(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    /// <summary>One argument for CommandLineToArgvW: quoted when it has a space, tab or quote (backslashes before a quote
    /// doubled).</summary>
    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '"']) < 0) return argument;
        var text = new StringBuilder("\"");
        int backslashes = 0;
        foreach (var c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            text.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
            backslashes = 0;
        }
        return text.Append('\\', backslashes * 2).Append('"').ToString();
    }
}
