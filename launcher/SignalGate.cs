namespace GlazeLauncher;

/// <summary>
/// Decides what a GlazeWM binding-mode signal does (pure, so it's testable). GlazeWM runs its keybinding on every key-down
/// its keyboard hook sees, keyboard auto-repeat included, and delivers them in bunches while it is busy (often right after
/// the launcher takes the focus). So one press of Alt+Space held past the keyboard's repeat delay, or one press whose
/// key-downs GlazeWM delivered late, sends two or more signals, sometimes 3 ms apart; toggling on each one closed the
/// launcher again at once. Only a new press toggles now:
/// <list type="bullet">
/// <item>a signal that arrived before a show or hide it started had finished is ignored (one press seen again while a slow
/// show held the UI thread; 2026-12-14 a 2.2 s show was closed 49 ms after it appeared);</item>
/// <item>no signal changes anything within <see cref="Settle"/> of the launcher actually opening or closing on a signal
/// (<see cref="Changed"/>), not of the signal itself, so a slow show doesn't use up the settle time;</item>
/// <item>a signal within the repeat delay plus <see cref="RepeatMargin"/> of the previous signal, or of the launcher
/// finishing a show or hide when that came later, is the same key still held, while the launcher is open or after a
/// signal closed it, unless a key went up in the launcher in between (the user let go and pressed again); a held key
/// would have repeated by then, so a longer gap is a new press.</item>
/// </list>
/// </summary>
internal sealed class SignalGate(Func<TimeSpan> repeatDelay)
{
    public enum Decision { Show, Hide, Ignore }

    /// <summary>250 ms: the duplicates seen in the log came 3–40 ms apart, and a deliberate second press needs the user to
    /// see the launcher first (it shows about 100 ms after the signal, and visual reaction takes 200 ms or more).</summary>
    public static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(250);

    /// <summary>How late GlazeWM may deliver an auto-repeat after the repeat delay (the log shows up to about 100 ms).</summary>
    public static readonly TimeSpan RepeatMargin = TimeSpan.FromMilliseconds(150);

    private DateTime? _lastSignal;
    private DateTime? _lastChange;
    private DateTime? _lastKeyUp;
    private bool _closedBySignal;

    /// <summary>The repeat delay Windows uses for a <c>KeyboardDelay</c> setting of 0–3 (250 ms each step).</summary>
    public static TimeSpan RepeatDelay(int keyboardDelaySetting) =>
        TimeSpan.FromMilliseconds(250 * (Math.Clamp(keyboardDelaySetting, 0, 3) + 1));

    /// <summary>A key went up while the launcher had the keyboard focus.</summary>
    public void KeyReleased(DateTime at) => _lastKeyUp = at;

    /// <summary>The show or hide that the last <see cref="Decision.Show"/> or <see cref="Decision.Hide"/> asked for finished
    /// at <paramref name="at"/> (the window is visible or hidden now). Without it the change counts from its signal.</summary>
    public void Changed(DateTime at)
    {
        if (_lastChange is { } started && at > started) _lastChange = at;
    }

    /// <summary>What the signal that arrived at <paramref name="at"/> does to a launcher that is or isn't
    /// <paramref name="visible"/>.</summary>
    public Decision OnSignal(DateTime at, bool visible)
    {
        var previous = _lastSignal;
        if (previous is null || at > previous) _lastSignal = at;
        // Arrived while the last change was still being made, or settling after it.
        if (_lastChange is { } changed && (at < changed || at - changed < Settle)) return Decision.Ignore;

        // The same press goes on repeating whether it opened the launcher or closed it; a slow show or hide counts from
        // when it finished, since the repeats GlazeWM queued meanwhile come after it.
        var since = _lastChange is { } done && (previous is null || done > previous) ? done : previous;
        if ((visible || _closedBySignal) && since is { } before)
        {
            bool letGo = _lastKeyUp is { } up && up > before && up <= at;
            if (!letGo && at - before <= repeatDelay() + RepeatMargin) return Decision.Ignore;
        }

        _lastChange = at;
        _closedBySignal = visible;
        return visible ? Decision.Hide : Decision.Show;
    }
}
