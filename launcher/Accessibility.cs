using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace GlazeLauncher;

/// <summary>What a screen reader (Narrator, NVDA) reads for the launcher's rows and drawn text. The rows show symbols
/// (↵, ●, ws 3) that read badly aloud; these turn them into words.</summary>
internal static class Spoken
{
    private static readonly Regex PartSplit = new(@"\s{3,}", RegexOptions.Compiled);
    private static readonly Dictionary<string, string> Symbols = new(StringComparer.Ordinal)
    {
        ["↵"] = "Enter", ["→"] = "Right arrow", ["←"] = "Left arrow", ["↑"] = "Up arrow", ["↓"] = "Down arrow",
        ["⇧"] = "Shift", ["›"] = "", ["‹"] = "", ["·"] = "", ["●"] = "", ["★"] = "",
    };

    /// <summary>A key-hint text as words: <c>"↵ Open   Ctrl+K actions"</c> → <c>"Enter Open, Ctrl+K actions"</c>. Parts are
    /// separated by three or more spaces, as <see cref="KeyHints"/> draws them.</summary>
    public static string Keys(string? hints)
    {
        if (string.IsNullOrWhiteSpace(hints)) return "";
        var parts = PartSplit.Split(hints.Trim())
            .Select(part => string.Join(' ', part.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Word).Where(w => w.Length > 0)))
            .Where(part => part.Length > 0);
        return string.Join(", ", parts);
    }

    private static string Word(string word) =>
        Symbols.TryGetValue(word, out var spoken) ? spoken
        : word.Replace("↵", "Enter").Replace("⇧", "Shift").Replace("‒", " to ").Replace("–", " to ");

    /// <summary>A result row: title (or its "press Enter again" text), the alias that found it, the subtitle, the
    /// workspace badge in words and a cheat-sheet row's keys. A section header reads as "Top hit section".</summary>
    public static string Result(ResultItem item)
    {
        if (item.IsHeader) return Join($"{item.Title} section", Keys(item.Subtitle));
        return Join(item.ArmedTitle is { } armed ? Keys(armed) : item.Title,
            item.MatchedAlias is { } alias ? "alias " + alias : "",
            item.Subtitle,
            Badge(item.Badge, item.BadgeHere),
            Keys(item.Keys));
    }

    /// <summary>A badge in words: <c>"● 3 12"</c> → "open on workspace 3 12", <c>"ws 31"</c> → "workspace 31", and the
    /// current workspace's chip says so (it's only a colour on screen).</summary>
    public static string Badge(string badge, bool here = false)
    {
        var text = badge.Trim();
        if (text.Length == 0) return "";
        if (text.StartsWith('●'))
        {
            text = text.TrimStart('●').Trim();
            // "● hidden": the subtitle already says "running, window hidden".
            if (text.Length == 0 || text == "hidden") return "";
            text = "open on workspace " + text;
        }
        var words = text.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w == "ws" ? "workspace" : Word(w))
            .Where(w => w.Length > 0);
        text = string.Join(' ', words);
        return here ? text + ", this workspace" : text;
    }

    /// <summary>An action row: title, its detail, its key and whether it opens a submenu or can't run here.</summary>
    public static string Action(string title, string detail, string shortcut, bool submenu, bool inert) =>
        Join(Keys(title), detail, Keys(shortcut), submenu ? "submenu" : "", inert ? "unavailable" : "");

    /// <summary>A long check box or field text cut to its first sentence or clause, for a short accessible name (the
    /// whole text goes in the help text).</summary>
    public static string ShortName(string text)
    {
        text = text.Trim();
        int end = text.Length;
        foreach (var stop in new[] { ". ", ": ", "; ", " (" })
        {
            int at = text.IndexOf(stop, StringComparison.Ordinal);
            if (at > 0 && at < end) end = at;
        }
        return text[..end].TrimEnd('.', ',', ';', ' ');
    }

    private static string Join(params string[] parts) => string.Join(", ", parts.Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()));
}

/// <summary>Decides what to read aloud when the launcher's list changes. Keyboard focus stays in the search box, so a
/// screen reader hears nothing when ↑ ↓ move the selection or the results change; the window reads this through a
/// polite live region instead. A new list (new query, scope, level) reads its count and the selected row; a moved
/// selection reads the row; a refresh that keeps the same row reads nothing.</summary>
internal sealed class SelectionAnnouncer
{
    private string? _list;
    private string? _selected;

    /// <param name="list">What's shown: the mode, scope, query and level, so a change starts a new list.</param>
    /// <param name="selectedKey">The selected row's identity (a result's id), or null when nothing is selected.</param>
    /// <param name="selectedName">What the selected row reads as (<see cref="Spoken"/>).</param>
    /// <param name="count">Rows in the list, headers left out.</param>
    /// <param name="noun">"result" or "action": "3 results".</param>
    /// <param name="empty">What an empty list reads as (the footer: "No matches").</param>
    public string? Next(string list, string? selectedKey, string selectedName, int count, string noun, string empty)
    {
        bool newList = list != _list;
        if (!newList && selectedKey == _selected) return null;
        _list = list;
        _selected = selectedKey;
        if (selectedKey is null) return newList ? empty : null;
        if (!newList) return selectedName;
        return $"{count} {noun}{(count == 1 ? "" : "s")}. {selectedName}";
    }

    public void Reset() => _list = _selected = null;
}

/// <summary>Gives the settings window's fields and check boxes accessible names from the text next to them, and turns
/// its status lines into live regions, so a screen reader reads "Width, edit, 720" instead of "edit". Runs once over the
/// window's content; a control with its own <c>AutomationProperties.Name</c> is left alone, so new controls are named
/// without extra markup.</summary>
internal static class AccessibleNames
{
    /// <summary>TextBlocks whose x:Name ends with one of these report what happened (saved, refused, problems).</summary>
    private static readonly string[] StatusSuffixes = ["Status", "Message", "Usage"];

    /// <summary>Names everything under <paramref name="root"/>; returns what undoes the status-line watches (call it when
    /// the window closes: a property-change watch otherwise keeps the window alive).</summary>
    public static Action Apply(DependencyObject root)
    {
        var watches = new List<Action>();
        foreach (var element in Descendants(root))
        {
            switch (element)
            {
                case TextBox box when string.IsNullOrEmpty(AutomationProperties.GetName(box)):
                    if (LabelFor(box) is { Length: > 0 } label)
                    {
                        AutomationProperties.SetName(box, ShortLabel(label));
                        if (string.IsNullOrEmpty(AutomationProperties.GetHelpText(box)) && label.Length > ShortLabel(label).Length)
                            AutomationProperties.SetHelpText(box, label);
                    }
                    break;
                case CheckBox check when string.IsNullOrEmpty(AutomationProperties.GetName(check)) && check.Content is TextBlock text:
                    AutomationProperties.SetName(check, Spoken.ShortName(text.Text));
                    if (text.Text.Length > AutomationProperties.GetName(check).Length) AutomationProperties.SetHelpText(check, text.Text);
                    break;
                // A row built in code (a provider, plugin or drive): its first line is the name, the others the help.
                case CheckBox check when string.IsNullOrEmpty(AutomationProperties.GetName(check)) && check.Content is Panel lines
                                         && lines.Children.OfType<TextBlock>().ToList() is [var first, .. var rest]:
                    AutomationProperties.SetName(check, first.Text);
                    if (rest.Count > 0) AutomationProperties.SetHelpText(check, string.Join(". ", rest.Select(t => t.Text)));
                    break;
                case TextBlock status when IsStatus(status):
                    watches.Add(MakeLive(status));
                    break;
            }
        }
        return () => watches.ForEach(stop => stop());
    }

    /// <summary>A label in the settings window is short or is the first clause of a longer note: "Width, in pixels at
    /// 100 % scaling (560–1200; 720 by default)" names the field "Width".</summary>
    internal static string ShortLabel(string label)
    {
        var name = Spoken.ShortName(label);
        int comma = name.IndexOf(", ", StringComparison.Ordinal);
        return comma > 0 ? name[..comma] : name;
    }

    /// <summary>The text that labels a field: the TextBlock in the next column of the same grid row, a ToolTip string, or
    /// the TextBlock right above it in its panel (not an empty-list note, whose name ends with "Empty").</summary>
    internal static string? LabelFor(TextBox box)
    {
        if (box.Parent is Grid grid)
        {
            int row = Grid.GetRow(box), column = Grid.GetColumn(box);
            var beside = grid.Children.OfType<TextBlock>().FirstOrDefault(t => Grid.GetRow(t) == row && Grid.GetColumn(t) == column + 1);
            if (beside is { Text.Length: > 0 }) return beside.Text;
        }
        if (box.ToolTip is string { Length: > 0 } tip) return tip;
        if (box.Parent is Panel panel)
        {
            // A field inside a DockPanel with buttons: the label is above the DockPanel.
            var (container, index) = panel is DockPanel && panel.Parent is Panel outer
                ? (outer, outer.Children.IndexOf(panel)) : (panel, panel.Children.IndexOf(box));
            if (index > 0 && container.Children[index - 1] is TextBlock { Text.Length: > 0 } above
                && !above.Name.EndsWith("Empty", StringComparison.Ordinal)) return above.Text;
        }
        return null;
    }

    private static bool IsStatus(TextBlock text) =>
        text.Name.Length > 0 && StatusSuffixes.Any(s => text.Name.EndsWith(s, StringComparison.Ordinal));

    private static readonly DependencyPropertyDescriptor TextChange =
        DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));

    /// <summary>A status line is read when it changes (WPF raises live-region events only when asked). Returns what stops
    /// the watch.</summary>
    internal static Action MakeLive(TextBlock text)
    {
        AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Polite);
        EventHandler changed = (_, _) => RaiseLiveRegion(text, text.Text);
        TextChange.AddValueChanged(text, changed);
        return () => TextChange.RemoveValueChanged(text, changed);
    }

    /// <summary>Reads <paramref name="text"/> through <paramref name="region"/>, a polite live region, when a screen reader
    /// listens (no work otherwise).</summary>
    internal static void RaiseLiveRegion(UIElement region, string text)
    {
        if (text.Length == 0 || !AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged)) return;
        (UIElementAutomationPeer.FromElement(region) ?? UIElementAutomationPeer.CreatePeerForElement(region))
            ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>The logical tree, so collapsed pages (not yet in the visual tree) are named too.</summary>
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var stack = new Stack<DependencyObject>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            yield return node;
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) stack.Push(child);
        }
    }
}

/// <summary>Drawn text (<see cref="KeyHints"/>, <see cref="TrackedText"/>) as plain text in the UI Automation tree, with
/// keys spelt out.</summary>
internal sealed class DrawnTextAutomationPeer(FrameworkElement owner, Func<string> text) : FrameworkElementAutomationPeer(owner)
{
    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Text;
    protected override string GetClassNameCore() => Owner.GetType().Name;
    protected override string GetNameCore()
    {
        var name = base.GetNameCore();
        return string.IsNullOrEmpty(name) ? text() : name;
    }
    protected override bool IsContentElementCore() => !string.IsNullOrEmpty(text());
    protected override bool IsControlElementCore() => !string.IsNullOrEmpty(text());
}
