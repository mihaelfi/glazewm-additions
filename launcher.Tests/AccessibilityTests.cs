using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace GlazeLauncher.Tests;

/// <summary>What screen readers get from the launcher (Accessibility.cs): rows and key hints in words, announcements
/// that don't repeat, and settings fields named from the text beside them.</summary>
public sealed class AccessibilityTests
{
    private static ResultItem Row(string title, string subtitle = "", string badge = "", bool here = false, string keys = "") => new()
    {
        Id = title, Title = title, Subtitle = subtitle, Badge = badge, BadgeHere = here, Keys = keys, UsageKey = title,
        Actions = _ => [],
    };

    private static void OnSta(Action work)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { work(); } catch (Exception e) { error = e; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException("STA work failed", error);
    }

    [Theory]
    [InlineData("↵ Open   Ctrl+K actions   Ctrl+Tab scope", "Enter Open, Ctrl+K actions, Ctrl+Tab scope")]
    [InlineData("→ browse", "Right arrow browse")]
    [InlineData("Ctrl+1‒9 move to workspace", "Ctrl+1 to 9 move to workspace")]
    [InlineData("Hint  ›", "Hint")]
    [InlineData("Ctrl+↵ Open new window", "Ctrl+Enter Open new window")]
    [InlineData("", "")]
    public void Key_hints_read_as_words(string hints, string spoken) => Assert.Equal(spoken, Spoken.Keys(hints));

    [Theory]
    [InlineData("● 3 12", false, "open on workspace 3 12")]
    [InlineData("● hidden", false, "")]
    [InlineData("ws 31", true, "workspace 31, this workspace")]
    [InlineData("★ open · ws 4", false, "open workspace 4")]
    [InlineData("Pinned", false, "Pinned")]
    public void Badges_read_as_words(string badge, bool here, string spoken) => Assert.Equal(spoken, Spoken.Badge(badge, here));

    [Fact]
    public void A_result_reads_its_title_subtitle_badge_and_keys()
    {
        Assert.Equal("Notepad, Application · 2 open, open on workspace 3", Spoken.Result(Row("Notepad", "Application · 2 open", "● 3")));
        Assert.Equal("Focus left, Alt+H, Alt+Left", Spoken.Result(Row("Focus left", keys: "Alt+H   Alt+Left")));
        Assert.Equal("Top hit section, . apps", Spoken.Result(ResultItem.Header("Top hit", ". apps")));

        var armed = Row("Shut down");
        armed.ArmedTitle = "Press ↵ again to shut down";
        Assert.Equal("Press Enter again to shut down", Spoken.Result(armed));
    }

    [Fact]
    public void An_action_says_when_it_opens_a_submenu_or_cannot_run()
    {
        Assert.Equal("Open with, submenu", Spoken.Action("Open with ›", "", "", submenu: true, inert: false));
        Assert.Equal("Run as administrator, Store apps can't, unavailable",
            Spoken.Action("Run as administrator", "Store apps can't", "", submenu: false, inert: true));
        Assert.Equal("Close window, Ctrl+W", Spoken.Action("Close window", "", "Ctrl+W", submenu: false, inert: false));
    }

    [Fact]
    public void Announcements_read_a_new_list_with_its_count_then_only_moves()
    {
        var announcer = new SelectionAnnouncer();
        Assert.Equal("3 results. Notepad", announcer.Next("q=note", "a", "Notepad", 3, "result", "No matches"));
        // A provider answering late with the same row selected: silent.
        Assert.Null(announcer.Next("q=note", "a", "Notepad", 4, "result", "No matches"));
        Assert.Equal("Notes", announcer.Next("q=note", "b", "Notes", 4, "result", "No matches"));
        Assert.Equal("1 result. Notes", announcer.Next("q=notes", "b", "Notes", 1, "result", "No matches"));
        Assert.Equal("No matches", announcer.Next("q=notesx", null, "", 0, "result", "No matches"));
        Assert.Null(announcer.Next("q=notesx", null, "", 0, "result", "No matches"));
        announcer.Reset();
        Assert.Equal("1 result. Notes", announcer.Next("q=notes", "b", "Notes", 1, "result", "No matches"));
    }

    [Theory]
    [InlineData("Width, in pixels at 100 % scaling (560–1200; 720 by default)", "Width")]
    [InlineData("Binding mode name (empty turns it off)", "Binding mode name")]
    [InlineData("Recent: what you use most on this workspace (0–20; 6 by default)", "Recent")]
    public void Field_labels_shorten_to_their_first_clause(string label, string name) =>
        Assert.Equal(name, AccessibleNames.ShortLabel(label));

    [Fact]
    public void Settings_fields_and_check_boxes_are_named_from_their_text() => OnSta(() =>
    {
        var beside = new TextBox();
        var grid = new Grid { ColumnDefinitions = { new(), new() } };
        var note = new TextBlock { Text = "Width, in pixels at 100 % scaling (560–1200; 720 by default)" };
        Grid.SetColumn(note, 1);
        grid.Children.Add(beside);
        grid.Children.Add(note);

        var below = new TextBox();
        var named = new TextBox();
        AutomationProperties.SetName(named, "Mine");
        var check = new CheckBox { Content = new TextBlock { Text = "Reduce motion. The launcher opens without animation." } };
        var row = new CheckBox { Content = new StackPanel { Children = { new TextBlock { Text = "Apps" }, new TextBlock { Text = "Start menu" } } } };
        var afterEmpty = new TextBox { ToolTip = "A process name; Enter adds it" };
        var status = new TextBlock { Name = "GeneralStatus" };
        var panel = new StackPanel();
        foreach (var child in new System.Windows.UIElement[]
                 { grid, new TextBlock { Text = "Program" }, below, named, check, row, new TextBlock { Name = "AppsEmpty", Text = "None" }, afterEmpty, status })
            panel.Children.Add(child);

        var unwatch = AccessibleNames.Apply(panel);

        Assert.Equal("Width", AutomationProperties.GetName(beside));
        Assert.Equal(note.Text, AutomationProperties.GetHelpText(beside));
        Assert.Equal("Program", AutomationProperties.GetName(below));
        Assert.Equal("Mine", AutomationProperties.GetName(named));
        Assert.Equal("Reduce motion", AutomationProperties.GetName(check));
        Assert.Equal("Apps", AutomationProperties.GetName(row));
        Assert.Equal("Start menu", AutomationProperties.GetHelpText(row));
        Assert.Equal("A process name", AutomationProperties.GetName(afterEmpty));
        Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(status));
        unwatch();
    });

    [Fact]
    public void Drawn_key_hints_and_labels_are_text_in_the_automation_tree() => OnSta(() =>
    {
        var hints = UIElementAutomationPeer.CreatePeerForElement(new KeyHints { Text = "↵ Open   Esc close" });
        Assert.Equal("Enter Open, Esc close", hints.GetName());
        Assert.Equal(AutomationControlType.Text, hints.GetAutomationControlType());
        Assert.Equal("Top hit", UIElementAutomationPeer.CreatePeerForElement(new TrackedText { Text = "Top hit" }).GetName());
    });
}
