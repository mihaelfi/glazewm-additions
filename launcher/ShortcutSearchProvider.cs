using System.Diagnostics;

namespace GlazeLauncher;

/// <summary>
/// The contents of the shortcut folders (<c>indexedFolders</c>) as results, from the older launcher: their own "Shortcuts"
/// section after Apps in the All scope, and the Files scope (<c>?</c>), which with an empty query lists them all. On the
/// home screen only as the launcher's own recents; never with <c>@N</c>. A row matches by name, then by its target, then
/// by its folder, and carries the folder's badge. Nothing here touches a target on the network: no icon lookup, no
/// existence check, no browsing.
/// </summary>
internal sealed class ShortcutSearchProvider(ShortcutFolderIndex index) : IRefreshableSearchProvider, IAliasTargets
{
    private const string FolderGlyph = "\uE8B7";
    private const string FileGlyph = "\uE8A5";
    private const string LinkGlyph = "\uE71B";

    public int Priority => 60;
    public ResultKind Kind => ResultKind.Shortcut;
    public string SettingKey => ProviderSwitches.ShortcutsKey;
    public bool Offers => index.Items.Count > 0;

    /// <summary>Picks up a shortcut folder that has appeared since the last scan (the watchers cover the rest).</summary>
    public Task RefreshAsync(WmSnapshot snapshot) => index.CheckRootsAsync();

    /// <summary>A shortcut's name by its <see cref="Shortcut.Key"/> (for aliases), or null when it's gone.</summary>
    public string? DescribeAlias(string key) => index.Items.FirstOrDefault(s => s.Key == key)?.Name;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        var items = index.Items;
        if (context.Query.WorkspaceToken is not null && context.IsHome || items.Count == 0) yield break;

        foreach (var shortcut in items)
        {
            var key = shortcut.Key;
            if (context.IsHome && !context.ListAll && !context.Recents.ContainsKey(key)) continue;

            var label = Label(shortcut);
            var target = shortcut.Kind == ShortcutKind.ShellItem ? null : shortcut.Target;
            var groupStart = label.Length + 3;
            var subtitle = target is null ? $"{label} · {shortcut.Group}" : $"{label} · {shortcut.Group} · {target}";
            var match = default(TextMatch);
            int? subtitleStart = null;
            string? alias = null;
            if (!context.IsHome)
            {
                match = context.Match(shortcut.Name);
                if (target is not null)
                {
                    // The target finds it by path or address, the folder by group; a name match of similar quality wins.
                    var byTarget = context.MatchSubtitle(target);
                    byTarget = byTarget with { Score = byTarget.Score - 60 };
                    if (byTarget.CompareTo(match) > 0)
                    {
                        match = byTarget;
                        subtitleStart = groupStart + shortcut.Group.Length + 3;
                    }
                }
                var byGroup = context.MatchSubtitle(shortcut.Group);
                byGroup = byGroup with { Score = byGroup.Score - 80 };
                if (byGroup.CompareTo(match) > 0)
                {
                    match = byGroup;
                    subtitleStart = groupStart;
                }
                var across = !context.SplitsWords ? default
                    : context.MatchAcross(shortcut.Name, target is null ? shortcut.Group : $"{shortcut.Group} · {target}", match);
                if (across.CompareTo(match) > 0)
                {
                    match = across;
                    subtitleStart = groupStart;
                }
                match = context.WithAlias(key, match, out alias);
                if (alias is not null) subtitleStart = null;
                // As for tabs and favorites: loose letter-by-letter matches are noise in the mixed results.
                if (!match.Found || context.Hides(match, subtitleStart is not null)) continue;
            }

            bool localFolder = shortcut.Kind == ShortcutKind.Folder && !shortcut.IsNetwork && Path.IsPathFullyQualified(shortcut.Target);
            yield return new ProviderResult(new ResultItem
            {
                Id = key,
                Title = shortcut.Name,
                Subtitle = subtitle,
                SubtitleMatchStart = subtitleStart,
                Badge = shortcut.Badge,
                Glyph = shortcut.Kind switch
                {
                    ShortcutKind.Folder => FolderGlyph,
                    ShortcutKind.WebLink => LinkGlyph,
                    _ => FileGlyph,
                },
                IconPath = shortcut.IconPath,
                UsageKey = key,
                MatchedAlias = alias,
                AliasKey = key,
                BrowsePath = localFolder ? shortcut.Target : null,
                Actions = _ => ShortcutActions.For(shortcut),
                LaunchTarget = target ?? shortcut.File,
            }, match);
        }
    }

    internal static string Label(Shortcut shortcut) => shortcut.Kind switch
    {
        ShortcutKind.Folder => shortcut.IsNetwork ? "Network folder" : "Folder",
        ShortcutKind.WebLink => "Link",
        ShortcutKind.File => "File",
        _ => "Shortcut",
    };
}

/// <summary>What a shortcut-folder result can do. Folders open the way every folder result does (<c>folders.openIn</c>,
/// <see cref="ActionKits.OpenFolder"/>); everything else opens with its default app through ShellExecute, off the UI
/// thread. A local target also gets the usual folder or file actions; a network target only ones that don't read it.</summary>
internal static class ShortcutActions
{
    private const string OpenGlyph = "\uE8E5";
    private const string CopyGlyph = "\uE8C8";

    public static IReadOnlyList<ResultAction> For(Shortcut s)
    {
        var list = new List<ResultAction>(8);
        switch (s.Kind)
        {
            case ShortcutKind.Folder:
                list.Add(ActionKits.OpenFolder("Open", s.Target,
                    s.IsNetwork ? () => OpenInExplorer(s.Target) : () => Actions.OpenPath(s.Target)));
                if (!s.IsNetwork)
                {
                    list.AddRange(ActionKits.FolderWith(s.Target));
                    list.Add(ActionKits.ShellMenu(s.Target, "Open shell here", mainShortcuts: true));
                }
                list.Add(ActionKits.ShowInFolder(s.Target));
                list.Add(ActionKits.CopyPath(s.Target));
                list.Add(ShowShortcut(s.File));
                break;
            case ShortcutKind.LinkedFile:
                // The shortcut itself, so its arguments and working folder are kept.
                list.Add(new ResultAction("Open", OpenGlyph, () => Open(s.File)));
                if (s.IsNetwork) list.AddRange([ActionKits.ShowInFolder(s.Target) with { Shortcut = KeyChord.CtrlEnter }, ActionKits.CopyPath(s.Target)]);
                else list.AddRange(ActionKits.FileExtras(s.Target));
                list.Add(ShowShortcut(s.File));
                break;
            case ShortcutKind.WebLink:
                list.Add(new ResultAction("Open", OpenGlyph, () => Open(s.File), Detail: s.Target));
                list.Add(new ResultAction("Copy URL", CopyGlyph, () => { Actions.CopyText(s.Target); return Task.CompletedTask; },
                    Detail: s.Target, Flags: ActionFlags.NoUsage));
                list.Add(ActionKits.ShowInFolder(s.File) with { Shortcut = KeyChord.CtrlEnter });
                break;
            case ShortcutKind.File:
                list.AddRange(ActionKits.File(s.File));
                break;
            default:
                list.Add(new ResultAction("Open", OpenGlyph, () => Open(s.File)));
                list.Add(ActionKits.ShowInFolder(s.File) with { Shortcut = KeyChord.CtrlEnter });
                list.Add(ActionKits.CopyPath(s.File));
                break;
        }
        return list;
    }

    private static ResultAction ShowShortcut(string file) =>
        ActionKits.ShowInFolder(file) with { Title = "Open shortcut location", Glyph = "\uE71B", Flags = ActionFlags.NoUsage };

    /// <summary>Opens a <c>.lnk</c>, <c>.url</c> or shell item with its default handler (ShellExecute: no inherited
    /// handles), on a pool thread: the shell may take a while when the target is on a slow share.</summary>
    internal static Task Open(string file) => Task.Run(() =>
    {
        Log.Info($"open shortcut {file}");
        Process.Start(new ProcessStartInfo(file)
        {
            UseShellExecute = true,
            WorkingDirectory = Path.GetDirectoryName(file) ?? "",
        })?.Dispose();
    });

    /// <summary>A network folder in a new Explorer window. Explorer reaches the share; this thread never does, so it
    /// starts <c>explorer.exe</c> with the path rather than ShellExecute on the path itself.</summary>
    internal static void OpenInExplorer(string folder)
    {
        Log.Info($"open network folder {folder}");
        var path = PathMatch.Normalize(folder);
        // A root such as Z:\ would end the quoted argument with \" (an escaped quote).
        if (path.EndsWith('\\')) path += ".";
        Background.Run($"opening {folder}", () => Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true })?.Dispose());
    }
}
