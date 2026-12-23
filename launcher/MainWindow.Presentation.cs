using System.Windows.Input;
using System.Windows.Threading;

namespace GlazeLauncher;

internal static class PresentCaptions
{
    // Only identifiers select captions. Never forward titles, commands, plugin messages or typed input.
    internal static string Action(ResultItem owner, ResultAction action)
    {
        var target = action.CreditTo ?? owner;
        return action.Id switch
        {
            "project.saveChecked" => "Save checked items",
            "project.toggle" => "Toggle checked item",
            "project.member" => "Open project member",
            "project.openMissing" => "Open missing project items",
            "project.rename" or "project.renameNamed" => "Rename project",
            "project.save" or "project.saveNamed" => "Save project",
            "project.delete" => "Delete project",
            "clipboard.copy" => "Copy clipboard item",
            "clipboard.copyPlain" => "Copy plain text",
            "clipboard.paste" => "Paste clipboard item",
            "clipboard.pastePlain" => "Paste plain text",
            "clipboard.copySelection" => "Copy selection",
            "clipboard.pasteSelection" => "Paste selection",
            "clipboard.viewImage" => "View image",
            "clipboard.delete" => "Remove clipboard item",
            "clipboard.keep" => "Keep clipboard item",
            "clipboard.unkeep" => "Unpin clipboard item",
            "recent.item" when target.UsageKey.StartsWith("plugin:browser:tabs:", StringComparison.Ordinal) => "Return to last tab",
            "recent.item" => "Return to recent item",
            "recent.remove" => "Remove from Recent",
            "review.checkout.window" => "Focus local checkout",
            "review.checkout" when action.IsSubmenu => "Choose a local checkout",
            "review.checkout" => "Open local checkout",
            "path.copy" => "Copy path",
            "path.copyName" => "Copy name",
            "app.location" or "path.location" or "window.location" or "process.location" => "Open file location",
            "process.end" or "process.endAll" or "process.endTree" or "process.endInstance" => "End process",
            "process.restartShell" => "Restart Explorer",
            "process.copyPid" => "Copy process ID",
            "process.copyPath" => "Copy executable path",
            "command.copy" => "Copy command",
            "tab.copyUrl" or "url.copy" => "Copy link",
            "tab.switch" => "Switch tab",
            "tab.bringHere" => "Bring tab here",
            "tab.moveTo" or "tab.moveToTarget" or "tab.moveToTarget.stay" => "Move tab to workspace",
            "window.copyTitle" => "Copy window title",
            "window.copyExe" => "Copy executable path",
            "window.focus" or "app.focus" => "Focus window",
            "window.close" => "Close window",
            "window.endTask" => "End task",
            "window.minimize" => "Minimize window",
            "window.fullscreen" => "Toggle fullscreen",
            "window.float" => "Toggle floating",
            "window.onTop" => "Toggle always on top",
            "window.monitor" or "window.monitor.slot" or "window.monitor.slot.stay" => "Move window to screen",
            "window.moveTo" or "window.moveToTarget" or "window.moveToTarget.stay" or "app.moveTo" => "Move window to workspace",
            "workspace.slot" or "open.onTarget" => "Use target workspace",
            "workspace.slot.stay" or "open.onTarget.stay" => "Use target workspace and stay here",
            "plugin.switchTab" => "Switch tab",
            "favorite.newTab" => "Open new tab",
            "favorite.open" => "Open favorite",
            "explorer.duplicate" => "Duplicate folder tab",
            "explorer.searchIn" => "Search this folder",
            "explorer.copySelected" => "Copy selected paths",
            "window.free" => "Move whole window to a free workspace",
            "window.free.stay" => "Move whole window and stay here",
            "workspace.free" => "Go to a free workspace",
            "app.free" => "Open on a free workspace",
            "app.free.stay" => "Open on a free workspace and stay here",
            "app.open" => "Open application",
            "app.newWindow" or "favorite.newWindow" or "folder.newWindow" => "Open new window",
            "app.runAsAdmin" or "file.runAsAdmin" or "window.runAsAdmin" => "Run as administrator",
            "file.open" => "Open file",
            "folder.open" => "Open folder",
            "file.openWith" or "folder.openWith" => "Choose an application",
            "shell.open" => "Open terminal",
            "shell.admin" => "Open administrator terminal",
            "present.configure" => "Open Present mode settings",
            "setting.open" => Setting(target.Id),
            "home.pin" => "Pin to Home",
            "home.unpin" => "Unpin from Home",
            _ when action.IsSubmenu => "Open submenu",
            _ when action.Flags.HasFlag(ActionFlags.WaitForReply) => "Run plugin action",
            _ when target.UsageKey.StartsWith("tab:") => "Switch tab",
            _ when target.UsageKey.StartsWith("cmd:project:") => "Run project action",
            _ when target.UsageKey.StartsWith("cmd:") => "Run command",
            _ => "Run selected action",
        };
    }

    internal static string Setting(string id) => id.Replace("setting:", "") switch
    {
        var s when s.StartsWith("Preview") => "Open preview settings",
        var s when s.StartsWith("Present") => "Open Present mode settings",
        var s when s.StartsWith("Clipboard") => "Open clipboard settings",
        _ => "Open launcher settings",
    };

    internal static string? NumberHint(ModifierKeys held, bool enabled, int numbered) =>
        held == ModifierKeys.Control && enabled && numbered > 0 ? "Press a number to run that result" : null;

    internal static Chord ChordFor(Key key, ModifierKeys mods) => new(
        (mods.HasFlag(ModifierKeys.Control) ? KeyMods.Ctrl : 0) |
        (mods.HasFlag(ModifierKeys.Shift) ? KeyMods.Shift : 0) |
        (mods.HasFlag(ModifierKeys.Alt) ? KeyMods.Alt : 0) |
        (mods.HasFlag(ModifierKeys.Windows) ? KeyMods.Win : 0), KeyInterop.VirtualKeyFromKey(key));
}

public partial class MainWindow
{
    internal PresentMode? Presenter { get; set; }
    private Chord? _trigger;
    private bool _explained;
    private bool PrivateView => Presenter?.PrivateView == true;

    private DispatcherTimer? _numberCaption;
    private long _numberCaptionVersion;

    // Numbers appear immediately. Only a deliberate hold gets a card, once per press.
    private void ScheduleNumberCaption()
    {
        if (Presenter is not { Active: true } presenter || !ResultNumbersOn || Keyboard.Modifiers != ModifierKeys.Control) return;
        _numberCaptionVersion = presenter.CaptionVersion;
        if (_numberCaption is null)
        {
            _numberCaption = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(350) };
            _numberCaption.Tick += (_, _) =>
            {
                _numberCaption.Stop();
                if (IsVisible && IsActive && Presenter is { Active: true } current && current.CaptionVersion == _numberCaptionVersion
                    && PresentCaptions.NumberHint(Keyboard.Modifiers, ResultNumbersOn, _numbered.Count) is { } title)
                    current.Accepted(title, default, hint: "Ctrl");
            };
        }
        _numberCaption.Start();
    }

    private long Explain(string title, KeyChord? equivalent = null, string? prefix = null, bool waiting = false)
    {
        if (Presenter is not { Active: true } presenter || _explained && _trigger != null) return 0;
        if (_trigger is null && !presenter.Teaching && prefix is null) return 0;
        _explained = true;
        var keys = _trigger ?? (equivalent is { } k ? PresentCaptions.ChordFor(k.Key, k.Modifiers) : default);
        return presenter.Accepted(title, keys, _trigger is null ? prefix : null, waiting);
    }

    private bool HandleKey(Key key, ModifierKeys mods)
    {
        if (Presenter is not { Active: true }) return HandleKeyCore(key, mods);
        _trigger = PresentCaptions.ChordFor(key, mods);
        _explained = false;
        try { return HandleKeyCore(key, mods); }
        finally { _trigger = null; _explained = false; }
    }
}
