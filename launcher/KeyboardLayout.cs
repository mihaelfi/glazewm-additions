namespace GlazeLauncher;

/// <summary>
/// Switches the keyboard to English while the launcher is open and back afterwards, so a search never comes out in
/// another layout (Hebrew, Russian, …). Windows normally shares one input language between all apps, so the previous
/// language is restored on the way out (setting <c>switchToEnglish</c>; moved from the older launcher).
/// </summary>
/// <remarks>
/// The previous language is read from the launcher's own thread once it has focus: Windows hands the shared language to
/// the focused window. Asking the previous app's thread isn't reliable (modern apps such as Windows 11 Notepad report a
/// layout they don't use).
/// </remarks>
internal sealed class KeyboardLayoutSwitcher
{
    private const ushort PrimaryLanguageEnglish = 0x09;
    private IntPtr _previous;
    private IntPtr _applied;

    /// <summary>
    /// Switches to English unless the current language is English already. Call on the launcher's UI thread after it
    /// has focus (and the activation messages were processed).
    /// </summary>
    public void Apply()
    {
        _previous = Native.GetKeyboardLayout(0);
        _applied = IntPtr.Zero;
        if (_previous == IntPtr.Zero || IsEnglish(_previous)) return;

        if (PickEnglish(InstalledLayouts()) is not { } english)
        {
            Log.Info($"keyboard is {LanguageId(_previous):X4}; no English layout installed to switch to");
            return;
        }

        if (Native.ActivateKeyboardLayout(english, 0) != IntPtr.Zero)
        {
            _applied = english;
            Log.Info($"keyboard switched to English (was {LanguageId(_previous):X4}, {(PerWindowLanguages() ? "per-window" : "shared")} language mode)");
        }
    }

    /// <summary>
    /// Restores the captured layout, unless the user picked another one meanwhile. Call on the launcher's UI thread as
    /// it hides; <paramref name="launcher"/> tells whether it still has focus.
    /// </summary>
    public void Restore(IntPtr launcher)
    {
        if (_applied == IntPtr.Zero) return;
        var previous = _previous;
        var applied = _applied;
        _applied = IntPtr.Zero;

        switch (DecideRestore(applied, Native.GetKeyboardLayout(0), PerWindowLanguages()))
        {
            case RestoreDecision.ChangedByUser:
                Log.Info("keyboard language was changed in the launcher; leaving it");
                return;
            case RestoreDecision.PerWindow:
                return;
        }

        Native.ActivateKeyboardLayout(previous, 0);
        // Already lost focus (clicked elsewhere): ask the window that has it to switch back too.
        var foreground = Native.GetForegroundWindow();
        if (foreground != IntPtr.Zero && foreground != launcher)
            Native.PostMessage(foreground, Native.WM_INPUTLANGCHANGEREQUEST, IntPtr.Zero, previous);
        Log.Info($"keyboard restored to {LanguageId(previous):X4}");
    }

    internal enum RestoreDecision { Nothing, ChangedByUser, PerWindow, Restore }

    /// <summary>
    /// What <see cref="Restore"/> does: nothing if it didn't switch; leave it if the user changed the language while the
    /// launcher was open; nothing in Windows' per-window language mode (only the launcher's window was switched, the
    /// other apps kept theirs); otherwise put the previous language back.
    /// </summary>
    internal static RestoreDecision DecideRestore(IntPtr applied, IntPtr current, bool perWindow) =>
        applied == IntPtr.Zero ? RestoreDecision.Nothing
        : current != applied ? RestoreDecision.ChangedByUser
        : perWindow ? RestoreDecision.PerWindow
        : RestoreDecision.Restore;

    /// <summary>Windows' "Let me use a different input method for each app window" setting.</summary>
    private static bool PerWindowLanguages() =>
        Native.SystemParametersInfo(Native.SPI_GETTHREADLOCALINPUTSETTINGS, 0, out var perWindow, 0) && perWindow;

    /// <summary>The first installed English layout (any English variant), or null.</summary>
    internal static IntPtr? PickEnglish(IEnumerable<IntPtr> layouts) =>
        layouts.Where(IsEnglish).Select(l => (IntPtr?)l).FirstOrDefault();

    /// <summary>The low word of a keyboard layout handle is its language; primary language 0x09 is English.</summary>
    internal static bool IsEnglish(IntPtr layout) => (LanguageId(layout) & 0x3FF) == PrimaryLanguageEnglish;

    private static ushort LanguageId(IntPtr layout) => (ushort)(layout.ToInt64() & 0xFFFF);

    private static IntPtr[] InstalledLayouts()
    {
        var count = Native.GetKeyboardLayoutList(0, null);
        if (count <= 0) return [];
        var layouts = new IntPtr[count];
        return Native.GetKeyboardLayoutList(count, layouts) > 0 ? layouts : [];
    }
}
