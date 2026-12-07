using System.Windows;
using System.Windows.Media.Animation;

namespace GlazeLauncher;

/// <summary>
/// The launcher's motion switch: animations run only while Windows' "Show animations" is on and the launcher's
/// <c>accessibility.reduceMotion</c> is off. With motion off, an animation still lasts as long (so its
/// <see cref="Timeline.Completed"/> handlers run when they did before), but its value jumps to the end at once.
/// </summary>
internal static class Motion
{
    public static bool On(LauncherSettings? settings) =>
        SystemParameters.ClientAreaAnimation && !(settings?.Accessibility.ReduceMotion ?? false);

    /// <summary>From <paramref name="from"/> (null: the current value) to <paramref name="to"/> over
    /// <paramref name="duration"/>; with <paramref name="on"/> false, at <paramref name="to"/> from the start.</summary>
    public static AnimationTimeline To(double to, Duration duration, bool on, IEasingFunction? easing = null, double? from = null) =>
        on ? new DoubleAnimation { From = from, To = to, Duration = duration, EasingFunction = easing } : Hold(to, to, duration);

    /// <summary>No motion: <paramref name="shown"/> for <paramref name="duration"/>, then <paramref name="end"/> (a click
    /// ring that stays still for its life, then goes).</summary>
    public static AnimationTimeline Hold(double shown, double end, Duration duration)
    {
        var steps = new DoubleAnimationUsingKeyFrames { Duration = duration };
        steps.KeyFrames.Add(new DiscreteDoubleKeyFrame(shown, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        if (end != shown && duration.HasTimeSpan) steps.KeyFrames.Add(new DiscreteDoubleKeyFrame(end, KeyTime.FromTimeSpan(duration.TimeSpan)));
        return steps;
    }
}
