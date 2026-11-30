namespace GlazeLauncher.Tests;

/// <summary>Switching the keyboard to English while the launcher is open (KeyboardLayout.cs, the switchToEnglish setting).</summary>
public sealed class KeyboardLayoutTests : IDisposable
{
    private readonly TempDir _dir = new();

    public void Dispose() => _dir.Dispose();

    [Theory]
    [InlineData(0x04090409L, true)]   // English (United States)
    [InlineData(0x08090809L, true)]   // English (United Kingdom)
    [InlineData(0xF0020409L, true)]   // US language, custom layout variant
    [InlineData(0x040D040DL, false)]  // Hebrew
    [InlineData(0x0002040DL, false)]  // Hebrew (standard, 2018)
    [InlineData(0x04190419L, false)]  // Russian
    public void English_is_recognised_by_the_layouts_language(long layout, bool expected)
    {
        Assert.Equal(expected, KeyboardLayoutSwitcher.IsEnglish(new IntPtr(layout)));
    }

    [Fact]
    public void First_installed_english_layout_is_picked()
    {
        var hebrew = new IntPtr(0x0002040DL);
        var english = new IntPtr(0x04090409L);
        var british = new IntPtr(0x08090809L);

        Assert.Equal(english, KeyboardLayoutSwitcher.PickEnglish([hebrew, english, british]));
        Assert.Null(KeyboardLayoutSwitcher.PickEnglish([hebrew]));
    }

    [Fact]
    public void Restore_puts_the_previous_language_back_only_when_it_switched_and_nobody_changed_it()
    {
        var english = new IntPtr(0x04090409L);
        var british = new IntPtr(0x08090809L);

        Assert.Equal(KeyboardLayoutSwitcher.RestoreDecision.Nothing, KeyboardLayoutSwitcher.DecideRestore(IntPtr.Zero, english, perWindow: false));
        Assert.Equal(KeyboardLayoutSwitcher.RestoreDecision.ChangedByUser, KeyboardLayoutSwitcher.DecideRestore(english, british, perWindow: false));
        Assert.Equal(KeyboardLayoutSwitcher.RestoreDecision.ChangedByUser, KeyboardLayoutSwitcher.DecideRestore(english, british, perWindow: true));
        Assert.Equal(KeyboardLayoutSwitcher.RestoreDecision.PerWindow, KeyboardLayoutSwitcher.DecideRestore(english, english, perWindow: true));
        Assert.Equal(KeyboardLayoutSwitcher.RestoreDecision.Restore, KeyboardLayoutSwitcher.DecideRestore(english, english, perWindow: false));
    }

    [Fact]
    public void Switching_is_on_by_default_and_saved_with_the_settings()
    {
        Assert.True(new LauncherSettings().SwitchToEnglish);

        var store = TestData.Settings(_dir);
        Assert.Contains("\"switchToEnglish\": true", File.ReadAllText(store.FilePath));

        Assert.True(store.Update(s => s.SwitchToEnglish = false));
        Assert.False(TestData.Settings(_dir).Current.SwitchToEnglish);
    }

    [Fact]
    public void A_settings_file_without_the_key_switches()
    {
        Assert.True(TestData.Settings(_dir, """{ "hotkey": "Alt+Space" }""").Current.SwitchToEnglish);
    }
}
