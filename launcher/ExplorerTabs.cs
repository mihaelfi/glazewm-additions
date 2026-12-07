using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace GlazeLauncher;

/// <param name="Handle">The Explorer window; the tabs of one window share it.</param>
/// <param name="TabHandle">The tab's own window (<c>ShellTabWindowClass</c>), which tells tabs with the same name apart; 0
/// when unknown.</param>
/// <param name="Path">The folder shown: <c>C:\Users\me\Downloads</c>, <c>\\server\share</c> or <c>::{CLSID}</c> (This PC).</param>
/// <param name="Name">Explorer's name for the folder (also the tab's name unless Explorer shows full paths).</param>
internal sealed record ExplorerTab(long Handle, long TabHandle, string Path, string Name, bool IsActive)
{
    /// <summary>A network folder: never asked about through the shell from the launcher (an unreachable server stalls it).</summary>
    public bool IsNetwork => Path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>A shell location without a file system path (This PC, Control Panel, …).</summary>
    public bool IsShellOnly => Path.StartsWith("::", StringComparison.Ordinal);
}

/// <summary>
/// File Explorer's windows and tabs (from the older launcher). Shell.Application lists every tab with its folder, each
/// tab's own window tells which one is active, and UI Automation selects a tab or opens a new one (the tab strip's Add New
/// Tab button, then <c>Navigate2</c>; no simulated keys). Everything runs on the shared shell STA worker, never on the UI
/// thread.
/// </summary>
internal sealed class ExplorerTabs(StaWorker worker)
{
    public const string ProcessName = "explorer";

    private static readonly Guid SidTopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    private static readonly Guid IidShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    private static readonly TimeSpan SwitchTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan NewTabTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Every open Explorer tab. <paramref name="urgent"/>: the user is waiting (Enter), so it runs ahead of
    /// queued icon loads.</summary>
    public Task<List<ExplorerTab>> ReadAsync(bool urgent = false) => worker.Invoke(Read, urgent);

    /// <summary>Makes the tab the active one in its window; false when it's gone.</summary>
    public Task<bool> SelectAsync(ExplorerTab tab) => worker.Invoke(() => Select(tab), urgent: true);

    /// <summary>Opens a folder in a new tab of an Explorer window; false when that isn't possible (no tabs, or it didn't
    /// work in time).</summary>
    public Task<bool> OpenInNewTabAsync(long windowHandle, string path) => worker.Invoke(() => OpenInNewTab(windowHandle, path), urgent: true);

    /// <summary>A GlazeWM-managed Explorer window (the ones whose tabs are listed and reused).</summary>
    public static bool IsExplorer(WmWindow window) =>
        window.Handle != 0 && string.Equals(window.ProcessName, ProcessName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The folder of an Explorer window's active tab and the items selected in it (at most <paramref name="cap"/>);
    /// null when it isn't an Explorer folder window. Urgent: the launcher has just opened over it.</summary>
    public Task<ExplorerContext?> ReadFrontAsync(long windowHandle, int cap = FrontWindowSource.SelectionCap) =>
        worker.Invoke(() => ReadFront(windowHandle, cap), urgent: true);

    /// <summary>The tabs whose window GlazeWM manages, with that window, in the tabs' order.</summary>
    public static List<(ExplorerTab Tab, WmWindow Host)> Managed(IReadOnlyList<ExplorerTab> tabs, WmSnapshot wm)
    {
        var hosts = new Dictionary<long, WmWindow>();
        foreach (var window in wm.Windows)
            if (IsExplorer(window)) hosts.TryAdd(window.Handle, window);
        var list = new List<(ExplorerTab, WmWindow)>(tabs.Count);
        foreach (var tab in tabs)
            if (hosts.TryGetValue(tab.Handle, out var host)) list.Add((tab, host));
        return list;
    }

    /// <summary>A tab strip entry is this tab when its name is the tab's folder name, or its full path (Explorer's "Display
    /// the full path in the title bar").</summary>
    internal static bool TabNameMatches(string? automationName, ExplorerTab tab) =>
        !string.IsNullOrEmpty(automationName)
        && (PathMatch.Same(automationName, tab.Path) || string.Equals(automationName, tab.Name, StringComparison.OrdinalIgnoreCase));

    // ---- on the STA worker ----------------------------------------------------------------

    private static List<ExplorerTab> Read()
    {
        var tabs = new List<ExplorerTab>();
        ForEachShellWindow((window, handle, tabHandle) =>
        {
            string path = FolderPath(window);
            string name = window.LocationName;
            if (!string.IsNullOrEmpty(path))
                tabs.Add(new ExplorerTab(handle, tabHandle, path, name ?? "", tabHandle != 0 && tabHandle == ActiveTabHandle(handle)));
            return false;
        });
        return tabs;
    }

    private static ExplorerContext? ReadFront(long windowHandle, int cap)
    {
        ExplorerContext? found = null;
        long active = ActiveTabHandle(windowHandle);
        ForEachShellWindow((window, handle, tabHandle) =>
        {
            // The window's active tab (each tab is its own shell window); without tabs there is just the one.
            if (handle != windowHandle || (active != 0 && tabHandle != 0 && tabHandle != active)) return false;
            string path = FolderPath(window);
            if (string.IsNullOrEmpty(path)) return false;
            var selected = Selection(window, cap, out int total);
            found = new ExplorerContext(path, (string?)window.LocationName ?? "", selected, total);
            return true;
        });
        return found;
    }

    /// <summary><c>window.Document.SelectedItems()</c>: each item's path and whether it's a real folder (a .zip is a
    /// "folder" to the shell). Disk checks only for local paths: a network one could stall on an unreachable server.</summary>
    private static List<ExplorerItem> Selection(dynamic window, int cap, out int total)
    {
        var list = new List<ExplorerItem>();
        total = 0;
        object? document = null, items = null;
        try
        {
            document = window.Document;
            items = ((dynamic)document!).SelectedItems();
            if (items is null) return list;
            total = (int)((dynamic)items).Count;
            for (int i = 0; i < total && list.Count < cap; i++)
            {
                object? item = null;
                try
                {
                    item = ((dynamic)items).Item(i);
                    if (item is null) continue;
                    string path = ((dynamic)item).Path ?? "";
                    bool shellFolder = ((dynamic)item).IsFolder;
                    if (path.Length == 0) continue;
                    bool folder = shellFolder && (path.StartsWith(@"\\", StringComparison.Ordinal) || !Path.IsPathFullyQualified(path)
                        || Directory.Exists(path));
                    list.Add(new ExplorerItem(path, folder));
                }
                finally { Release(item); }
            }
        }
        catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
        {
            // No folder view (still loading), or closing.
        }
        finally
        {
            Release(items);
            Release(document);
        }
        return list;
    }

    /// <summary><c>window.Document.Folder.Self.Path</c>, releasing each object on the way: they live in Explorer, which
    /// keeps them until they're released (the finalizer would only do that at some later collection).</summary>
    private static string FolderPath(dynamic window)
    {
        object? document = null, folder = null, self = null;
        try
        {
            document = window.Document;
            folder = ((dynamic)document!).Folder;
            self = ((dynamic)folder!).Self;
            return ((dynamic)self!).Path ?? "";
        }
        finally
        {
            Release(self);
            Release(folder);
            Release(document);
        }
    }

    private static void Release(object? com)
    {
        if (com is not null && Marshal.IsComObject(com)) Marshal.ReleaseComObject(com);
    }

    /// <summary>The window's active tab: its topmost <c>ShellTabWindowClass</c> child; 0 if none.</summary>
    private static long ActiveTabHandle(long windowHandle) =>
        Native.FindWindowEx(new IntPtr(windowHandle), IntPtr.Zero, "ShellTabWindowClass", null).ToInt64();

    /// <summary>Selects the tab by its UI Automation name and confirms it by the tab's own window, so tabs with the same
    /// name are told apart.</summary>
    private static bool Select(ExplorerTab tab)
    {
        if (tab.TabHandle != 0 && ActiveTabHandle(tab.Handle) == tab.TabHandle) return true;
        if (!Native.IsWindow(new IntPtr(tab.Handle))) return false;

        try
        {
            var items = AutomationElement.FromHandle(new IntPtr(tab.Handle))
                .FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TabItem));
            // Explorer without tabs (older Windows 11): one folder per window, already shown.
            if (items.Count == 0) return true;

            bool selectedAny = false;
            foreach (AutomationElement item in items)
            {
                if (!TabNameMatches(item.Current.Name, tab)) continue;
                if (item.TryGetCurrentPattern(SelectionItemPattern.Pattern, out var pattern))
                {
                    ((SelectionItemPattern)pattern).Select();
                    selectedAny = true;
                }
                if (tab.TabHandle == 0 || WaitFor(() => ActiveTabHandle(tab.Handle) == tab.TabHandle, SwitchTimeout)) return true;
            }
            // The same name, but not confirmed (the tab's window changed): close enough.
            return selectedAny;
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or ArgumentException or COMException or TimeoutException)
        {
            Log.Info($"selecting Explorer tab {tab.Path} failed: {e.Message}");
            return false;
        }
    }

    private static bool OpenInNewTab(long windowHandle, string path)
    {
        try
        {
            if (!Native.IsWindow(new IntPtr(windowHandle))) return false;
            var before = ActiveTabHandle(windowHandle);
            var addButton = AutomationElement.FromHandle(new IntPtr(windowHandle))
                .FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, "AddButton"));
            if (addButton?.TryGetCurrentPattern(InvokePattern.Pattern, out var invoke) != true) return false;

            ((InvokePattern)invoke).Invoke();
            long newTab = 0;
            if (!WaitFor(() => (newTab = ActiveTabHandle(windowHandle)) != before && newTab != 0, NewTabTimeout))
            {
                Log.Info("Explorer didn't open a new tab in time");
                return false;
            }

            // The new tab's Shell.Application entry can take a moment to appear.
            bool navigated = false;
            WaitFor(() => ForEachShellWindow((window, handle, tabHandle) =>
            {
                if (handle != windowHandle || tabHandle != newTab) return false;
                window.Navigate2(path);
                navigated = true;
                return true;
            }), NewTabTimeout);
            return navigated;
        }
        catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or ArgumentException or COMException or TimeoutException)
        {
            Log.Info($"opening {path} in a new Explorer tab failed: {e.Message}");
            return false;
        }
    }

    /// <summary>Calls <paramref name="visit"/> for each Explorer tab until it returns true; returns whether it did.</summary>
    private static bool ForEachShellWindow(Func<dynamic, long, long, bool> visit)
    {
        var shellType = Type.GetTypeFromProgID("Shell.Application");
        if (shellType is null) return false;

        dynamic? shell = null;
        try
        {
            shell = Activator.CreateInstance(shellType);
            foreach (dynamic window in shell!.Windows())
            {
                try
                {
                    object shellWindow = window;
                    long handle = Convert.ToInt64((object)window.HWND);
                    if (visit(window, handle, TabHandleOf(shellWindow))) return true;
                }
                catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException or InvalidCastException)
                {
                    // Not a folder view, or closing.
                }
                finally
                {
                    Marshal.FinalReleaseComObject(window);
                }
            }
        }
        catch (COMException e)
        {
            Log.Info($"reading Explorer windows failed: {e.Message}");
        }
        finally
        {
            if (shell is not null) Marshal.FinalReleaseComObject(shell);
        }
        return false;
    }

    /// <summary>The tab's own window: IServiceProvider → IShellBrowser → IOleWindow.GetWindow; 0 if unknown.</summary>
    private static long TabHandleOf(object shellWindow)
    {
        if (shellWindow is not IServiceProvider provider) return 0;
        var sid = SidTopLevelBrowser;
        var iid = IidShellBrowser;
        if (provider.QueryService(ref sid, ref iid, out var browser) != 0 || browser == IntPtr.Zero) return 0;

        try
        {
            var window = (IOleWindow)Marshal.GetObjectForIUnknown(browser);
            try { return window.GetWindow(out var handle) == 0 ? handle.ToInt64() : 0; }
            finally { Marshal.ReleaseComObject(window); }
        }
        finally { Marshal.Release(browser); }
    }

    private static bool WaitFor(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            if (condition()) return true;
            if (stopwatch.Elapsed > timeout) return false;
            Thread.Sleep(30);
        }
    }

    [ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IServiceProvider
    {
        [PreserveSig] int QueryService(ref Guid service, ref Guid riid, out IntPtr ppv);
    }

    [ComImport, Guid("00000114-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOleWindow
    {
        [PreserveSig] int GetWindow(out IntPtr hwnd);
        [PreserveSig] int ContextSensitiveHelp(bool enterMode);
    }
}

/// <summary>Compares file system and shell paths the way Explorer reports them.</summary>
internal static class PathMatch
{
    public static bool Same(string? a, string? b) =>
        a is not null && b is not null && string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    internal static string Normalize(string path)
    {
        var text = path.Trim().Replace('/', '\\');
        if (text.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && Uri.TryCreate(text, UriKind.Absolute, out var uri))
            text = uri.LocalPath;
        // Keep "C:\" a root, but "C:\Users\" → "C:\Users".
        return text.Length > 3 ? text.TrimEnd('\\') : text;
    }
}
