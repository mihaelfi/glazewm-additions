namespace GlazeLauncher;

/// <summary>
/// Decides what a GlazeWM binding-mode signal does (pure, so it's testable). GlazeWM runs its keybinding on every key-down
/// its keyboard hook sees, keyboard auto-repeat included, and delivers them in bunches while it is busy (often right after
/// the launcher takes the focus). So one press of Alt+Space held past the keyboard's repeat delay, or one press whose
/// key-downs GlazeWM delivered late, sends two or more signals, sometimes 3 ms apart; toggling on each one closed the
/// launcher again at once. Only a new press toggles now:
/// <list type="bullet">
/// <item>no signal changes anything within <see cref="Settle"/> of a signal that opened or closed the launcher;</item>
/// <item>a signal that follows the previous one within the repeat delay plus <see cref="RepeatMargin"/> is the same key
/// still held, while the launcher is open or after a signal closed it, unless a key went up in the launcher in between
/// (the user let go and pressed again); a held key would have repeated by then, so a longer gap is a new press.</item>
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

    /// <summary>What the signal that arrived at <paramref name="at"/> does to a launcher that is or isn't
    /// <paramref name="visible"/>.</summary>
    public Decision OnSignal(DateTime at, bool visible)
    {
        var previous = _lastSignal;
        _lastSignal = at;
        if (_lastChange is { } changed && at - changed < Settle) return Decision.Ignore;

        // The same press goes on repeating whether it opened the launcher or closed it.
        if ((visible || _closedBySignal) && previous is { } before)
        {
            bool letGo = _lastKeyUp is { } up && up > before && up <= at;
            if (!letGo && at - before <= repeatDelay() + RepeatMargin) return Decision.Ignore;
        }

        _lastChange = at;
        _closedBySignal = visible;
        return visible ? Decision.Hide : Decision.Show;
    }
}
