using System.Windows.Input;

namespace GlazeLauncher.Tests;

/// <summary>The launcher hotkey's text form (Hotkey.cs).</summary>
public class HotkeyTests
{
    [Theory]
    [InlineData("Alt+Space", "Alt+Space")]
    [InlineData("alt + space", "Alt+Space")]
    [InlineData("Ctrl+Alt+K", "Ctrl+Alt+K")]
    [InlineData("shift+ctrl+k", "Ctrl+Shift+K")]
    [InlineData("Win+F2", "Win+F2")]
    [InlineData("Windows+Space", "Win+Space")]
    [InlineData("Control+Shift+1", "Ctrl+Shift+1")]
    [InlineData("Ctrl+Alt+3", "Ctrl+Alt+3")]
    [InlineData("Alt+Esc", "Alt+Esc")]
    [InlineData("Ctrl+Return", "Ctrl+Enter")]
    [InlineData("Ctrl+PgDn", "Ctrl+PageDown")]
    [InlineData("Alt+OemComma", "Alt+OemComma")]
    public void Reads_and_writes_the_canonical_form(string text, string canonical)
    {
        Assert.True(LauncherHotkey.TryParse(text, out var hotkey, out var error), error);
        Assert.Equal(canonical, hotkey.ToString());
        Assert.True(LauncherHotkey.TryParse(canonical, out var again, out _));
        Assert.Equal(hotkey, again);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Space")]               // no modifier
    [InlineData("Shift+A")]             // Shift alone would fire while typing
    [InlineData("Ctrl+Alt")]            // no key
    [InlineData("Ctrl+A+B")]            // two keys
    [InlineData("Ctrl++A")]
    [InlineData("Ctrl+Foo")]
    [InlineData("Ctrl+12")]             // a number is not a key name
    [InlineData("Alt+3")]               // workspace keys
    [InlineData("Alt+Shift+0")]
    [InlineData("Ctrl+Alt+R")]
    public void Refuses_what_cannot_be_the_hotkey(string? text)
    {
        Assert.False(LauncherHotkey.TryParse(text, out _, out var error));
        Assert.NotEmpty(error);
    }

    [Fact]
    public void The_default_registers_exactly_as_before()
    {
        Assert.Equal("Alt+Space", LauncherHotkey.Default.ToString());
        Assert.Equal(Native.MOD_ALT | Native.MOD_NOREPEAT, LauncherHotkey.Default.NativeModifiers);
        Assert.Equal(0x20u, LauncherHotkey.Default.VirtualKey);   // VK_SPACE
        Assert.Equal(LauncherHotkey.Default.ToString(), new LauncherSettings().Hotkey);
    }

    [Fact]
    public void Modifiers_map_to_RegisterHotKey_flags()
    {
        var hotkey = new LauncherHotkey(ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Windows, Key.K);

        Assert.Equal(Native.MOD_CONTROL | Native.MOD_SHIFT | Native.MOD_WIN | Native.MOD_NOREPEAT, hotkey.NativeModifiers);
        Assert.Equal((uint)'K', hotkey.VirtualKey);
    }

    [Fact]
    public void Pressed_keys_are_shown_while_choosing()
    {
        Assert.Equal("Ctrl+Alt", LauncherHotkey.Format(ModifierKeys.Control | ModifierKeys.Alt, Key.None));
        Assert.Null(LauncherHotkey.Check(ModifierKeys.Windows, Key.Space));
        Assert.NotNull(LauncherHotkey.Check(ModifierKeys.Control, Key.LeftShift));
    }

    // ---- the optional Keys hotkey (cheatSheetHotkey) and the shared service; only paths that never register a key ----

    private static HotkeyService Service(SettingsStore settings, HotkeySpec spec) =>
        new(IntPtr.Zero, 0x7F00, settings, System.Windows.Threading.Dispatcher.CurrentDispatcher, spec);

    [Fact]
    public void The_keys_hotkey_is_off_by_default_and_registers_nothing()
    {
        using var dir = new TempDir();
        var keys = Service(TestData.Settings(dir), HotkeySpec.Keys);

        keys.Start();

        Assert.Null(keys.Current);
        Assert.Equal("", keys.Text);
        Assert.False(keys.Registered);
        Assert.StartsWith("None set", keys.Status);
        Assert.True(HotkeySpec.Keys.Optional);
        Assert.False(HotkeySpec.Launcher.Optional);
    }

    [Fact]
    public void The_two_hotkeys_cant_be_the_same()
    {
        using var dir = new TempDir();
        var settings = TestData.Settings(dir, """{ "cheatSheetHotkey": "Alt+Space" }""");
        var keys = Service(settings, HotkeySpec.Keys);
        keys.Conflict = key => key == LauncherHotkey.Default ? "it's the launcher hotkey" : null;

        keys.Start();
        Assert.Null(keys.Current);
        Assert.Contains("it's the launcher hotkey", keys.Status);

        Assert.False(keys.TryChange(LauncherHotkey.Default, out var message));
        Assert.Equal("Alt+Space can't be used: it's the launcher hotkey.", message);
        Assert.Equal("Alt+Space", settings.Current.CheatSheetHotkey); // unchanged
    }

    [Fact]
    public void Clearing_turns_only_the_optional_key_off()
    {
        using var dir = new TempDir();
        var settings = TestData.Settings(dir, """{ "cheatSheetHotkey": "not a key" }""");
        var keys = Service(settings, HotkeySpec.Keys);
        keys.Start();

        Assert.True(keys.TryChange(null, out _));
        Assert.Null(keys.Current);
        Assert.Equal("", settings.Current.CheatSheetHotkey);
        Assert.False(Service(settings, HotkeySpec.Launcher).TryChange(null, out var message));
        Assert.Equal("The hotkey can't be empty.", message);
        Assert.Equal("Alt+Space", settings.Current.Hotkey);
    }

    [Fact]
    public void The_specs_read_and_write_their_own_setting()
    {
        var s = new LauncherSettings();
        HotkeySpec.Keys.Write(s, "Ctrl+Alt+K");

        Assert.Equal("Ctrl+Alt+K", HotkeySpec.Keys.Read(s));
        Assert.Equal("Alt+Space", HotkeySpec.Launcher.Read(s));
        Assert.Equal(LauncherHotkey.Default, HotkeySpec.Launcher.Fallback);
    }

    /// <summary>The one test that registers real keys: Ctrl+Alt+Shift+F23 and F24, which no ordinary keyboard has. They
    /// belong to this thread (no window) and are released at the end.</summary>
    [Fact]
    public void A_hand_edit_can_swap_the_two_hotkeys()
    {
        using var dir = new TempDir();
        var settings = TestData.Settings(dir, """{ "hotkey": "Ctrl+Alt+Shift+F23", "cheatSheetHotkey": "Ctrl+Alt+Shift+F24" }""");
        var launcher = new HotkeyService(IntPtr.Zero, 0x7F01, settings, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var keys = new HotkeyService(IntPtr.Zero, 0x7F02, settings, System.Windows.Threading.Dispatcher.CurrentDispatcher, HotkeySpec.Keys);
        launcher.Conflict = key => keys.Current == key ? "it's the Keys hotkey" : null;
        keys.Conflict = key => launcher.Current == key ? "it's the launcher hotkey" : null;
        launcher.Partner = keys;
        keys.Partner = launcher;
        try
        {
            launcher.Start();
            keys.Start();
            Assert.True(launcher.Registered && keys.Registered);

            var swapped = new LauncherSettings { Hotkey = "Ctrl+Alt+Shift+F24", CheatSheetHotkey = "Ctrl+Alt+Shift+F23" };
            launcher.ApplyFromFile(swapped.Hotkey, swapped);
            keys.ApplyFromFile(swapped.CheatSheetHotkey, swapped);

            Assert.Equal("Ctrl+Alt+Shift+F24", launcher.Text);
            Assert.Equal("Ctrl+Alt+Shift+F23", keys.Text);
            Assert.True(launcher.Registered && keys.Registered);
        }
        finally
        {
            launcher.Release();
            keys.Release();
        }
    }

    [Fact]
    public void A_hand_edit_still_cant_give_both_keys_the_same_combination()
    {
        using var dir = new TempDir();
        var settings = TestData.Settings(dir, """{ "cheatSheetHotkey": "Alt+Space" }""");
        var launcher = new HotkeyService(IntPtr.Zero, 0x7F03, settings, System.Windows.Threading.Dispatcher.CurrentDispatcher);
        var keys = Service(settings, HotkeySpec.Keys);
        keys.Conflict = key => key == LauncherHotkey.Default ? "it's the launcher hotkey" : null;
        keys.Partner = launcher; // the launcher service keeps Alt+Space in this edit: no swap

        keys.ApplyFromFile("Alt+Space", new LauncherSettings { CheatSheetHotkey = "Alt+Space" });

        Assert.Null(keys.Current);
        Assert.Contains("it's the launcher hotkey", keys.Status);
    }
}