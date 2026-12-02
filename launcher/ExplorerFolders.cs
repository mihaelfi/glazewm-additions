namespace GlazeLauncher;

internal enum FolderOpenKind { SwitchToTab, NewTab, NewWindow }

/// <param name="Host">The Explorer window to switch to or to open a tab in.</param>
/// <param name="Tab">The tab already showing the folder (<see cref="FolderOpenKind.SwitchToTab"/>).</param>
internal readonly record struct FolderOpenPlan(FolderOpenKind Kind, WmWindow? Host = null, ExplorerTab? Tab = null);

/// <summary>
/// <c>folders.openIn = tab</c> (from the older launcher): Enter on a folder switches to an Explorer tab already showing it,
/// on any workspace; otherwise it opens the folder in a new tab of an Explorer window, picked on the focused workspace
/// first, then a workspace that's shown, then any (switching to it); a new window only when no Explorer window is open
/// or the new tab didn't work. With <c>window</c> (the default) none of this runs: folders open in a new window as before.
/// <see cref="ActionKits.OpenFolder"/> reads <see cref="Shared"/> when a folder's actions are built.
/// </summary>
internal sealed class ExplorerFolders(SettingsStore settings, ExplorerTabs explorer, GlazeClient glaze, Actions actions)
{
    public static ExplorerFolders? Shared { get; set; }

    public bool OpenInTab => settings.Current.Folders.OpenIn == FolderSettings.Tab;

    /// <summary>Where a folder opens, from the tabs read just now and GlazeWM's windows.</summary>
    public static FolderOpenPlan Decide(string path, IReadOnlyList<ExplorerTab> tabs, WmSnapshot wm)
    {
        var managed = ExplorerTabs.Managed(tabs, wm);
        var here = wm.FocusedWorkspace?.Name;
        int Rank(WmWindow window) =>
            window.WorkspaceName is not { } ws ? 3
            : ws == here ? 0
            : wm.Workspaces.Any(w => w.Name == ws && w.IsDisplayed) ? 1
            : 2;

        var showing = managed.Where(m => PathMatch.Same(m.Tab.Path, path))
            .OrderBy(m => Rank(m.Host)).ThenBy(m => m.Tab.IsActive ? 0 : 1).ToList();
        if (showing.Count > 0) return new(FolderOpenKind.SwitchToTab, showing[0].Host, showing[0].Tab);

        // Only windows that are folder views (they have tabs), not Explorer's other windows such as copy progress.
        var window = managed.Select(m => m.Host).DistinctBy(host => host.Handle).OrderBy(Rank).FirstOrDefault();
        return window is null ? new(FolderOpenKind.NewWindow) : new(FolderOpenKind.NewTab, window);
    }

    /// <summary>Opens the folder in a tab (see the class); <paramref name="openWindow"/> opens it in a new window, the
    /// result's usual way.</summary>
    public async Task OpenAsync(string path, Action openWindow)
    {
        var wm = glaze.Snapshot;
        IReadOnlyList<ExplorerTab> tabs = [];
        // Read live: the user may have navigated or closed a tab since the launcher opened. No COM call without Explorer.
        if (wm.Windows.Any(ExplorerTabs.IsExplorer))
        {
            try { tabs = await explorer.ReadAsync(urgent: true); }
            catch (Exception e) { Log.Error("reading Explorer tabs", e); }
        }

        var plan = Decide(path, tabs, wm);
        switch (plan)
        {
            case { Kind: FolderOpenKind.SwitchToTab, Host: { } host, Tab: { } tab }:
                Log.Info($"folder {path} is open in Explorer on ws {host.WorkspaceName}; switching to its tab");
                await actions.FocusWindow(host);
                if (!await explorer.SelectAsync(tab)) Log.Info($"Explorer tab {tab.Path} is no longer available");
                return;
            case { Kind: FolderOpenKind.NewTab, Host: { } host }:
                await actions.FocusWindow(host);
                if (await explorer.OpenInNewTabAsync(host.Handle, path))
                {
                    Log.Info($"opened {path} in a new Explorer tab on ws {host.WorkspaceName}");
                    return;
                }
                Log.Info($"couldn't open a new Explorer tab; opening {path} in a new window");
                break;
        }
        openWindow();
    }
}
