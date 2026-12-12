namespace GlazeLauncher;

/// <summary>
/// "Rank files in dependency and build folders lower" (<see cref="SearchSettings.DemoteBuildFolders"/>): a file index result
/// inside one of <see cref="SearchSettings.BuildFolders"/> (<c>node_modules</c>, <c>bin</c>, <c>obj</c> …) is marked
/// (<see cref="ResultItem.RankedLowerIn"/>) and the engine ranks it after everything else that matches. A query that names
/// the folder (<c>node_modules</c>, or at least 4 letters it starts with), an <c>in:</c> filter or a typed path keeps them
/// as they are. GlazeIndex's own demoted folders only order files among themselves; this orders them against apps and windows.
/// </summary>
internal sealed class BuildFolderRule
{
    public static readonly IReadOnlyList<string> Defaults =
        ["node_modules", "bin", "obj", ".git", ".vs", "packages", "dist", "build", "target", "__pycache__", ".venv", ".gradle", ".idea"];

    /// <summary>The fewest letters a word needs to name a folder by its start (<c>node</c> → node_modules).</summary>
    private const int MinPrefix = 4;

    private readonly HashSet<string> _names;
    private readonly List<string> _words;

    private BuildFolderRule(HashSet<string> names, List<string> words) => (_names, _words) = (names, words);

    /// <summary>Folder names made usable: trimmed (also of slashes), single names only, no repeats; null is the defaults.</summary>
    public static List<string> Clean(IEnumerable<string?>? names)
    {
        if (names is null) return [.. Defaults];
        var list = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names)
        {
            var name = raw?.Trim().Trim('\\', '/').Trim();
            if (string.IsNullOrEmpty(name) || name.IndexOfAny(['\\', '/']) >= 0) continue;
            if (seen.Add(name)) list.Add(name);
        }
        return list;
    }

    /// <summary>Names typed in a settings box (commas, semicolons or new lines between them).</summary>
    public static List<string> Parse(string text) => Clean(text.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The rule for one search; null when it's off, has no names, or the query asks for such places itself
    /// (an <c>in:</c> filter, a typed path).</summary>
    public static BuildFolderRule? For(SearchSettings? search, string queryText)
    {
        if (search is not { DemoteBuildFolders: true } || search.BuildFolders is not { Count: > 0 } folders) return null;
        var words = new List<string>();
        foreach (var token in FileQuery.Tokens(queryText))
        {
            if (token.StartsWith("in:", StringComparison.OrdinalIgnoreCase) && token.Length > 3) return null;
            if (FileQuery.IsFilter(token)) continue;
            var word = token.Trim('"', '*');
            if (word.IndexOfAny(['\\', '/']) >= 0) return null;
            if (word.Length > 0) words.Add(word);
        }
        return new BuildFolderRule(new HashSet<string>(folders, StringComparer.OrdinalIgnoreCase), words);
    }

    /// <summary>The first folder above <paramref name="path"/> that is in the list and that the query doesn't name; null
    /// when the path ranks as usual. The item's own name doesn't count (a folder called <c>build</c> is found normally).</summary>
    public string? FolderOf(string path)
    {
        int end = path.TrimEnd('\\', '/').LastIndexOfAny(['\\', '/']);
        if (end <= 0) return null;
        string? found = null;
        foreach (var segment in path[..end].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!_names.Contains(segment)) continue;
            if (Named(segment)) return null;
            found ??= segment;
        }
        return found;
    }

    private bool Named(string segment) => _words.Exists(word => word.Equals(segment, StringComparison.OrdinalIgnoreCase)
        || word.Length >= MinPrefix && segment.StartsWith(word, StringComparison.OrdinalIgnoreCase));
}
