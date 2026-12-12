using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GlazeLauncher;

/// <summary>
/// Ctrl+K › Open with › on file results: the user's own apps for the extension (<see cref="OpenWithRule"/> in
/// settings.json) first, then the apps Windows registers for it (<c>SHAssocEnumHandlers</c>, the list of Windows' own
/// Open with), then "Choose an app…", which searches the app catalog and indexed .exe files and can save the choice as
/// a rule (also as the Enter action for that extension). Built on the UI thread, like every action list; the Windows
/// handlers are COM objects of that thread, cached for a minute per extension.
/// </summary>
internal sealed class OpenWith(SettingsStore settings, ShellIndex shell, IndexClient index)
{
    /// <summary>Set at startup; <see cref="ActionKits.File"/> uses it (null: no Open with).</summary>
    public static OpenWith? Shared { get; set; }

    public const string Glyph = "\uE7AC"; // OpenWith
    private const string AppGlyph = "\uE8E5";
    private const int MaxHandlers = 12, MaxCandidates = 8, ExeHits = 40;
    private static readonly TimeSpan HandlerCacheTime = TimeSpan.FromMinutes(1);

    /// <summary>New indexed .exe results for "Choose an app…" arrived (background thread): rebuild the rows.</summary>
    public event Action? CandidatesChanged;

    public SettingsStore Settings => settings;

    public static string ExtensionOf(string path) => Path.GetExtension(path).ToLowerInvariant();

    /// <summary>The user's rules for this file, in their order.</summary>
    public IReadOnlyList<OpenWithRule> RulesFor(string path)
    {
        var ext = ExtensionOf(path);
        return settings.Current.OpenWith.Where(r => (ext.Length > 0 && r.Extensions.Contains(ext)) || r.Extensions.Contains("*")).ToList();
    }

    /// <summary>The rule Enter uses for this file: the first with <see cref="OpenWithRule.Enter"/> for its extension,
    /// else the first for "*"; only when its program exists.</summary>
    public OpenWithRule? EnterRule(string path)
    {
        var ext = ExtensionOf(path);
        var rules = settings.Current.OpenWith;
        var rule = (ext.Length > 0 ? rules.FirstOrDefault(r => r.Enter && r.Extensions.Contains(ext)) : null)
                   ?? rules.FirstOrDefault(r => r.Enter && r.Extensions.Contains("*"));
        return rule is not null && File.Exists(rule.Exe) ? rule : null;
    }

    // ---- launching -----------------------------------------------------------------------------------

    /// <summary>Fills <c>{path}</c>, <c>{folder}</c> (a drive root as <c>D:\.</c>, so a closing quote isn't escaped)
    /// and <c>{name}</c>.</summary>
    public static string Expand(string arguments, string path)
    {
        var folder = Path.GetDirectoryName(path) ?? path;
        if (folder.EndsWith('\\')) folder += ".";
        return arguments.Replace("{path}", path, StringComparison.OrdinalIgnoreCase)
            .Replace("{folder}", folder, StringComparison.OrdinalIgnoreCase)
            .Replace("{name}", Path.GetFileName(path), StringComparison.OrdinalIgnoreCase);
    }

    public static void Launch(string exe, string arguments, string path)
    {
        var args = Expand(string.IsNullOrWhiteSpace(arguments) ? OpenWithRule.DefaultArguments : arguments, path);
        Log.Info($"open with {exe} {args}");
        Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(path) ?? "",
        })?.Dispose();
    }

    // ---- the action rows -----------------------------------------------------------------------------

    /// <summary>The first rows of a file's actions: "Open with X" (Enter) and "Open with default app" when a rule is
    /// the Enter action for it, otherwise <paramref name="open"/>.</summary>
    public IReadOnlyList<ResultAction> DefaultActions(string path, ResultAction open)
    {
        if (EnterRule(path) is not { } rule) return [open];
        return
        [
            new ResultAction($"Open with {rule.Name}", Glyph, () => { Launch(rule.Exe, rule.Arguments, path); return Task.CompletedTask; },
                Detail: "your Enter app", Id: "file.openWithRule"),
            open with { Title = "Open with default app" },
        ];
    }

    /// <summary>The "Open with ›" row.</summary>
    public ResultAction Menu(string path) =>
        new("Open with", Glyph, null, Children: () => Rows(path), Flags: ActionFlags.NoShortcuts, Id: "file.openWith");

    private IReadOnlyList<ResultAction> Rows(string path)
    {
        var ext = ExtensionOf(path);
        var rows = new List<ResultAction>();
        var ruleExes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in RulesFor(path))
        {
            ruleExes.Add(rule.Exe);
            if (!File.Exists(rule.Exe))
            {
                rows.Add(new ResultAction(rule.Name, Glyph, null, Detail: $"not found: {rule.Exe}", Flags: ActionFlags.Disabled));
                continue;
            }
            var r = rule;
            rows.Add(new ResultAction(rule.Name, Glyph, () => { Launch(r.Exe, r.Arguments, path); return Task.CompletedTask; },
                Detail: rule.Enter && ReferenceEquals(EnterRule(path), rule) ? "your app · ↵ default" : "your app"));
        }
        if (settings.Current.OpenWithSolutionIdes)
        {
            var apps = shell.Apps.Where(a => !a.HasArguments).Select(a => (a.Name, Exe: ExeOf(a))).Where(a => a.Exe is not null)
                .Select(a => (a.Name, a.Exe!));
            foreach (var ide in SolutionIdes(ext, apps))
            {
                if (!ruleExes.Add(ide.Exe)) continue;
                var i = ide;
                rows.Add(new ResultAction(ide.Name, AppGlyph, () => { Launch(i.Exe, i.Arguments, path); return Task.CompletedTask; },
                    Detail: ide.Detail));
            }
        }
        foreach (var handler in HandlersFor(ext))
        {
            // Windows' entry for an app the user already has a rule for (or an IDE row) would only repeat it.
            if (ruleExes.Contains(handler.Name)) continue;
            var h = handler;
            rows.Add(new ResultAction(handler.UiName, AppGlyph, () => InvokeAsync(h.Name, h.UiName, path), Detail: "Windows"));
        }
        rows.Add(new ResultAction("Choose an app…", "\uE721", null, Flags: ActionFlags.NoUsage,
            Input: text => ChooseRows(path, text),
            InputPlaceholder: "App name, .exe name or full path; ↵ picks"));
        return rows;
    }

    private IReadOnlyList<ResultAction> ChooseRows(string path, string text)
    {
        var candidates = Candidates(text);
        if (candidates.Count == 0)
            return [new ResultAction(text.Trim().Length == 0 ? "Type an app's name, an .exe name or a full path"
                : "No app or .exe matches", "", null, Flags: ActionFlags.Disabled)];
        return candidates.Select(c => new ResultAction(c.Name, AppGlyph, null, Detail: CandidateDetail(c),
            Children: () => ChoiceRows(c, path))).ToList();
    }

    /// <summary>The program's path, and how many other copies of it were found ("+ 7 more copies").</summary>
    internal static string CandidateDetail(Candidate c) => c.Copies.Count switch
    {
        0 => c.Exe,
        1 => c.Exe + " · 1 more copy",
        var n => $"{c.Exe} · {n} more copies",
    };

    /// <summary>What to do with a chosen app: open the file once, or also keep offering it (and use it for Enter).</summary>
    private IReadOnlyList<ResultAction> ChoiceRows(Candidate app, string path)
    {
        var ext = ExtensionOf(path);
        Task Open() { Launch(app.Exe, OpenWithRule.DefaultArguments, path); return Task.CompletedTask; }
        var rows = new List<ResultAction> { new("Open once", Glyph, Open) };
        if (app.Copies.Count > 0)
            rows.Add(new ResultAction("Another copy", AppGlyph, null, Hint: $"{app.Copies.Count + 1} found",
                Children: () => app.Copies.Select(copy => new ResultAction(copy, AppGlyph, null,
                    Children: () => ChoiceRows(new Candidate(app.Name, copy), path))).ToList()));
        if (ext.Length == 0) return rows;
        if (settings.IsBroken)
        {
            rows.Add(new ResultAction("settings.json has a JSON error; fix it to save apps", "", null, Flags: ActionFlags.Disabled));
            return rows;
        }
        rows.Add(new ResultAction($"Always offer for {ext}", Glyph, () => { AddRule(app.Name, app.Exe, ext, enter: false); return Open(); },
            Detail: "opens it now and adds it to Open with"));
        rows.Add(new ResultAction($"Always offer, and use for Enter on {ext}", Glyph, () => { AddRule(app.Name, app.Exe, ext, enter: true); return Open(); },
            Detail: "opens it now; Ctrl+K keeps the default app"));
        return rows;
    }

    /// <summary>Saves "offer <paramref name="exe"/> for <paramref name="ext"/>" (and Enter). Reuses the app's rule when
    /// it has one with the same Enter setting; an Enter rule goes first, so it wins over older ones.</summary>
    public bool AddRule(string name, string exe, string ext, bool enter)
    {
        bool saved = settings.Update(s =>
        {
            var sameExe = s.OpenWith.Where(r => r.Exe.Equals(exe, StringComparison.OrdinalIgnoreCase)).ToList();
            if (sameExe.Any(r => r.Extensions.Contains(ext) && (r.Enter || !enter))) return; // already there
            if (enter)
            {
                // The extension moves from the app's plain rule to its Enter rule.
                foreach (var r in sameExe.Where(r => !r.Enter && r.Extensions.Remove(ext) && r.Extensions.Count == 0)) s.OpenWith.Remove(r);
            }
            var rule = sameExe.FirstOrDefault(r => r.Enter == enter && s.OpenWith.Contains(r));
            if (rule is null)
            {
                rule = new OpenWithRule { Name = name, Exe = exe, Enter = enter };
                if (enter) s.OpenWith.Insert(0, rule); else s.OpenWith.Add(rule);
            }
            else if (enter)
            {
                s.OpenWith.Remove(rule);
                s.OpenWith.Insert(0, rule);
            }
            rule.Extensions.Add(ext);
        });
        Log.Info(saved ? $"open with: {name} ({exe}) for {ext}{(enter ? ", Enter" : "")}" : $"open with: rule for {ext} not saved");
        return saved;
    }

    // ---- folders --------------------------------------------------------------------------------------

    /// <summary>The editors that open a folder, by their program's file name.</summary>
    private static readonly (string Stem, string Name)[] FolderIdes =
        [("code", "VS Code"), ("code - insiders", "VS Code Insiders"), ("rider64", "Rider"), ("rider", "Rider"), ("devenv", "Visual Studio")];

    /// <summary>"Open folder with ›" on every folder kind: the user's apps for folders (rules for <c>&lt;folder&gt;</c>),
    /// then the installed VS Code, Rider and Visual Studio (from the Start menu, and VS Code where the launcher finds it).
    /// Built when opened, like Open with ›.</summary>
    public ResultAction FolderMenu(string folder) =>
        new("Open folder with", Glyph, null, Children: () => FolderRows(folder), Flags: ActionFlags.NoShortcuts, Id: "folder.openWith");

    internal IReadOnlyList<ResultAction> FolderRows(string folder)
    {
        var rows = new List<ResultAction>();
        var exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rule in settings.Current.OpenWith.Where(r => r.Extensions.Contains(OpenWithRule.FolderExtension)))
        {
            if (!File.Exists(rule.Exe)) { rows.Add(new ResultAction(rule.Name, Glyph, null, Detail: $"not found: {rule.Exe}", Flags: ActionFlags.Disabled)); continue; }
            exes.Add(rule.Exe);
            var r = rule;
            rows.Add(new ResultAction(rule.Name, Glyph, () => { Launch(r.Exe, r.Arguments, folder); return Task.CompletedTask; }, Detail: "your app"));
        }
        var apps = shell.Apps.Where(a => !a.HasArguments).Select(a => (a.Name, Exe: ExeOf(a))).Where(a => a.Exe is not null)
            .Select(a => (a.Name, Exe: a.Exe!)).ToList();
        if (Actions.FindVsCode() is { } code) apps.Add(("VS Code", code));
        foreach (var (name, exe) in FolderEditors(apps))
        {
            if (!exes.Add(exe)) continue;
            var e = exe;
            rows.Add(new ResultAction(name, AppGlyph, () => { Launch(e, OpenWithRule.DefaultArguments, folder); return Task.CompletedTask; },
                Detail: "installed editor"));
        }
        if (rows.Count == 0)
            rows.Add(new ResultAction("No editor for folders found", "", null, Flags: ActionFlags.Disabled,
                Detail: "add one in Settings › Open with, file type: folder"));
        return rows;
    }

    /// <summary>The installed editors that open folders among <paramref name="apps"/>, VS Code first, one per program.</summary>
    internal static IReadOnlyList<(string Name, string Exe)> FolderEditors(IEnumerable<(string Name, string Exe)> apps)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return apps.Select(a => (a.Name, a.Exe, Order: Array.FindIndex(FolderIdes, i => i.Stem.Equals(Path.GetFileNameWithoutExtension(a.Exe), StringComparison.OrdinalIgnoreCase))))
            .Where(a => a.Order >= 0 && seen.Add(a.Exe))
            .OrderBy(a => a.Order).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .Select(a => (a.Name, a.Exe)).ToList();
    }

    // ---- IDEs for solutions --------------------------------------------------------------------------

    /// <summary>The extensions <see cref="SolutionIdes"/> knows: Visual Studio solutions, old and new format.</summary>
    internal static readonly string[] SolutionExtensions = [".sln", ".slnx"];

    /// <summary>The IDEs for a solution, by their program's file name: Visual Studio and Rider open the solution, VS Code
    /// its folder (its C# extension finds the solution there).</summary>
    private static readonly (string Stem, string Arguments, string Detail)[] Ides =
    [
        ("devenv", OpenWithRule.DefaultArguments, "installed IDE"),
        ("rider64", OpenWithRule.DefaultArguments, "installed IDE"),
        ("rider", OpenWithRule.DefaultArguments, "installed IDE"),
        ("code", "\"{folder}\"", "installed IDE · opens the folder"),
        ("code - insiders", "\"{folder}\"", "installed IDE · opens the folder"),
    ];

    internal sealed record SolutionIde(string Name, string Exe, string Arguments, string Detail);

    /// <summary>Open with's rows for a <c>.sln</c> or <c>.slnx</c> (<c>openWithSolutionIdes</c>): every installed Visual
    /// Studio, Rider and VS Code among <paramref name="apps"/> (Start menu apps and the program each starts), in that order,
    /// one row per program. Nothing for other extensions.</summary>
    internal static IReadOnlyList<SolutionIde> SolutionIdes(string ext, IEnumerable<(string Name, string Exe)> apps)
    {
        if (!SolutionExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase)) return [];
        var found = new List<(int Order, SolutionIde Ide)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, exe) in apps)
        {
            int order = Array.FindIndex(Ides, ide => ide.Stem.Equals(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase));
            if (order < 0 || !seen.Add(exe)) continue;
            found.Add((order, new SolutionIde(name, exe, Ides[order].Arguments, Ides[order].Detail)));
        }
        return found.OrderBy(f => f.Order).ThenBy(f => f.Ide.Name, StringComparer.OrdinalIgnoreCase).Select(f => f.Ide).ToList();
    }

    // ---- choosing an app -----------------------------------------------------------------------------

    /// <param name="Copies">Other copies of the same program file name (indexed .exe files), best first.</param>
    internal sealed record Candidate(string Name, string Exe, IReadOnlyList<string> Copies)
    {
        public Candidate(string name, string exe) : this(name, exe, []) { }
    }

    private readonly Lock _gate = new();
    private string? _exeWanted, _exeCachedFor;
    private bool _exeRunning;
    private IReadOnlyList<IndexHit> _exeCached = [];
    private readonly Dictionary<string, string?> _appExe = new(StringComparer.Ordinal);

    /// <summary>A typed full path to a program, then matching apps (Win32 programs; Store apps that open the file
    /// type are in Windows' list already), then indexed .exe files: one row per program file name (copies of the same exe
    /// in other folders go under its row, <see cref="Candidate.Copies"/>), the copy in Program Files, the user's own
    /// programs folder or Windows first (<see cref="ExeRank"/>).</summary>
    public IReadOnlyList<Candidate> Candidates(string text)
    {
        var typed = text.Trim().Trim('"');
        var query = typed.ToLowerInvariant();
        if (query.Length == 0) return [];
        var list = new List<Candidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, string exe) { if (list.Count < MaxCandidates && seen.Add(exe)) list.Add(new Candidate(name, exe)); }

        if (Path.IsPathFullyQualified(typed) && typed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(typed))
            Add(Path.GetFileNameWithoutExtension(typed), typed);

        foreach (var (app, exe, _) in shell.Apps
                     .Select(a => (App: a, Exe: ExeOf(a), Match: Fuzzy.Match(query, a.Name)))
                     .Where(x => x.Exe is not null && x.Match.Found && x.Match.Quality >= MatchQuality.Substring)
                     .OrderByDescending(x => x.Match).Take(5))
            Add(app.Name, exe!);

        if (query.Length >= 2 && !Path.IsPathFullyQualified(typed))
        {
            IReadOnlyList<IndexHit> hits;
            lock (_gate)
            {
                if (_exeCachedFor != query) RequestExes(query);
                hits = _exeCachedFor == query ? _exeCached : [];
            }
            var exes = hits.Where(h => !h.Folder && h.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && !IsPackagedPath(h.Path))
                .Select(h => h.Path).ToList();
            GroupCopies(list, seen, exes, PreferredRoots.Value, MaxCandidates);
        }
        return list;
    }

    /// <summary>Adds indexed programs to <paramref name="list"/>: copies of a program already listed (an app's exe) go
    /// under it; the rest become one row per file name, its best-placed copy on the row, groups in order of their best copy
    /// (<see cref="ExeRank"/>, then the index's order).</summary>
    internal static void GroupCopies(List<Candidate> list, HashSet<string> seen, IReadOnlyList<string> exes, IReadOnlyList<string> preferred,
        int max)
    {
        var groups = exes.Where(seen.Add)
            .Select((exe, order) => (Exe: exe, Order: order, Rank: ExeRank(exe, preferred)))
            .GroupBy(x => Path.GetFileName(x.Exe), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(x => x.Rank).ThenBy(x => x.Exe.Length).ThenBy(x => x.Order).ToList())
            .OrderBy(g => g[0].Rank).ThenBy(g => g.Min(x => x.Order))
            .ToList();
        foreach (var group in groups)
        {
            var name = Path.GetFileName(group[0].Exe);
            int listed = list.FindIndex(c => Path.GetFileName(c.Exe).Equals(name, StringComparison.OrdinalIgnoreCase));
            if (listed >= 0)
            {
                list[listed] = list[listed] with { Copies = [.. list[listed].Copies, .. group.Select(x => x.Exe)] };
                continue;
            }
            if (list.Count >= max) continue;
            list.Add(new Candidate(Path.GetFileNameWithoutExtension(name), group[0].Exe, group.Skip(1).Select(x => x.Exe).ToList()));
        }
    }

    /// <summary>Where a program is: 0 in Program Files, the user's own programs folder (<c>%LOCALAPPDATA%\Programs</c>) or
    /// straight in Windows or System32 (Notepad); 1 anywhere else (a copy in a build output, a backup or a Wine prefix).</summary>
    internal static int ExeRank(string exe, IReadOnlyList<string> preferred)
    {
        foreach (var root in preferred)
        {
            if (root.EndsWith('|'))
            {
                // A folder whose own programs count, not its subfolders' (Windows, System32).
                var folder = root[..^1];
                if (string.Equals(Path.GetDirectoryName(exe), folder, StringComparison.OrdinalIgnoreCase)) return 0;
            }
            else if (exe.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return 0;
        }
        return 1;
    }

    /// <summary>The roots <see cref="ExeRank"/> prefers, each ending in <c>\</c> (a folder) or <c>|</c> (only its own
    /// programs).</summary>
    private static readonly Lazy<IReadOnlyList<string>> PreferredRoots = new(() =>
    {
        var roots = new List<string>();
        void Tree(string? path) { if (!string.IsNullOrEmpty(path)) roots.Add(path.TrimEnd('\\') + "\\"); }
        void Own(string? path) { if (!string.IsNullOrEmpty(path)) roots.Add(path.TrimEnd('\\') + "|"); }
        Tree(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        Tree(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
        Tree(Environment.GetEnvironmentVariable("ProgramW6432"));
        Tree(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs"));
        Own(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        Own(Environment.SystemDirectory);
        return roots.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    });

    private void RequestExes(string query)
    {
        _exeWanted = query;
        if (_exeRunning) return;
        _exeRunning = true;
        Background.Run("open with: indexed apps", async () =>
        {
            while (true)
            {
                string q;
                lock (_gate) q = _exeWanted!;
                IndexReply? reply = null;
                // Enough for the copies of one program not to push out another's (they're grouped by name).
                try { reply = await index.SearchAsync($"{q} *.exe", ExeHits); }
                catch (Exception e) { Log.Error("open with: indexed apps", e); }
                bool latest;
                lock (_gate)
                {
                    _exeCachedFor = q;
                    _exeCached = reply?.Hits ?? [];
                    latest = _exeWanted == q;
                    if (latest) _exeRunning = false;
                }
                if (!latest) continue;
                if (reply is { Hits.Count: > 0 }) CandidatesChanged?.Invoke();
                return;
            }
        });
    }

    /// <summary>The program an app entry starts: its shortcut's target, or an AppsFolder ID that is a path
    /// (<c>{known folder GUID}\VS Code\Code.exe</c>). Null for Store apps and documents.</summary>
    private string? ExeOf(AppEntry app)
    {
        lock (_appExe)
        {
            if (_appExe.TryGetValue(app.Id, out var known)) return known;
            string? exe = null;
            if (app.TargetPath is { } target && target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = target;
            else if (!app.IsPackaged && app.Id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) exe = ResolveKnownFolderPath(app.Id);
            if (exe is not null && (IsPackagedPath(exe) || !File.Exists(exe))) exe = null;
            _appExe[app.Id] = exe;
            return exe;
        }
    }

    /// <summary>A Store app's program (<c>…\WindowsApps\…</c>) can't be started by path; Windows' list covers those apps.</summary>
    private static bool IsPackagedPath(string path) => path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase);

    private static string? ResolveKnownFolderPath(string id)
    {
        if (Path.IsPathFullyQualified(id)) return id;
        if (id.Length < 40 || id[0] != '{' || id[37] != '}' || !Guid.TryParse(id[1..37], out var folderId)) return null;
        return KnownFolder.PathOf(folderId) is { } root ? root + id[38..] : null; // id[38..] starts with '\'
    }

    // ---- Windows' handlers ---------------------------------------------------------------------------

    /// <param name="Name">The program (a path for desktop apps).</param>
    internal sealed record WindowsHandler(string Name, string UiName, IAssocHandler Handler);

    private readonly Dictionary<string, (DateTime At, IReadOnlyList<WindowsHandler> List)> _handlers = new(StringComparer.Ordinal);

    /// <summary>The recommended handlers Windows lists in its own Open with (UI thread only).</summary>
    public IReadOnlyList<WindowsHandler> HandlersFor(string ext)
    {
        if (ext.Length == 0) return [];
        if (_handlers.TryGetValue(ext, out var cached) && DateTime.UtcNow - cached.At < HandlerCacheTime) return cached.List;
        var list = EnumerateHandlers(ext);
        // The previous list's handlers are shell objects; release them rather than leave them to the finalizer.
        if (_handlers.TryGetValue(ext, out var old))
            foreach (var handler in old.List) Marshal.ReleaseComObject(handler.Handler);
        _handlers[ext] = (DateTime.UtcNow, list);
        return list;
    }

    /// <summary>The recommended handlers for an extension, as COM objects of the calling thread.</summary>
    private static List<WindowsHandler> EnumerateHandlers(string ext)
    {
        var list = new List<WindowsHandler>();
        try
        {
            int hr = SHAssocEnumHandlers(ext, AssocFilterRecommended, out var handlers);
            if (hr >= 0 && handlers is not null)
            {
                var one = new IAssocHandler[1];
                while (list.Count < MaxHandlers && handlers.Next(1, one, out uint fetched) == 0 && fetched == 1)
                {
                    try
                    {
                        one[0].GetName(out var name);
                        one[0].GetUIName(out var uiName);
                        if (!string.IsNullOrWhiteSpace(uiName)) list.Add(new WindowsHandler(name ?? "", uiName, one[0]));
                    }
                    catch (COMException) { }
                }
            }
        }
        catch (Exception e) { Log.Error($"open with: Windows' apps for {ext}", e); }
        return list;
    }

    /// <summary>
    /// Opens the file with the Windows handler of that name, on a short-lived STA thread of its own: a handler can take
    /// seconds to start its app (DDE, a slow or network path), which on the UI thread would hang the launcher. The handler
    /// is looked up again on that thread, because the UI thread's COM objects would run their calls back on the UI thread.
    /// </summary>
    public static Task InvokeAsync(string name, string uiName, string path)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                var handlers = EnumerateHandlers(ExtensionOf(path));
                var handler = handlers.FirstOrDefault(h => h.Name == name && h.UiName == uiName)
                    ?? handlers.FirstOrDefault(h => h.UiName == uiName)
                    ?? throw new InvalidOperationException($"Windows no longer offers {uiName} for {ExtensionOf(path)} files");
                Invoke(handler, path);
                foreach (var h in handlers) Marshal.ReleaseComObject(h.Handler);
                done.SetResult();
            }
            catch (Exception e) { done.SetException(e); }
        })
        { IsBackground = true, Name = "open with" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Opens the file with a Windows handler, the way Windows' Open with does (packaged apps included).</summary>
    public static void Invoke(WindowsHandler handler, string path)
    {
        Log.Info($"open with {handler.UiName} ({handler.Name}): {path}");
        var iid = typeof(IShellItem).GUID;
        Marshal.ThrowExceptionForHR(Native.ShellItemFromParsingName(path, IntPtr.Zero, ref iid, out var item));
        var bhid = BhidDataObject;
        var iidData = typeof(System.Runtime.InteropServices.ComTypes.IDataObject).GUID;
        item.BindToHandler(IntPtr.Zero, ref bhid, ref iidData, out var data);
        handler.Handler.Invoke(data);
    }

    // ---- interop -------------------------------------------------------------------------------------

    private const int AssocFilterRecommended = 1;
    private static readonly Guid BhidDataObject = new("b8c0bd9f-ed24-455c-83e6-d5390c4fe8c4");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHAssocEnumHandlers(string extension, int filter, out IEnumAssocHandlers handlers);

    [ComImport, Guid("973810ae-9599-4b88-9e4d-6ee98c9552da"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEnumAssocHandlers
    {
        [PreserveSig] int Next(uint count, [Out, MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.Interface, SizeParamIndex = 0)] IAssocHandler[] items, out uint fetched);
    }

    [ComImport, Guid("f04061ac-1659-4a3f-a954-775aa57fc083"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAssocHandler
    {
        void GetName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetUIName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        void GetIconLocation([MarshalAs(UnmanagedType.LPWStr)] out string path, out int index);
        [PreserveSig] int IsRecommended();
        void MakeDefault([MarshalAs(UnmanagedType.LPWStr)] string description);
        void Invoke([MarshalAs(UnmanagedType.Interface)] object dataObject);
        void CreateInvoker([MarshalAs(UnmanagedType.Interface)] object dataObject, out IntPtr invoker);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
        void GetParent(out IShellItem parent);
        void GetDisplayName(uint sigdn, out IntPtr name);
        void GetAttributes(uint mask, out uint attributes);
        void Compare(IShellItem other, uint hint, out int order);
    }
}
