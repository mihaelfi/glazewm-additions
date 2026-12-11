using System.Text.Json;

namespace GlazeLauncher.Tests;

/// <summary>Telling a browser window's profile apart from its title, accessible name and profile button, and the names
/// a profile goes by in Local State. All texts are synthetic.</summary>
public sealed class BrowserWindowProfileTests
{
    private static readonly BrowserProfileFolder Personal = new("Default", "Personal", ["Personal"]);
    private static readonly BrowserProfileFolder Work = new("Profile 1", "Work", ["Work", "Profile 1"]);
    private static readonly IReadOnlyList<BrowserProfileFolder> Two = [Personal, Work];

    [Theory]
    [InlineData("Inbox and 2 more pages - Work - Microsoft\u200B Edge", "Profile 1")]
    [InlineData("Inbox - Personal - Microsoft Edge", "Default")]
    [InlineData("Inbox - Google Chrome - work", "Profile 1")]
    [InlineData("Inbox - Google Chrome – work", "Profile 1")]
    [InlineData("Release notes - Work - Notes - Profile 1 - Microsoft Edge", "Profile 1")]
    public void The_title_names_the_profile_before_or_after_the_browser(string title, string expected)
    {
        var profile = BrowserWindowProfiles.Identify(Two, [title]);
        Assert.Equal(expected, profile.Directory);
        Assert.True(profile.MultipleProfiles);
        Assert.False(profile.IsPrivate);
    }

    [Theory]
    [InlineData("Work - Microsoft Edge")] // the page is called "Work"; the title doesn't name a profile
    [InlineData("Inbox - Google Chrome")]
    [InlineData("Inbox - Work - Google Chrome")]
    [InlineData("Inbox - Someone else - Microsoft Edge")]
    public void A_page_title_or_an_unknown_name_is_never_taken_for_a_profile(string title) =>
        Assert.Null(BrowserWindowProfiles.Identify(Two, [title]).Directory);

    [Fact]
    public void The_accessible_name_counts_when_the_title_lacks_it_and_the_profile_button_last()
    {
        Assert.Equal("Profile 1", BrowserWindowProfiles.Identify(Two, ["Inbox - Google Chrome", "Inbox - Google Chrome - Work"]).Directory);
        Assert.Equal("Profile 1", BrowserWindowProfiles.Identify(Two, ["Inbox - Google Chrome", null], avatar: "Work Profile").Directory);
        Assert.Equal("Default", BrowserWindowProfiles.Identify(Two, [null], avatar: "Personal").Directory);
        // A button naming no profile, or two of them, leaves it unknown.
        Assert.Null(BrowserWindowProfiles.Identify(Two, ["x"], avatar: "Guest").Directory);
        Assert.Null(BrowserWindowProfiles.Identify(Two, ["x"], avatar: "Personal and Work").Directory);
        Assert.Null(BrowserWindowProfiles.Identify(Two, ["x"], avatar: "Workshop").Directory);
    }

    [Fact]
    public void A_browser_with_one_profile_needs_no_title_and_rows_name_no_profile()
    {
        var profile = BrowserWindowProfiles.Identify([Personal], ["Inbox - Microsoft Edge"]);
        Assert.Equal("Default", profile.Directory);
        Assert.False(profile.MultipleProfiles);
        Assert.Null(profile.Label(BrowserProfile.Edge));
        Assert.Equal("Work", BrowserWindowProfiles.Identify(Two, ["a - Work - Microsoft Edge"]).Label(BrowserProfile.Edge));
    }

    [Theory]
    [InlineData("New InPrivate tab - [InPrivate] - Microsoft Edge", null)]
    [InlineData("Inbox - Google Chrome (Incognito)", null)]
    [InlineData("Inbox - Google Chrome", "Incognito")]
    public void Private_windows_are_recognised_and_have_no_profile(string title, string? avatar)
    {
        var profile = BrowserWindowProfiles.Identify([Personal], [title], avatar);
        Assert.True(profile.IsPrivate);
        Assert.True(profile.Settled);
        Assert.Null(profile.Directory);
        Assert.Equal("Incognito", profile.Label(BrowserProfile.Chrome));
        Assert.Equal("InPrivate", profile.Label(BrowserProfile.Edge));
    }

    [Fact]
    public void A_page_about_private_browsing_is_not_a_private_window() =>
        Assert.False(BrowserWindowProfiles.Identify(Two, ["How Incognito works - Work - Microsoft Edge"]).IsPrivate);

    [Fact]
    public void Local_state_shows_a_default_named_profile_by_the_name_the_browser_uses()
    {
        static BrowserProfileFolder Parse(string json) => BrowserProfileFolder.FromInfo("Profile 1", JsonDocument.Parse(json).RootElement);

        var edgeWork = Parse("""{ "name": "Profile 1", "shortcut_name": "Work", "is_using_default_name": true }""");
        Assert.Equal("Work", edgeWork.Name);
        Assert.Equal(["Work", "Profile 1"], edgeWork.AllNames);

        var renamed = Parse("""{ "name": "Home", "shortcut_name": "Work", "is_using_default_name": false }""");
        Assert.Equal("Home", renamed.Name);
        Assert.Contains("Work", renamed.AllNames);

        Assert.Equal("Alex", Parse("""{ "name": "Person 1", "gaia_given_name": "Alex", "is_using_default_name": true }""").Name);
        Assert.Equal("Profile 1", Parse("{}").Name);
    }

    [Fact]
    public void A_local_profile_photo_is_used_only_when_selected_by_the_browser()
    {
        static BrowserProfileFolder Parse(string json) => BrowserProfileFolder.FromInfo("Default", JsonDocument.Parse(json).RootElement);

        Assert.Equal("Photo.png", Parse("""{"gaia_picture_file_name":"Photo.png","is_using_default_avatar":true}""").AvatarFileName);
        Assert.Equal("Photo.png", Parse("""{"gaia_picture_file_name":"Photo.png","use_gaia_picture":true}""").AvatarFileName);
        Assert.Null(Parse("""{"gaia_picture_file_name":"Photo.png","is_using_default_avatar":false}""").AvatarFileName);
        Assert.Null(BrowserData.LoadAvatar("unused", new BrowserProfileFolder("Default", "Test", AvatarFileName: @"..\Photo.png")));
    }
}
