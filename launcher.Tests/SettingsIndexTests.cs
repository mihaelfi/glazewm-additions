using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;

namespace GlazeLauncher.Tests;

/// <summary>The settings window's pages and search (SettingsIndex.cs): every setting on exactly one page and in the
/// index once, every settings.json key behind a control, old page names still open a page, and what the search finds.</summary>
public sealed class SettingsIndexTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";

    private static string XamlPath([CallerFilePath] string here = "") =>
        Path.Combine(Path.GetDirectoryName(here)!, "..", "launcher", "SettingsWindow.xaml");

    private static readonly Lazy<XDocument> Xaml = new(() => XDocument.Load(XamlPath()));

    private static IEnumerable<XElement> Named(string name) =>
        Xaml.Value.Descendants().Where(e => (string?)e.Attribute(X + "Name") == name);

    /// <summary>The page key an element of the XAML sits on, or null.</summary>
    private static string? PageOf(XElement element)
    {
        foreach (var ancestor in element.Ancestors())
            if (SettingsPageList.All.FirstOrDefault(p => p.Panel == (string?)ancestor.Attribute(X + "Name")) is { } page) return page.Key;
        return null;
    }

    [Fact]
    public void Every_page_has_its_panel_and_status_line()
    {
        Assert.Equal(SettingsPageList.All.Count, SettingsPageList.All.Select(p => p.Key).Distinct().Count());
        foreach (var page in SettingsPageList.All)
        {
            var panel = Assert.Single(Named(page.Panel));
            Assert.Contains(panel.Descendants(), e => (string?)e.Attribute(X + "Name") == page.Status);
            Assert.Contains(SettingsIndex.All, s => Named(s.Control).Select(PageOf).Contains(page.Key));
        }
    }

    [Fact]
    public void Every_setting_is_on_exactly_one_page_and_in_the_index_once()
    {
        Assert.Empty(SettingsIndex.All.GroupBy(s => s.Control).Where(g => g.Count() > 1).Select(g => g.Key));
        foreach (var setting in SettingsIndex.All)
        {
            var element = Assert.Single(Named(setting.Control));
            Assert.True(PageOf(element) is not null, $"{setting.Control} is on no page");
        }
    }

    [Fact]
    public void Every_named_control_on_a_page_is_a_setting_in_the_index_or_part_of_one()
    {
        string[] kinds = ["CheckBox", "TextBox", "ListBox", "Button"];
        var indexed = SettingsIndex.All.Select(s => s.Control).ToHashSet();
        var missing = Xaml.Value.Descendants()
            .Where(e => kinds.Contains(e.Name.LocalName) && e.Attribute(X + "Name") is not null && PageOf(e) is not null)
            .Select(e => (string)e.Attribute(X + "Name")!)
            .Where(name => !indexed.Contains(name) && !SettingsIndex.NotSettings.Contains(name))
            .ToList();
        Assert.Empty(missing);
        foreach (var name in SettingsIndex.NotSettings) Assert.Single(Named(name));
    }

    [Theory]
    [InlineData("HotkeyBox", "general")]
    [InlineData("GlazeSignalBox", "general")]
    [InlineData("HomeRecentBox", "home")]
    [InlineData("HomeKeysTip", "home")]
    [InlineData("WidthBox", "appearance")]
    [InlineData("FocusBorderColorBox", "appearance")]
    [InlineData("KeysHotkeyBox", "keys")]
    [InlineData("EmacsKeys", "keys")]
    [InlineData("ProviderGrid", "search")]
    [InlineData("OpenWindowsFirst", "search")]
    [InlineData("WebSearchUrlBox", "search")]
    [InlineData("FrontWindowOn", "windows")]
    [InlineData("PreviewOn", "windows")]
    [InlineData("MatchTabUrls", "browser")]
    [InlineData("FavoriteFolderList", "browser")]
    [InlineData("OpenFoldersInTab", "files")]
    [InlineData("ShortcutFolderList", "files")]
    [InlineData("PluginPanel", "plugins")]
    [InlineData("AnnounceResults", "accessibility")]
    [InlineData("ReduceMotion", "accessibility")]
    [InlineData("ClipboardOn", "clipboard")]
    [InlineData("PresentOn", "present")]
    public void Settings_are_on_the_agreed_pages(string control, string page) =>
        Assert.Equal(page, PageOf(Assert.Single(Named(control))));

    /// <summary>The leaf keys of a default settings.json (an empty object or list counts as one), as the store writes it.</summary>
    private static List<string> JsonKeys()
    {
        var settings = new LauncherSettings();
        settings.Search.SectionOrder = [SectionOrder.Apps]; // written only when set
        var node = JsonSerializer.SerializeToNode(settings, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var keys = new List<string>();
        void Walk(JsonNode? at, string path)
        {
            if (at is JsonObject { Count: > 0 } obj)
                foreach (var (name, value) in obj) Walk(value, path.Length == 0 ? name : $"{path}.{name}");
            else keys.Add(path);
        }
        Walk(node, "");
        return keys;
    }

    [Fact]
    public void Every_settings_json_key_has_a_control_and_every_index_key_exists()
    {
        var json = JsonKeys();
        var indexKeys = SettingsIndex.All.SelectMany(s => s.Keys).Distinct().ToList();
        bool Under(string leaf, string key) => leaf == key || leaf.StartsWith(key + ".", StringComparison.Ordinal);

        var uncovered = json.Where(leaf => !SettingsIndex.KeysWithoutControl.Contains(leaf) && !indexKeys.Any(k => Under(leaf, k))).ToList();
        var unknown = indexKeys.Where(k => !json.Any(leaf => Under(leaf, k))).ToList();
        Assert.Empty(uncovered);
        Assert.Empty(unknown);
        Assert.All(SettingsIndex.KeysWithoutControl, k => Assert.Contains(k, json));
    }

    [Theory]
    [InlineData("general", "general")]
    [InlineData("search", "search")]
    [InlineData("clipboard", "clipboard")]
    [InlineData("present", "present")]
    [InlineData("openwith", "openwith")]
    [InlineData("aliases", "aliases")]
    [InlineData("index", "index")]
    [InlineData("plugins", "plugins")]   // was the Search page scrolled to its plugins
    [InlineData("File index", "index")]
    [InlineData("present mode", "present")]
    [InlineData("Search & ranking", "search")]
    [InlineData("WINDOWS", "windows")]
    [InlineData("keyboard", "keys")]
    [InlineData("tabs", "browser")]
    [InlineData("shortcuts", "files")]
    [InlineData("focus-border", "appearance")]
    public void Page_names_old_and_new_resolve(string name, string key) => Assert.Equal(key, SettingsPageList.Resolve(name)?.Key);

    [Theory]
    [InlineData("")]
    [InlineData("nope")]
    [InlineData("focus border colour")]
    public void Other_text_is_no_page(string name) => Assert.Null(SettingsPageList.Resolve(name));

    [Fact]
    public void Every_page_resolves_by_its_key_and_title() => Assert.All(SettingsPageList.All, page =>
    {
        Assert.Same(page, SettingsPageList.Resolve(page.Key));
        Assert.Same(page, SettingsPageList.Resolve(page.Title));
    });

    [Theory]
    [InlineData("THE WINDOW IN FRONT", "The window in front")]
    [InlineData("OPEN THROUGH GLAZEWM", "Open through GlazeWM")]
    [InlineData("ORDER IN ALL", "Order in All")]
    [InlineData("ALL ALIASES", "All aliases")]
    public void Section_labels_read_in_sentence_case(string label, string name) => Assert.Equal(name, SettingsIndex.SectionName(label));

    // ---- search ----

    private static readonly SettingEntry Hotkey = new("HotkeyBox", "general", "Launcher hotkey", "Launcher hotkey", "", "shortcut key alt+space");
    private static readonly SettingEntry Colour = new("FocusBorderColorBox", "appearance", "Focus border", "Focus border colour", "", "colour color hex");
    private static readonly SettingEntry Thickness = new("FocusBorderWidthBox", "appearance", "Focus border", "Thickness",
        "Thickness, in pixels at 100 % scaling (1–12; 3 by default). Keep it under half of GlazeWM's inner gap.", "border width");
    private static readonly SettingEntry Announce = new("AnnounceResults", "accessibility", "Screen reader", "Read results aloud with a screen reader",
        "Read results aloud with a screen reader. Narrator or NVDA reads the selected row as ↑ and ↓ move.", "speak");
    private static readonly SettingEntry Width = new("WidthBox", "appearance", "Launcher window", "Width", "Width, in pixels at 100 % scaling");
    private static readonly SettingEntry PreviewWidth = new("PreviewWidthBox", "windows", "Window preview", "Width", "Width, in pixels");
    private static readonly SettingEntry[] Entries = [Hotkey, Colour, Thickness, Announce, Width, PreviewWidth];

    private static IReadOnlyList<SettingHit> Find(string query) => SettingsSearch.Find(Entries, query);

    [Fact]
    public void Present_command_names_jump_to_the_switch_before_incidental_title_matches()
    {
        var setting = SettingsIndex.All.Single(s => s.Control == "PresentOn");
        var toggle = new SettingEntry(setting.Control, "present", "", setting.Title!, "", setting.Keywords, setting.ExactNames);
        var hints = new SettingEntry("HomeHints", "home", "", "One hint for keys you want to show", "");
        var size = new SettingEntry("PresentSize", "present", "", "Present mode size", "");
        foreach (var name in CommandSearchProvider.PresentCommand.Words!)
            Assert.Equal(toggle, SettingsSearch.Find([hints, size, toggle], name).First().Entry);
        Assert.Equal(size, SettingsSearch.Find([hints, size, toggle], "present mode size").First().Entry);
    }

    [Fact]
    public void A_title_match_is_highlighted_and_needs_no_more()
    {
        var hit = Assert.Single(Find("hotk"));
        Assert.Equal(Hotkey, hit.Entry);
        Assert.Equal(SettingsSearch.InTitle, hit.Tier);
        Assert.Equal([9, 10, 11, 12], hit.TitleMatch);
        Assert.Equal("Launcher hotkey", hit.Subtitle);
    }

    [Fact]
    public void Another_word_for_a_setting_finds_it_and_says_which()
    {
        var hit = Assert.Single(Find("color"));
        Assert.Equal(Colour, hit.Entry);
        Assert.Equal(SettingsSearch.InNames, hit.Tier);
        Assert.Equal("Focus border · matches “color”", hit.Subtitle);
    }

    [Fact]
    public void Words_may_be_split_between_the_title_and_its_section()
    {
        var hit = Assert.Single(Find("border thickness"));
        Assert.Equal(Thickness, hit.Entry);
        Assert.Equal("Thickness".Length, hit.TitleMatch.Length);
    }

    [Fact]
    public void The_description_finds_a_setting_and_shows_where()
    {
        var hit = Assert.Single(Find("nvda"));
        Assert.Equal(Announce, hit.Entry);
        Assert.Equal(SettingsSearch.InDetail, hit.Tier);
        Assert.StartsWith("Screen reader · ", hit.Subtitle);
        Assert.Contains("NVDA", hit.Subtitle);
        int at = hit.Subtitle.IndexOf("NVDA", StringComparison.Ordinal);
        Assert.Equal([at, at + 1, at + 2, at + 3], hit.SubtitleMatch);
    }

    [Fact]
    public void Every_word_must_match_somewhere()
    {
        Assert.Empty(Find("border zebra"));
        Assert.Empty(Find("zebra"));
        Assert.Empty(Find("   "));
    }

    [Fact]
    public void Short_words_count_only_at_a_word_start()
    {
        Assert.DoesNotContain(Find("ey"), h => h.Entry == Hotkey); // inside "hotkey"
        Assert.Contains(Find("ho"), h => h.Entry == Hotkey);
        Assert.Contains(Find("tkey"), h => h.Entry == Hotkey);   // 3 letters or more: anywhere
    }

    [Fact]
    public void Hits_are_grouped_by_page_best_page_first()
    {
        var hits = Find("width");
        Assert.Equal(["appearance", "windows"], hits.Select(h => h.Entry.Page).Distinct());
        Assert.Equal(Width, hits[0].Entry); // the title match, before Thickness (a keyword) on the same page
        Assert.Equal(Thickness, hits[1].Entry);
        var pages = hits.Select(h => h.Entry.Page).ToList();
        Assert.Equal(pages.Distinct().Count(), pages.Where((p, i) => i == 0 || pages[i - 1] != p).Count());
    }

    [Theory]
    [InlineData("narrator", "AnnounceResults")]
    [InlineData("favicon", "TabSiteIcons")]
    [InlineData("rounded corners", "FocusBorderRadiusBox")]
    [InlineData("bing", "WebSearchUrlBox")]
    [InlineData("keepass", "ClipboardAppList")]
    [InlineData("vs code sln", "SolutionIdes")]
    public void The_index_keywords_find_the_setting(string query, string control)
    {
        var entries = SettingsIndex.All.Select(s =>
            new SettingEntry(s.Control, PageOf(Assert.Single(Named(s.Control)))!, "", s.Title ?? s.Control, "", s.Keywords));
        Assert.Equal(control, SettingsSearch.Find(entries, query).FirstOrDefault()?.Entry.Id);
    }

    [Fact]
    public void A_snippet_is_cut_at_words()
    {
        var detail = string.Join(' ', Enumerable.Range(0, 40).Select(i => $"word{i}")) + " needle " + string.Join(' ', Enumerable.Range(0, 40).Select(i => $"tail{i}"));
        var snippet = SettingsSearch.Snippet(detail, "needle")!;
        Assert.StartsWith("…word", snippet);
        Assert.EndsWith("…", snippet);
        Assert.Contains(" needle ", snippet);
        Assert.Null(SettingsSearch.Snippet(detail, "absent"));
    }
}
