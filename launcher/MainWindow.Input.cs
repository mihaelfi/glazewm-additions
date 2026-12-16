using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GlazeLauncher;

/// <summary>The launcher window: key handling and moving the selection.</summary>
public partial class MainWindow
{
    // ---- input -----------------------------------------------------------------

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (HandleKey(e.Key, Keyboard.Modifiers)) e.Handled = true;
    }

    /// <summary>Launcher keys; returns false for keys the search box should get.</summary>
    private bool HandleKey(Key key, ModifierKeys mods)
    {
        bool shift = mods.HasFlag(ModifierKeys.Shift);
        bool ctrl = mods.HasFlag(ModifierKeys.Control);

        // The large image view takes every key while it's open (Esc closes it, back to the same row).
        if (ImageViewOpen)
        {
            ImageViewKey(key, mods);
            return true;
        }

        // A pending confirmation only survives a second Enter.
        if ((_armed is not null || _confirm.Armed is not null) && key is not (Key.Enter or Key.LeftShift or Key.RightShift))
        {
            if (_armed is not null) _armed.IsArmed = false;
            _armed = null;
            _confirm.Cancel();
            UpdateFooter();
            if (key == Key.Escape) return true;
        }

        // What the key does comes from the one key table (LauncherKeys), which the Keys list and the footer also read.
        var state = new KeyState(InActionMode, Browsing, QueryBox.Text.Length == 0,
            QueryBox.SelectionLength == 0 && QueryBox.CaretIndex == QueryBox.Text.Length, _scope != SearchScope.All,
            _settings?.Current.Navigation.EmacsKeys ?? true, ImageRowSelected);
        if (InHelp) return HandleHelpKey(key, mods, state);
        switch (LauncherKeys.Match(key, mods, state))
        {
            case KeyCommand.Escape:
                if (InActionMode) Back();
                else if (Browsing) CloseBrowse(restore: true);
                else HideLauncher(restoreFocus: true, "Esc");
                return true;
            case KeyCommand.Settings:
                SettingsRequested?.Invoke();
                return true;
            case KeyCommand.Help:
                ToggleHelp();
                return true;
            case KeyCommand.BrowseSort or KeyCommand.BrowseSortReverse:
                if (shift) _browser.ReverseSort();
                else _browser.NextSort();
                Refresh(keepSelection: true);
                return true;
            case KeyCommand.BrowseUp:
                BrowseUp();
                return true;
            case KeyCommand.BrowseWiden:
                WidenBrowse();
                return true;
            case KeyCommand.SelectNext: Move(1, wrap: true); return true;
            case KeyCommand.SelectPrevious: Move(-1, wrap: true); return true;
            case KeyCommand.NextScope or KeyCommand.PreviousScope:
                if (!InActionMode && !Browsing) CycleScope(shift ? -1 : 1);
                return true;
            case KeyCommand.BackToAll:
                SetScope(SearchScope.All);
                return true;
            case KeyCommand.PageDown: Move(8); return true;
            case KeyCommand.PageUp: Move(-8); return true;
            case KeyCommand.Enter:
                HandleEnter(mods);
                return true;
            case KeyCommand.Actions:
                OpenActions();
                return true;
            case KeyCommand.Right:
                if (!InActionMode)
                {
                    // Folders open inside the launcher (Ctrl+K still lists their actions); everything else lists actions.
                    if (Results.SelectedItem is ResultItem { BrowsePath: { } folder }) OpenFolder(folder);
                    else if (Results.SelectedItem is ResultItem { CompletePath: { } complete }) CompletePath(complete);
                    else if (Results.SelectedItem is ResultItem { ScopeLink: { } link }) SetScope(link);
                    else if (Results.SelectedItem is ResultItem { LooseSuggestion: true }) ApplyLoose();
                    else if (Results.SelectedItem is ResultItem { FeatureOffer: { } feature }) ShowOfferInHelp(feature);
                    else OpenActions();
                }
                else if (ActionList.SelectedItem is ActionRow { Action.IsSubmenu: true } row) OpenSubmenu(row.Action);
                else return false;
                return true;
            case KeyCommand.ActionsBack:
                Back();
                return true;
            case KeyCommand.RunRow:
                RunNumberedRow(KeyChord.From(key, mods).Key - Key.D0, shift);
                return true;
            case KeyCommand.ViewImage:
                if (Results.SelectedItem is ResultItem { ContentPreview: { } image }) OpenImageView(image);
                return true;
        }

        // Ctrl+C with text selected in the search box copies that text, as in any text box; without, the result's copy.
        if (key == Key.C && (mods & ~ModifierKeys.Alt) == ModifierKeys.Control && QueryBox.SelectionLength > 0) return false;
        return ctrl && TryShortcut(key, mods);
    }

    /// <summary>F1 or Ctrl+K was used (or the home screen's tip was hidden): the tip has done its job, so
    /// <c>home.keysTip</c> turns off. Saves only when it was on.</summary>
    internal void KeysTipUsed()
    {
        if (_settings is not { Current.Home.KeysTip: true } settings) return;
        if (settings.Update(s => s.Home.KeysTip = false)) Log.Info("home: the keys tip was used; hiding it");
    }

    /// <summary>Ctrl+1‒9 and Ctrl+0 in the action list: run (or open, or arm) the row with that number, as Enter would.</summary>
    private void RunNumberedRow(int number, bool shift)
    {
        int index = number == 0 ? 9 : number - 1;
        if (_actionItem is not { } owner || index >= ActionList.Items.Count || ActionList.Items[index] is not ActionRow row) return;
        ActionList.SelectedIndex = index;
        ActionList.ScrollIntoView(row);
        UpdateFooter();
        var action = shift && row.Action.Shifted is { } shifted ? shifted : row.Action;
        _ = Execute(owner, action, row);
    }

    /// <summary>Moves the selection. With <paramref name="wrap"/> (↑ ↓ Tab), stepping past either end goes to the other
    /// end; Page Up / Page Down stop at the ends.</summary>
    private void Move(int delta, bool wrap = false)
    {
        var list = InActionMode ? ActionList : Results;
        int count = list.Items.Count;
        if (count == 0) return;
        int next = list.SelectedIndex + delta;
        next = wrap ? ((next % count) + count) % count : Math.Clamp(next, 0, count - 1);
        // Section headers can't be selected: keep going the same way (or back, at a clamped end).
        int step = delta >= 0 ? 1 : -1;
        for (int tries = 0; tries < count && IsHeaderRow(list, next); tries++)
        {
            int candidate = next + step;
            if (wrap) next = ((candidate % count) + count) % count;
            else if (candidate < 0 || candidate >= count) { step = -step; next += step; }
            else next = candidate;
        }
        if (IsHeaderRow(list, next)) return;
        var from = list.ItemContainerGenerator.ContainerFromIndex(list.SelectedIndex) as ListBoxItem;
        list.SelectedIndex = next;
        if (list == Results) _selection.UserMoved();
        // At the top, show the first section's header too.
        if (list == Results && next == 1 && IsHeaderRow(list, 0)) list.ScrollIntoView(list.Items[0]);
        list.ScrollIntoView(list.SelectedItem);
        UpdateFooter();
        AnimateSelection(list, from, next);
    }

    private static bool IsHeaderRow(ListBox list, int index) =>
        index >= 0 && index < list.Items.Count && list.Items[index] is ResultItem { IsHeader: true };
}

/// <summary>The Emacs-style selection keys (<c>navigation.emacsKeys</c>): Ctrl+J and Ctrl+N down, Ctrl+P and Ctrl+U up. Ctrl alone,
/// so Ctrl+Shift+N and the like stay free; Ctrl+K keeps opening the action list.</summary>
internal static class NavigationKeys
{
    /// <summary>+1 (down), -1 (up), or null when the chord isn't one of them or the keys are off.</summary>
    public static int? Step(Key key, ModifierKeys modifiers, bool enabled)
    {
        var state = new KeyState(false, false, false, false, false, enabled);
        if (LauncherKeys.EmacsDown.Bindings.Any(b => b.Matches(key, modifiers, state))) return 1;
        if (LauncherKeys.EmacsUp.Bindings.Any(b => b.Matches(key, modifiers, state))) return -1;
        return null;
    }
}
