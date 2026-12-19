using System.Diagnostics;

namespace GlazeLauncher;

/// <summary>Where a member is open now, and the action that switches to it (null: open, but its window isn't known).</summary>
internal sealed record OpenTarget(string Where, ResultAction? Focus);

/// <summary>What a Save project… checklist row comes from: an Explorer tab, a VS Code folder or a browser tab.</summary>
/// <param name="Profile">A page's browser profile folder; null when it couldn't be told.</param>
internal sealed record CandidateSource(string Kind, string Value, string? Browser = null, string? Profile = null, bool Private = false);

/// <summary>What the projects need to know about the desktop now (the app reads Explorer, plugins and browsers; tests
/// give fixtures).</summary>
internal interface IProjectWorld
{
    WmSnapshot Now { get; }
    bool FolderExists(string path);
    IReadOnlyList<OpenTarget> FolderTargets(string path, ActionContext ctx);
    /// <summary>Null when no editor extension says which folders it has open (VS Code without extension 0.2.0).</summary>
    IReadOnlyList<OpenTarget>? EditorTargets(string folder, ActionContext ctx);
    bool EditorInstalled { get; }
    /// <summary>Why the page's browser or profile can't be used (not installed, profile gone); null when it can.</summary>
    string? PageProblem(ProjectMember page);
    /// <summary>Null (with <paramref name="unknown"/>) when it can't be told whether the page is open.</summary>
    IReadOnlyList<OpenTarget>? PageTargets(ProjectMember page, ActionContext ctx, out string? unknown);
    IReadOnlyList<CandidateSource> Candidates(ActionContext ctx);
}

/// <summary>
/// Save project… and the saved projects (roadmap W7). Save project… is a checklist of what's open now (Explorer folders,
/// VS Code folders and browser pages, all unchecked; Enter checks a row, Ctrl+Enter saves the checked ones under a name).
/// A project row's actions are a dry run: each member says whether it's open (Enter switches to it), missing (Enter opens
/// it), open in several places, unavailable or unknown; Open missing opens the missing ones one by one, checking each again
/// first, and counts as a use only when all of them opened. Nothing runs while <c>projects.enabled</c> is off.
/// </summary>
internal sealed class ProjectService(Func<bool> enabled, ProjectStore store, IProjectWorld world, IProjectOpener opener, TimeSpan? pause = null)
{
    public const string SaveKey = "cmd:Save project", KeyPrefix = "cmd:project:";
    public const string SaveTitle = "Save project…";
    private const string Checked = "\uE73A", Unchecked = "\uE739", RenameGlyph = "\uE8AC";

    /// <summary>The instance the <c>#</c> list uses (set at start).</summary>
    public static ProjectService? Shared { get; set; }

    private readonly TimeSpan _pause = pause ?? TimeSpan.FromMilliseconds(300);
    private readonly Dictionary<string, string> _lastRun = new(StringComparer.Ordinal);

    public bool Enabled => enabled();
    public ProjectStore Store => store;

    /// <summary>A project's usage and alias key: by its id, so a rename keeps its learned place, pin and aliases.</summary>
    public static string KeyOf(Project project) => KeyPrefix + project.Id;

    // ---- Save project… ----

    /// <summary>One run of the checklist: what was open when it started, and what's checked.</summary>
    internal sealed class SaveSession
    {
        public IReadOnlyList<ProjectCandidate>? Candidates;
        public readonly HashSet<string> Checked = new(StringComparer.Ordinal);

        public IReadOnlyList<ProjectMember> Members =>
            (Candidates ?? []).Where(c => c.Member is { } m && Checked.Contains(m.Key)).Select(c => c.Member!).ToList();
    }

    public SaveSession NewSave() => new();

    /// <summary>The <c>#</c> list's row: the checklist as a submenu (one session for as long as the row lives).</summary>
    public ResultAction? SaveRow()
    {
        if (!Enabled) return null;
        var session = NewSave();
        return new ResultAction(SaveTitle, Glyphs.Pin, null, Children: () => Checklist(session, new ActionContext(world.Now, null)),
            Detail: "check the folders and pages to keep together", Id: "project.save", Flags: ActionFlags.NoShortcuts);
    }

    /// <summary>The checklist: Save checked (Ctrl+Enter), then a row per candidate (Enter checks or unchecks it).</summary>
    public IReadOnlyList<ResultAction> Checklist(SaveSession session, ActionContext ctx)
    {
        session.Candidates ??= BuildCandidates(ctx);
        int count = session.Members.Count;
        var rows = new List<ResultAction>
        {
            new($"Save checked ({count})…", Glyphs.Pin, null, Shortcut: KeyChord.CtrlEnter, Id: "project.saveChecked",
                Input: name => SaveInput(session, name), InputPlaceholder: "Project name",
                Detail: count == 0 ? "check folders or pages below first" : string.Join(", ", session.Members.Select(m => m.Label)),
                Glance: "Save checked"),
        };
        if (session.Candidates.Count == 0)
            rows.Add(new ResultAction("Nothing open to save", Glyphs.Info, null, Flags: ActionFlags.Disabled, Id: "project.none",
                Detail: "open folders in Explorer, pages in the browser (with its extension) or a folder in VS Code (extension 0.2.0)"));
        foreach (var candidate in session.Candidates)
        {
            if (candidate.Member is not { } member)
            {
                rows.Add(new ResultAction(candidate.Label, Unchecked, null, Flags: ActionFlags.Disabled, Id: "project.toggle",
                    Detail: "can't save: " + candidate.Refused));
                continue;
            }
            bool on = session.Checked.Contains(member.Key);
            rows.Add(new ResultAction(candidate.Label, on ? Checked : Unchecked, () =>
                {
                    if (!session.Checked.Remove(member.Key)) session.Checked.Add(member.Key);
                    return Task.CompletedTask;
                },
                Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage | ActionFlags.Toggle, Detail: candidate.Detail,
                Glance: on ? "Uncheck" : "Check", Id: "project.toggle"));
        }
        return rows;
    }

    private IReadOnlyList<ResultAction> SaveInput(SaveSession session, string text)
    {
        var name = text.Trim();
        var members = session.Members;
        if (members.Count == 0) return [Inert("Nothing checked", "Esc, then check folders or pages with Enter")];
        if (name.Length == 0) return [Inert("Type the project's name", $"{members.Count} checked")];
        if (store.Problem is { } problem && problem.Contains("newer", StringComparison.Ordinal)) return [Inert("Can't save now", problem)];
        if (store.Projects.Count >= ProjectStore.MaxProjects) return [Inert("Can't save more projects", $"{ProjectStore.MaxProjects} saved already: delete one first")];
        if (store.Projects.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return [Inert($"A project is called \"{name}\" already", "type another name")];
        return
        [
            new ResultAction($"Save \"{name}\"", Glyphs.Pin, () =>
                {
                    if (store.Add(name, members) is null) throw new ActionFailedException("The project couldn't be saved (see launcher.log)");
                    Log.Info($"projects: saved one with {members.Count} members");
                    return Task.CompletedTask;
                },
                Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage | ActionFlags.WaitForReply, ThenQuery: name,
                Detail: string.Join(", ", members.Select(m => m.Label)), Id: "project.saveNamed"),
        ];
    }

    private static ResultAction Inert(string title, string detail) =>
        new(title, Glyphs.Info, null, Flags: ActionFlags.Disabled, Detail: detail);

    private IReadOnlyList<ProjectCandidate> BuildCandidates(ActionContext ctx)
    {
        IReadOnlyList<CandidateSource> sources;
        try { sources = world.Candidates(ctx); }
        catch (Exception e)
        {
            Log.Error("projects: reading what's open", e);
            sources = [];
        }
        var list = new List<ProjectCandidate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var candidate = Candidate(source);
            if (seen.Add(candidate.Member?.Key ?? "refused:" + candidate.Label)) list.Add(candidate);
            if (list.Count >= 60) break;
        }
        return list;
    }

    internal static ProjectCandidate Candidate(CandidateSource source)
    {
        switch (source.Kind)
        {
            case ProjectMember.FolderKind:
            {
                var member = ProjectMember.OfFolder(PathMatch.Normalize(source.Value));
                return member.Valid ? new(member, member.Label, member.Stored, null) : new(null, source.Value, "", "not a folder on this PC");
            }
            case ProjectMember.EditorKind:
            {
                var member = ProjectMember.OfEditor(PathMatch.Normalize(source.Value));
                return member.Valid ? new(member, member.Label, member.Stored, null) : new(null, "VS Code · " + source.Value, "", "not a folder on this PC");
            }
            default:
            {
                var label = UrlMatch.WithoutScheme(source.Value);
                if (label.Length > 70) label = label[..69] + "…";
                if (source.Private) return new(null, label, "", "a private window");
                if (ProjectSafety.RefusePage(source.Value) is { } why) return new(null, label, "", why);
                if (source.Browser is null || source.Profile is null) return new(null, label, "", "its browser profile isn't known");
                var member = ProjectMember.OfPage(source.Value, source.Browser, source.Profile);
                return new(member, member.Label, member.Stored, null);
            }
        }
    }

    // ---- resume ----

    // UI-thread state shared by individual and batch actions. A successful launch
    // can take several seconds to appear in the next window or extension snapshot.
    private readonly Dictionary<string, long> _opening = new(StringComparer.Ordinal);

    public MemberStatus Status(ProjectMember member, ActionContext ctx)
    {
        var status = ReadStatus(member, ctx);
        if (!_opening.TryGetValue(member.Key, out var until)) return status;
        if (until != long.MaxValue && (status.State is MemberState.Open or MemberState.Ambiguous || until <= Environment.TickCount64))
        {
            _opening.Remove(member.Key);
            return status;
        }
        return new(member, MemberState.Unavailable, "opening… check again in a few seconds", []);
    }

    private MemberStatus ReadStatus(ProjectMember member, ActionContext ctx)
    {
        switch (member.Kind)
        {
            case ProjectMember.FolderKind:
            {
                var path = member.Path!;
                if (!path.StartsWith(@"\\", StringComparison.Ordinal) && !world.FolderExists(path))
                    return new(member, MemberState.Unavailable, "the folder isn't there", []);
                return Of(member, world.FolderTargets(path, ctx), null);
            }
            case ProjectMember.EditorKind:
            {
                var folder = member.Folder!;
                if (!world.EditorInstalled) return new(member, MemberState.Unavailable, "VS Code isn't installed", []);
                if (!folder.StartsWith(@"\\", StringComparison.Ordinal) && !world.FolderExists(folder))
                    return new(member, MemberState.Unavailable, "the folder isn't there", []);
                return Of(member, world.EditorTargets(folder, ctx), "the VS Code extension (0.2.0) isn't connected: can't tell whether it's open");
            }
            default:
            {
                if (world.PageProblem(member) is { } problem) return new(member, MemberState.Unavailable, problem, []);
                var targets = world.PageTargets(member, ctx, out var unknown);
                return Of(member, targets, unknown ?? "can't tell whether it's open");
            }
        }
    }

    private static MemberStatus Of(ProjectMember member, IReadOnlyList<OpenTarget>? targets, string? unknown) => targets switch
    {
        null => new(member, MemberState.Unknown, unknown ?? "can't tell whether it's open", []),
        [] => new(member, MemberState.Missing, "not open", []),
        [var one] => new(member, MemberState.Open, "open · " + one.Where, targets),
        _ => new(member, MemberState.Ambiguous, $"open in {targets.Count} places", targets),
    };

    /// <summary>A project row's actions: Open missing, a row per member (its state), Rename… and Delete project.</summary>
    public IReadOnlyList<ResultAction> ResumeActions(string id, ActionContext ctx)
    {
        if (store.Find(id) is not { } project) return [Inert("This project was deleted", "")];
        var statuses = project.Members.Select(m => Status(m, ctx)).ToList();
        var missing = statuses.Where(s => s.State == MemberState.Missing).ToList();
        var rows = new List<ResultAction>();
        string? last = _lastRun.TryGetValue(id, out var run) ? "last time: " + run : null;
        if (missing.Count == 0)
            rows.Add(Inert("Nothing missing", last ?? (statuses.Any(s => s.State is MemberState.Unknown or MemberState.Unavailable)
                ? "what can be checked is open; the rest can't be told" : "everything is open")) with { Id = "project.openMissing" });
        else
            rows.Add(new ResultAction(missing.Count == 1 ? "Open missing (1)" : $"Open missing ({missing.Count})", Glyphs.OpenNew,
                () => OpenMissing(id, missing.Select(s => s.Member.Key).ToHashSet(StringComparer.Ordinal)), Flags: ActionFlags.Confirm,
                ConfirmTitle: missing.Count == 1 ? "Press ↵ again to open 1 item" : $"Press ↵ again to open {missing.Count} items",
                Detail: last ?? string.Join(", ", missing.Select(s => s.Member.Label)), Glance: "Open missing", Id: "project.openMissing"));
        foreach (var status in statuses) rows.Add(MemberRow(id, status));
        rows.Add(new ResultAction("Rename…", RenameGlyph, null, Input: text => RenameInput(project, text), InputPlaceholder: "New name",
            Detail: project.Name, Id: "project.rename"));
        rows.Add(new ResultAction("Delete project", Glyphs.Remove, () =>
            {
                if (!store.Delete(id)) throw new ActionFailedException("The project couldn't be deleted (see launcher.log)");
                return Task.CompletedTask;
            },
            Flags: ActionFlags.Confirm | ActionFlags.Destructive | ActionFlags.NoUsage | ActionFlags.KeepOpen | ActionFlags.WaitForReply,
            ConfirmTitle: "Press ↵ again to delete it (nothing is closed)", Detail: "removes it from the list; its folders and pages stay",
            ThenQuery: "", Id: "project.delete"));
        return rows;
    }

    private ResultAction MemberRow(string id, MemberStatus status)
    {
        var member = status.Member;
        var glyph = member.Kind switch
        {
            ProjectMember.FolderKind => Glyphs.Folder,
            ProjectMember.EditorKind => Glyphs.VsCode,
            _ => Glyphs.Web,
        };
        var detail = $"{status.Why} · {member.Stored}";
        switch (status.State)
        {
            case MemberState.Open when status.Targets[0].Focus is { } focus:
                return focus with { Title = member.Label, Glyph = glyph, Detail = detail, Shortcut = null, AlsoShortcut = null, Shifted = null,
                    Glance = "Switch to it", Id = "project.member" };
            case MemberState.Ambiguous:
                return new ResultAction(member.Label, glyph, null, Detail: detail, Id: "project.member",
                    Children: () => status.Targets.Where(t => t.Focus is not null)
                        .Select(t => t.Focus! with { Title = t.Where, Shortcut = null, AlsoShortcut = null, Shifted = null, Id = "project.member" }).ToList());
            case MemberState.Missing:
            case MemberState.Unknown:
                // An unknown one isn't opened by Open missing, but can be opened on its own.
                return new ResultAction(member.Label, glyph, () => OpenOne(id, member), Detail: detail, Glance: "Open it", Id: "project.member");
            default:
                return new ResultAction(member.Label, glyph, null, Flags: ActionFlags.Disabled, Detail: detail, Id: "project.member");
        }
    }

    private IReadOnlyList<ResultAction> RenameInput(Project project, string text)
    {
        var name = text.Trim();
        if (name.Length == 0) return [Inert("Type the new name", project.Name)];
        if (store.Projects.Any(p => p.Id != project.Id && string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return [Inert($"A project is called \"{name}\" already", "type another name")];
        return
        [
            new ResultAction($"Rename to \"{name}\"", RenameGlyph, () =>
                {
                    if (!store.Rename(project.Id, name)) throw new ActionFailedException("The project couldn't be renamed (see launcher.log)");
                    return Task.CompletedTask;
                },
                Flags: ActionFlags.KeepOpen | ActionFlags.NoUsage | ActionFlags.WaitForReply, ThenQuery: name, Id: "project.renameNamed"),
        ];
    }

    private async Task OpenOne(string id, ProjectMember member)
    {
        if (!Enabled || store.Find(id)?.Members.Any(m => m.Key == member.Key) != true ||
            Status(member, new ActionContext(world.Now, null)).State is not (MemberState.Missing or MemberState.Unknown))
            throw new ActionFailedException("This item changed. Check the project again.");
        await Dispatch(member);
    }

    private async Task Dispatch(ProjectMember member)
    {
        _opening[member.Key] = long.MaxValue;
        try
        {
            await Open(member);
            _opening[member.Key] = Environment.TickCount64 + 10_000;
        }
        catch
        {
            _opening.Remove(member.Key);
            throw;
        }
    }

    private Task Open(ProjectMember member) => member.Kind switch
    {
        ProjectMember.FolderKind => opener.OpenFolder(member.Path!),
        ProjectMember.EditorKind => opener.OpenEditor(member.Folder!),
        _ => opener.OpenPage(member),
    };

    /// <summary>Opens the members that are missing now, one at a time (checked again just before), with a short pause
    /// between them. Unknown and unavailable ones are left alone. Any failure marks the run as not working (R6: no use is
    /// counted); the result is shown on Open missing next time and logged.</summary>
    public async Task OpenMissing(string id, IReadOnlySet<string>? confirmed = null)
    {
        if (store.Find(id) is not { } project) throw new ActionFailedException("This project was deleted");
        int opened = 0;
        var failed = new List<string>();
        confirmed ??= project.Members.Where(m => Status(m, new ActionContext(world.Now, null)).State == MemberState.Missing)
            .Select(m => m.Key).ToHashSet(StringComparer.Ordinal);
        bool first = true;
        foreach (var member in project.Members.Where(m => confirmed.Contains(m.Key)).ToArray())
        {
            if (!first) await Task.Delay(_pause);
            if (!Enabled || store.Find(id) is not { } current) break;
            if (!current.Members.Any(m => m.Key == member.Key) ||
                Status(member, new ActionContext(world.Now, null)).State != MemberState.Missing) continue;
            first = false;
            try
            {
                await Dispatch(member);
                opened++;
            }
            catch (Exception e)
            {
                failed.Add($"{member.Label} ({(e is ActionFailedException ? e.Message : "didn't open")})");
                Log.Error($"projects: opening a {member.Kind}", e);
            }
        }
        var report = failed.Count == 0 ? $"{opened} opened" : $"{opened} opened, {failed.Count} failed: {string.Join(", ", failed)}";
        _lastRun[id] = report;
        Log.Info($"projects: open missing: {opened} opened, {failed.Count} failed");
        if (failed.Count > 0 || opened == 0) ActionOutcome.Fail();
    }
}

/// <summary>Save project… and the saved projects in Commands (<c>&gt;</c>) and All, while <c>projects.enabled</c> is on.
/// Enter on either opens its list (the checklist, or the dry run).</summary>
internal sealed class ProjectSearchProvider(ProjectService service) : ISearchProvider, IAliasTargets
{
    private static readonly string[] SaveWords = ["save project", "project", "save session", "save workspace"];

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Command;
    public string SettingKey => ProviderSwitches.CommandsKey;

    public string? DescribeAlias(string key) =>
        key == ProjectService.SaveKey ? ProjectService.SaveTitle
        : key.StartsWith(ProjectService.KeyPrefix, StringComparison.Ordinal) && service.Store.Find(key[ProjectService.KeyPrefix.Length..]) is { } p
            ? "Project: " + p.Name : null;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (!service.Enabled || context.Query.WorkspaceToken is not null) yield break;

        var saveMatch = context.Match(ProjectService.SaveTitle);
        if (SaveWords.Contains(context.Query.Text.Trim().ToLowerInvariant())) saveMatch = new TextMatch(MatchQuality.Exact, 1000);
        saveMatch = context.WithAlias(ProjectService.SaveKey, saveMatch, out var saveAlias);
        if (context.IsHome ? context.ListAll || context.Recents.ContainsKey(ProjectService.SaveKey) : saveMatch.Found)
        {
            var session = service.NewSave();
            yield return new ProviderResult(new ResultItem
            {
                Target = ResultTarget.Project,
                Id = ProjectService.SaveKey,
                Title = ProjectService.SaveTitle,
                Subtitle = service.Store.Problem is { } problem ? "Launcher · " + problem : "Launcher · keep what's open now as a project to come back to",
                Glyph = Glyphs.Pin,
                UsageKey = ProjectService.SaveKey,
                MatchedAlias = saveAlias,
                AliasKey = ProjectService.SaveKey,
                OpensActions = true,
                Actions = ctx => service.Checklist(session, ctx),
            }, saveMatch);
        }

        foreach (var project in service.Store.Projects)
        {
            var key = ProjectService.KeyOf(project);
            var title = "Project: " + project.Name;
            var match = context.WithAlias(key, context.Match(title), out var alias);
            if (context.IsHome ? !context.ListAll && !context.Recents.ContainsKey(key) : !match.Found) continue;
            var id = project.Id;
            yield return new ProviderResult(new ResultItem
            {
                Id = key,
                Title = title,
                Target = ResultTarget.Project,
                Subtitle = "Project · " + project.Summary,
                Glyph = Glyphs.Folder,
                UsageKey = key,
                MatchedAlias = alias,
                AliasKey = key,
                AliasTitle = title,
                OpensActions = true,
                Actions = ctx => service.ResumeActions(id, ctx),
            }, match);
        }
    }
}

/// <summary>The app's view of the desktop for projects: Explorer tabs (the launcher's cache), VS Code folders and browser
/// tabs from the plugins (the extensions), browser profiles from the browsers' Local State.</summary>
internal sealed class LiveProjectWorld(GlazeClient glaze, Func<IReadOnlyList<ExplorerTab>> explorerTabs, PluginHost host, Actions actions)
    : IProjectWorld
{
    public WmSnapshot Now => glaze.Snapshot;

    public bool FolderExists(string path) => Directory.Exists(path);

    public bool EditorInstalled => Actions.FindVsCode() is not null;

    public IReadOnlyList<OpenTarget> FolderTargets(string path, ActionContext ctx) =>
        ExplorerTabs.Managed(explorerTabs(), ctx.Wm).Where(m => PathMatch.Same(m.Tab.Path, path)).DistinctBy(m => m.Tab.TabHandle == 0 ? m.Host.Handle : m.Tab.TabHandle)
            .Select(m => new OpenTarget("Explorer · ws " + ctx.Wm.LabelFor(m.Host.WorkspaceName),
                new ResultAction("Switch to it", Glyphs.Switch, () => ExplorerFolders.Shared is { } folders
                    ? folders.OpenAsync(path, () => Actions.OpenPath(path)) : actions.FocusWindow(m.Host))))
            .ToList();

    public IReadOnlyList<OpenTarget>? EditorTargets(string folder, ActionContext ctx)
    {
        if (!host.AnyConnectedWith(PluginCapabilities.Project)) return null;
        return host.Projects().Where(p => p.Folders.Any(f => PathMatch.Same(f, folder)))
            .Select(p => host.InstanceWindow(p.Instance, ctx.Wm) is { } window
                ? new OpenTarget("VS Code · ws " + ctx.Wm.LabelFor(window.WorkspaceName),
                    new ResultAction("Switch to it", Glyphs.Switch, () => actions.FocusWindow(window)))
                : new OpenTarget("VS Code", null))
            .ToList();
    }

    public string? PageProblem(ProjectMember page)
    {
        if (BrowserProfile.For(page.Browser) is not { } browser) return $"{page.Browser} isn't a browser the launcher knows";
        if (browser.ResolveExecutable() is null) return $"{browser.Name} isn't installed";
        if (browser.UserDataDirectory is { } data && Directory.Exists(data)
            && !BrowserData.Profiles(data).Any(p => string.Equals(p.Directory, page.Profile, StringComparison.OrdinalIgnoreCase)))
            return $"{browser.Name} has no profile \"{page.Profile}\" now";
        return null;
    }

    public IReadOnlyList<OpenTarget>? PageTargets(ProjectMember page, ActionContext ctx, out string? unknown)
    {
        unknown = null;
        var browser = BrowserProfile.For(page.Browser)!;
        if (!ConnectedBrowsers().Contains(browser.ProcessName))
        {
            unknown = $"the browser extension isn't connected in {browser.Name}: can't tell whether it's open";
            return null;
        }
        var key = Destinations.Page(page.Url, page.Browser, page.Profile);
        var targets = new List<OpenTarget>();
        bool unsure = false;
        foreach (var (row, search) in host.ItemsWithUrl())
        {
            if (PluginSearchProvider.WebPage(row.Item.Url) is null) continue;
            if (PluginWindows.Resolve(row.Item.Window, ctx.Wm, requireUnique: true) is not { } window
                || !string.Equals(window.ProcessName, browser.ProcessName, StringComparison.OrdinalIgnoreCase)) continue;
            var profile = host.Services.ProfileForWindow?.Invoke(window);
            if (profile is { IsPrivate: true }) continue;
            if (profile?.Directory is not { } directory) { unsure = true; continue; }
            if (Destinations.Page(row.Item.Url, window.ProcessName, directory) != key) continue;
            var own = PluginActions.Build(host, row, search, ctx, "", host.Services);
            targets.Add(new OpenTarget($"{browser.Name} · ws {ctx.Wm.LabelFor(window.WorkspaceName)}", own.Count > 0 ? own[0] : null));
        }
        if (targets.Count == 0 && unsure)
        {
            unknown = "open in a window whose profile can't be told";
            return null;
        }
        return targets;
    }

    /// <summary>The browsers (process names) whose extension is connected now.</summary>
    private HashSet<string> ConnectedBrowsers()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pid in host.SupersededProcesses(PluginParser.BrowserTabsBuiltin))
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                names.Add(process.ProcessName);
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { }
        }
        return names;
    }

    public IReadOnlyList<CandidateSource> Candidates(ActionContext ctx)
    {
        var list = new List<CandidateSource>();
        foreach (var (tab, _) in ExplorerTabs.Managed(explorerTabs(), ctx.Wm))
            if (!tab.IsShellOnly) list.Add(new CandidateSource(ProjectMember.FolderKind, tab.Path));
        foreach (var (_, _, folders) in host.Projects())
            foreach (var folder in folders) list.Add(new CandidateSource(ProjectMember.EditorKind, folder));
        var browsers = ConnectedBrowsers();
        foreach (var (row, _) in host.ItemsWithUrl())
        {
            if (PluginWindows.Resolve(row.Item.Window, ctx.Wm, requireUnique: true) is not { } window
                || BrowserProfile.For(window.ProcessName) is not { } browser || !browsers.Contains(browser.ProcessName)) continue;
            var profile = host.Services.ProfileForWindow?.Invoke(window);
            list.Add(new CandidateSource(ProjectMember.PageKind, row.Item.Url!, browser.ProcessName, profile?.Directory,
                profile?.IsPrivate == true || row.Item.Private));
        }
        return list;
    }
}
