using System.Text.RegularExpressions;

namespace GlazeLauncher;

/// <summary>
/// Sets the <c>bind_to_monitor</c> values of the group workspaces (11–19 and 10 … 61–69 and 60) in GlazeWM's config.yaml,
/// changing only those numbers so every other byte (comments, quoting, layout, line endings) stays.
/// <list type="bullet">
/// <item><b>Anchors</b> (the generated config): each <c>&amp;groupN_monitor</c> anchor, once per group, gets its monitor's
/// index and the other workspaces of the group follow through <c>*groupN_monitor</c>.</item>
/// <item><b>Entries</b> (a config without those six anchors, such as a hand-made one with
/// <c>- { name: '11', bind_to_monitor: 0 }</c>): each group workspace's own number, or the anchor on it, is set. An alias
/// is fine when its anchor sits on a workspace of the same group.</item>
/// </list>
/// </summary>
internal static class WorkspaceBindings
{
    internal enum Form { Anchors, Entries }

    /// <param name="Text">The config with the new numbers (null when <paramref name="Problem"/> is set).</param>
    /// <param name="Problem">Why the bindings can't be set, in words for the log, with what to do about it.</param>
    internal sealed record Result(string? Text, Form Form, string? Problem);

    private static readonly Regex[] AnchorPatterns = Enumerable.Range(1, WorkspaceGroups.MaxGroups)
        .Select(group => new Regex($@"(?m)^(\s*bind_to_monitor:\s*&group{group}_monitor[ \t]+)\d+(?=[ \t]*\r?$)"))
        .ToArray();

    private static readonly Regex Header = new(@"^workspaces\s*:(.*)$");
    private static readonly Regex Name = new(@"(?:^|[\s{,])name\s*:\s*(?:'([^']*)'|""([^""]*)""|([^\s,}\]]+))");
    private static readonly Regex Bind = new(
        @"(?:^|[\s{,])bind_to_monitor\s*:\s*(?:&(?<anchor>[^\s,{}\[\]]+)\s+)?(?<value>\d+)(?=\s*(?:$|[,}]))");
    private static readonly Regex Alias = new(@"(?:^|[\s{,])bind_to_monitor\s*:\s*\*(?<alias>[^\s,{}\[\]]+)");

    private const string Fix = "Give each workspace 11–19 and 10 (21–29 and 20 for the second monitor, and so on) a "
        + "'bind_to_monitor: 0' line, which the launcher then keeps up to date, or install the generated config "
        + "(Install.cmd -ReplaceGlazeConfig, which keeps a backup); then press Ctrl+Alt+R.";

    /// <param name="groups">Monitor index per group (element 0 is group 1): every index below the monitor count, once.
    /// A group without a monitor gets an index of its own past them (group N → N-1). Never one in use: when a monitor
    /// connects, GlazeWM 3.10.1 moves every workspace bound to its index there and opens the next one on a monitor that
    /// leaves empty. With all groups on one index that ran through all 60 workspaces, failed with "No workspace config
    /// available" and left a monitor without a workspace.</param>
    public static Result Apply(string text, IReadOnlyList<int> groups)
    {
        int IndexOf(int group) => group <= groups.Count ? groups[group - 1] : group - 1;

        var updated = text;
        bool anchors = true;
        for (int group = 1; group <= WorkspaceGroups.MaxGroups && anchors; group++)
        {
            var pattern = AnchorPatterns[group - 1];
            if (pattern.Matches(updated).Count != 1) anchors = false;
            else updated = pattern.Replace(updated, m => m.Groups[1].Value + IndexOf(group));
        }
        return anchors ? new Result(updated, Form.Anchors, null) : ApplyToEntries(text, IndexOf);
    }

    private sealed record Line(int Start, string Content, int Indent);

    private static Result ApplyToEntries(string text, Func<int, int> indexOf)
    {
        Result Problem(string message) => new(null, Form.Entries, $"GlazeWM config: {message} Workspaces don't follow the monitors until then. {Fix}");

        var lines = new List<Line>();
        foreach (Match m in Regex.Matches(text, @"[^\n]*\n|[^\n]+$"))
        {
            var raw = m.Value.TrimEnd('\r', '\n');
            var content = raw[..CommentStart(raw)].TrimEnd();
            lines.Add(new Line(m.Index, content, raw.Length - raw.TrimStart(' ').Length));
        }

        int header = lines.FindIndex(l => l.Indent == 0 && Header.IsMatch(l.Content));
        if (header < 0) return Problem("it has no workspaces section.");
        if (Header.Match(lines[header].Content).Groups[1].Value.Trim() is { Length: > 0 } inline && inline != "[]")
            return Problem("its workspaces are written as a one-line list, which the launcher doesn't edit.");

        // Each entry: the lines from its '-' to the next one at the same indent.
        var entries = new List<List<Line>>();
        int itemIndent = -1;
        for (int i = header + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Content.Length == 0) continue;
            bool item = line.Content.TrimStart().StartsWith('-');
            if (itemIndent < 0)
            {
                if (!item) break;
                itemIndent = line.Indent;
            }
            if (item && line.Indent == itemIndent) entries.Add([]);
            else if (line.Indent <= itemIndent) break;
            entries[^1].Add(line);
        }

        var targets = new List<(int Start, int Length, int Group)>();
        var anchorGroups = new Dictionary<string, int>(StringComparer.Ordinal);
        var aliases = new List<(string Workspace, string Alias, int Group)>();
        foreach (var entry in entries)
        {
            string? name = null;
            Match? bind = null, alias = null;
            int bindLine = 0;
            foreach (var line in entry)
            {
                if (name is null && Name.Match(line.Content) is { Success: true } n)
                    name = n.Groups[1].Success ? n.Groups[1].Value : n.Groups[2].Success ? n.Groups[2].Value : n.Groups[3].Value;
                if (bind is null && alias is null)
                {
                    if (Bind.Match(line.Content) is { Success: true } b) { bind = b; bindLine = line.Start; }
                    else if (Alias.Match(line.Content) is { Success: true } a) alias = a;
                }
            }
            int group = name is not null && WorkspaceGroups.TryParse(name, out int g, out _) ? g : 0;
            if (bind is not null && bind.Groups["anchor"].Success) anchorGroups[bind.Groups["anchor"].Value] = group;
            if (group == 0) continue;
            if (bind is not null) targets.Add((bindLine + bind.Groups["value"].Index, bind.Groups["value"].Length, group));
            else if (alias is not null) aliases.Add((name!, alias.Groups["alias"].Value, group));
        }

        foreach (var (workspace, alias, group) in aliases)
        {
            if (anchorGroups.GetValueOrDefault(alias) != group)
                return Problem($"workspace '{workspace}' takes its monitor from *{alias}, which isn't set on a workspace of the same group, so the launcher can't move it on its own.");
        }
        if (targets.Count == 0)
            return Problem("no workspace named 11–19 and 10 … 61–69 and 60 has a bind_to_monitor number or a &groupN_monitor anchor.");

        var result = new System.Text.StringBuilder(text);
        foreach (var (start, length, group) in targets.OrderByDescending(t => t.Start))
            result.Remove(start, length).Insert(start, indexOf(group).ToString(System.Globalization.CultureInfo.InvariantCulture));
        return new Result(result.ToString(), Form.Entries, null);
    }

    /// <summary>Where a YAML comment starts on <paramref name="line"/> (its length when there is none). A '#' inside a
    /// quoted scalar, or not after a space, isn't one.</summary>
    internal static int CommentStart(string line)
    {
        char quote = '\0', last = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote == '\'')
            {
                if (c != '\'') continue;
                if (i + 1 < line.Length && line[i + 1] == '\'') i++;
                else { quote = '\0'; last = c; }
            }
            else if (quote == '"')
            {
                if (c == '\\') i++;
                else if (c == '"') { quote = '\0'; last = c; }
            }
            else if (c == '#' && (i == 0 || char.IsWhiteSpace(line[i - 1]))) return i;
            else if ((c == '\'' || c == '"') && (last == '\0' || ":{[,-".Contains(last))) quote = c;
            else if (!char.IsWhiteSpace(c)) last = c;
        }
        return line.Length;
    }
}
