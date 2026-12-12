using System.Text.Json;
using System.Text.Json.Serialization;

namespace GlazeLauncher;

// Saved projects (roadmap W7): a named group of folders, editor workspaces and web pages the user chose, kept in
// projects.json; a dry run says which are open, and Open missing opens the rest. Nothing is learned from history.

/// <summary><c>projects</c> in settings.json.</summary>
internal sealed class ProjectSettings
{
    /// <summary>Save project… and the saved projects in Commands, All and the <c>#</c> list. Off by default: then nothing
    /// new shows and projects.json isn't read.</summary>
    public bool Enabled { get; set; }

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>One thing a project opens: a folder (in Explorer), an editor workspace (a folder in VS Code) or a web page in
/// a browser profile. Only these fields are stored; no titles, handles or history.</summary>
internal sealed class ProjectMember
{
    public const string FolderKind = "folder", EditorKind = "editor", PageKind = "page";

    public string Kind { get; set; } = "";
    /// <summary>A folder member's path.</summary>
    public string? Path { get; set; }
    /// <summary>An editor member's folder.</summary>
    public string? Folder { get; set; }
    /// <summary>A page member's address, browser process (<c>msedge</c>) and profile folder (<c>Default</c>).</summary>
    public string? Url { get; set; }
    public string? Browser { get; set; }
    public string? Profile { get; set; }

    public static ProjectMember OfFolder(string path) => new() { Kind = FolderKind, Path = path };
    public static ProjectMember OfEditor(string folder) => new() { Kind = EditorKind, Folder = folder };
    public static ProjectMember OfPage(string url, string browser, string profile) =>
        new() { Kind = PageKind, Url = url, Browser = browser, Profile = profile };

    /// <summary>The same member twice is one: a path in any case, a page by <see cref="Destinations.Page"/>.</summary>
    [JsonIgnore] public string Key => Kind switch
    {
        FolderKind => "folder:" + (Path ?? "").TrimEnd('\\').ToUpperInvariant(),
        EditorKind => "editor:" + (Folder ?? "").TrimEnd('\\').ToUpperInvariant(),
        _ => Destinations.Page(Url, Browser, Profile) ?? "page:" + Url,
    };

    [JsonIgnore] public bool Valid => Kind switch
    {
        FolderKind => ReviewLink.ValidFolder(Path),
        EditorKind => ReviewLink.ValidFolder(Folder),
        PageKind => ProjectSafety.RefusePage(Url) is null && !string.IsNullOrWhiteSpace(Browser) && !string.IsNullOrWhiteSpace(Profile),
        _ => false,
    };

    /// <summary>What a row calls it: the folder's name, "VS Code · name", or the page's address without its scheme.</summary>
    [JsonIgnore] public string Label => Kind switch
    {
        FolderKind => Name(Path),
        EditorKind => "VS Code · " + Name(Folder),
        _ => UrlMatch.WithoutScheme(Url ?? "") is { Length: > 70 } long_ ? long_[..69] + "…" : UrlMatch.WithoutScheme(Url ?? ""),
    };

    /// <summary>Exactly what is stored, for the Save checklist and the dry run.</summary>
    [JsonIgnore] public string Stored => Kind switch
    {
        FolderKind => Path ?? "",
        EditorKind => "VS Code: " + Folder,
        _ => $"{Url} · {Browser} · {Profile}",
    };

    private static string Name(string? path) =>
        path is null ? "" : System.IO.Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } name ? name : path;

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

internal sealed class Project
{
    /// <summary>Stable: rename keeps it, so the project's usage, pin and aliases stay (usage key <c>project:&lt;id&gt;</c>).</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<ProjectMember> Members { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }

    /// <summary>"2 folders, 1 page".</summary>
    [JsonIgnore] public string Summary
    {
        get
        {
            int folders = Members.Count(m => m.Kind == ProjectMember.FolderKind);
            int editors = Members.Count(m => m.Kind == ProjectMember.EditorKind);
            int pages = Members.Count(m => m.Kind == ProjectMember.PageKind);
            var parts = new List<string>();
            if (folders > 0) parts.Add(folders == 1 ? "1 folder" : $"{folders} folders");
            if (editors > 0) parts.Add(editors == 1 ? "1 editor" : $"{editors} editors");
            if (pages > 0) parts.Add(pages == 1 ? "1 page" : $"{pages} pages");
            return parts.Count == 0 ? "empty" : string.Join(", ", parts);
        }
    }
}

internal sealed class ProjectFile
{
    public int Version { get; set; } = ProjectStore.Version;
    public List<Project> Projects { get; set; } = [];

    [JsonExtensionData] public Dictionary<string, JsonElement>? Unknown { get; set; }
}

/// <summary>
/// <c>projects.json</c> in the data folder: read when first needed and again when the file changes (checked at most once a
/// second), written whole through a temporary file. A file that isn't valid JSON is moved aside as
/// <c>projects.json.bad-&lt;time&gt;</c> and the list says so; a file from a newer version is left alone and not written.
/// </summary>
internal sealed class ProjectStore(string path, Func<DateTime>? clock = null)
{
    public const int Version = 1, MaxProjects = 20, MaxMembers = 20, MaxName = 60;

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
    };

    private readonly Func<DateTime> _now = clock ?? (() => DateTime.UtcNow);
    private readonly Lock _gate = new();
    private List<Project> _projects = [];
    private DateTime _stamp = DateTime.MinValue, _checked = DateTime.MinValue;
    private bool _readOnly;

    public string Path => path;

    /// <summary>Why the list may be incomplete (a bad or newer file); null when all is well.</summary>
    public string? Problem { get; private set; }

    public IReadOnlyList<Project> Projects
    {
        get
        {
            lock (_gate)
            {
                Refresh();
                return _projects.ToList();
            }
        }
    }

    public Project? Find(string id) => Projects.FirstOrDefault(p => p.Id == id);

    private void Refresh()
    {
        var now = _now();
        if (now - _checked < TimeSpan.FromSeconds(1) && _checked != DateTime.MinValue) return;
        _checked = now;
        var stamp = File.Exists(path) ? File.GetLastWriteTimeUtc(path) : DateTime.MinValue;
        if (stamp == _stamp) return;
        _stamp = stamp;
        Load();
    }

    private void Load()
    {
        _projects = [];
        Problem = null;
        _readOnly = false;
        if (!File.Exists(path)) return;
        try
        {
            var file = JsonSerializer.Deserialize<ProjectFile>(File.ReadAllText(path), Json) ?? new ProjectFile();
            if (file.Version > Version)
            {
                _readOnly = true;
                Problem = $"projects.json is from a newer version ({file.Version}); it's only read";
            }
            _projects = Clean(file.Projects);
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            var aside = $"{path}.bad-{DateTime.Now:yyyyMMdd-HHmmss}";
            try { File.Move(path, aside); } catch (IOException) { aside = path; }
            Problem = $"projects.json couldn't be read; kept as {System.IO.Path.GetFileName(aside)}";
            Log.Info($"projects: {Problem} ({e.GetType().Name})");
            _stamp = DateTime.MinValue;
        }
    }

    private static List<Project> Clean(List<Project>? projects)
    {
        var list = new List<Project>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in projects ?? [])
        {
            if (p is null || string.IsNullOrWhiteSpace(p.Id) || !ids.Add(p.Id) || list.Count >= MaxProjects) continue;
            var members = (p.Members ?? []).Where(m => m is not null && m.Valid).DistinctBy(m => m.Key).Take(MaxMembers).ToList();
            var name = (p.Name ?? "").Trim();
            list.Add(new Project { Id = p.Id, Name = name.Length > 0 ? name[..Math.Min(name.Length, MaxName)] : "Project", Members = members, Unknown = p.Unknown });
        }
        return list;
    }

    /// <summary>Saves a new project; null when there's no room, nothing to save or the file can't be written.</summary>
    public Project? Add(string name, IReadOnlyList<ProjectMember> members)
    {
        name = name.Trim();
        var valid = members.Where(m => m.Valid).DistinctBy(m => m.Key).Take(MaxMembers).ToList();
        if (name.Length == 0 || valid.Count == 0) return null;
        lock (_gate)
        {
            Refresh();
            if (_readOnly || _projects.Count >= MaxProjects) return null;
            var project = new Project { Id = "p-" + Guid.NewGuid().ToString("N")[..10], Name = name[..Math.Min(name.Length, MaxName)], Members = valid };
            _projects.Add(project);
            return Save() ? project : null;
        }
    }

    public bool Rename(string id, string name)
    {
        name = name.Trim();
        if (name.Length == 0) return false;
        lock (_gate)
        {
            Refresh();
            if (_readOnly || _projects.FirstOrDefault(p => p.Id == id) is not { } project) return false;
            project.Name = name[..Math.Min(name.Length, MaxName)];
            return Save();
        }
    }

    /// <summary>Removes the project from the list only: its folders, pages and apps stay as they are.</summary>
    public bool Delete(string id)
    {
        lock (_gate)
        {
            Refresh();
            if (_readOnly || _projects.RemoveAll(p => p.Id == id) == 0) return false;
            return Save();
        }
    }

    private bool Save()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new ProjectFile { Projects = _projects }, Json));
            File.Move(temp, path, overwrite: true);
            _stamp = File.GetLastWriteTimeUtc(path);
            Problem = null;
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Error("projects: saving", e);
            return false;
        }
    }
}

/// <summary>Which pages a project may store: ordinary web pages without credentials or tokens in their address.</summary>
internal static class ProjectSafety
{
    private static readonly HashSet<string> SecretNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "token", "access_token", "id_token", "refresh_token", "code", "sig", "signature", "key", "apikey", "api_key",
        "password", "pwd", "pass", "auth", "secret", "client_secret", "session", "sessionid", "sid", "jwt", "otp",
    };

    /// <summary>Why the page can't be stored, or null when it can.</summary>
    public static string? RefusePage(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return "not a web page";
        if (uri.UserInfo.Length > 0) return "a user name or password is in its address";
        foreach (var part in (uri.Query.TrimStart('?') + "&" + uri.Fragment.TrimStart('#')).Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = Uri.UnescapeDataString(part.Split('=', 2)[0]);
            if (SecretNames.Contains(name)) return "a token or password is in its address";
        }
        return null;
    }
}

/// <summary>Opens a member (the app does it through Explorer, VS Code and the browser; tests record it).</summary>
internal interface IProjectOpener
{
    Task OpenFolder(string path);
    Task OpenEditor(string folder);
    Task OpenPage(ProjectMember page);
}

internal sealed class ShellProjectOpener : IProjectOpener
{
    public Task OpenFolder(string path) =>
        ExplorerFolders.Shared is { OpenInTab: true } folders ? folders.OpenAsync(path, () => Actions.OpenPath(path)) : Run(() => Actions.OpenPath(path));

    public Task OpenEditor(string folder)
    {
        if (Actions.FindVsCode() is null) throw new ActionFailedException("VS Code isn't installed");
        Actions.OpenInVsCode([folder]);
        return Task.CompletedTask;
    }

    public Task OpenPage(ProjectMember page)
    {
        if (BrowserProfile.For(page.Browser) is not { } browser) throw new ActionFailedException($"{page.Browser} isn't installed");
        FavoriteLocator.Open(new Favorite(page.Url!, page.Url!, "", browser, page.Profile!, page.Profile!), newWindow: false);
        return Task.CompletedTask;
    }

    private static Task Run(Action action)
    {
        action();
        return Task.CompletedTask;
    }
}

internal enum MemberState { Open, Missing, Ambiguous, Unavailable, Unknown }

/// <summary>A member's state now, why, and the windows or tabs it's open in (to switch to).</summary>
internal sealed record MemberStatus(ProjectMember Member, MemberState State, string Why, IReadOnlyList<OpenTarget> Targets);

/// <summary>A candidate in Save project…'s checklist: a member, or a refused row with the reason.</summary>
internal sealed record ProjectCandidate(ProjectMember? Member, string Label, string Detail, string? Refused);
