namespace GlazeLauncher;

/// <summary>One line of the overlay: the keys pressed, the entry's other keys, its description, its tag, how many times
/// in a row it was pressed, and what it did (once known).</summary>
internal sealed class PresentLine
{
    public required int Id { get; init; }
    /// <summary>The keys pressed, as keycaps; empty for a notice ("Present mode on").</summary>
    public required IReadOnlyList<string> Keys { get; init; }
    /// <summary>The entry's other combinations, each as keycaps.</summary>
    public required IReadOnlyList<IReadOnlyList<string>> Also { get; init; }
    public required string Title { get; init; }
    /// <summary>"GlazeWM", "Launcher" or "Windows".</summary>
    public required string Source { get; init; }
    /// <summary>The binding mode the key belongs to ("resize"), or null.</summary>
    public string? Mode { get; init; }
    public PresentHit? Hit { get; init; }
    public int Count { get; set; } = 1;
    public string? Outcome { get; set; }
}

/// <summary>
/// The overlay's lines, oldest first, newest last, at most <see cref="MaxLines"/>: a new key adds a line at the bottom and
/// the oldest rolls out of the top. The same key again (same entry, same keys) while its line is the newest counts up
/// (×2, ×3…) instead. After <c>presentMode.idleSeconds</c> without a key the controller fades the lines and
/// <see cref="Clear"/>s them, so the next press starts again at ×1. Pure; the caller passes the time.
/// </summary>
internal sealed class LineQueue(int maxLines)
{
    private readonly List<PresentLine> _lines = [];
    private int _nextId;
    private int _max = Math.Max(1, maxLines);

    public IReadOnlyList<PresentLine> Lines => _lines;

    public int MaxLines
    {
        get => _max;
        set
        {
            _max = Math.Max(1, value);
            while (_lines.Count > _max) _lines.RemoveAt(0);
        }
    }

    /// <summary>When the last line was added or counted up (the caller's clock, ms).</summary>
    public long LastActivity { get; private set; }

    /// <summary>Adds a press: <c>Repeated</c> when it counted up the newest line; <c>Dropped</c> is the line that rolled
    /// out of the top, if any.</summary>
    public (PresentLine Line, bool Repeated, PresentLine? Dropped) Push(PresentHit hit, long now)
    {
        LastActivity = now;
        if (_lines.Count > 0 && _lines[^1].Hit is { } newest && newest.SameAs(hit))
        {
            _lines[^1].Count++;
            return (_lines[^1], true, null);
        }
        var line = new PresentLine
        {
            Id = ++_nextId,
            Keys = hit.Pressed.Keys,
            Also = hit.Also.Select(c => c.Keys).ToList(),
            Title = hit.Title,
            Source = hit.Entry.Source.ToString(),
            Mode = hit.Entry.Mode,
            Hit = hit,
        };
        return (line, false, Append(line));
    }

    /// <summary>A line without keys ("Present mode on"); never counted up.</summary>
    public (PresentLine Line, PresentLine? Dropped) Notice(string title, long now)
    {
        LastActivity = now;
        var line = new PresentLine { Id = ++_nextId, Keys = [], Also = [], Title = title, Source = nameof(PresentSource.Launcher) };
        return (line, Append(line));
    }

    private PresentLine? Append(PresentLine line)
    {
        _lines.Add(line);
        if (_lines.Count <= _max) return null;
        var dropped = _lines[0];
        _lines.RemoveAt(0);
        return dropped;
    }

    /// <summary>No key for <paramref name="idleMs"/> while lines show: time to fade them.</summary>
    public bool IsIdle(long now, long idleMs) => _lines.Count > 0 && now - LastActivity >= idleMs;

    public void Clear() => _lines.Clear();
}

/// <summary>
/// Present mode's best-effort outcome ("→ workspace 13", "→ Firefox"): after a key that's expected to change something,
/// the next GlazeWM snapshot within <see cref="WindowMs"/> is compared with the one from the moment of the key. Only the
/// newest key's outcome is looked for; a later key replaces it, and a late or unrelated change is ignored. App names
/// only, never window titles (they may hold private text). Pure; the caller passes the time.
/// </summary>
internal sealed class OutcomeTracker(long windowMs = OutcomeTracker.DefaultWindowMs)
{
    public const long DefaultWindowMs = 500;

    private sealed record Pending(int LineId, PresentOutcome Kind, long FocusedHandle, string? WindowWorkspace,
        string? FocusedWorkspace, long At);

    private Pending? _pending;

    public long WindowMs => windowMs;

    public bool Waiting => _pending is not null;

    /// <summary>Starts looking for <paramref name="lineId"/>'s outcome (or stops looking, for <see cref="PresentOutcome.None"/>).</summary>
    public void Expect(int lineId, PresentOutcome kind, WmSnapshot before, long now)
    {
        if (kind == PresentOutcome.None) { _pending = null; return; }
        var focused = before.Windows.FirstOrDefault(w => w.HasFocus);
        _pending = new Pending(lineId, kind, focused?.Handle ?? 0, focused?.WorkspaceName, before.FocusedWorkspace?.Name, now);
    }

    public void Cancel() => _pending = null;

    /// <summary>A fresh snapshot: the outcome, if this is the change the key made.</summary>
    public (int LineId, string Text)? OnSnapshot(WmSnapshot after, long now, Func<WmWindow, string> appName)
    {
        if (_pending is not { } p) return null;
        if (now - p.At > windowMs) { _pending = null; return null; }
        string? text = p.Kind switch
        {
            PresentOutcome.Workspace => WorkspaceChange(p, after),
            PresentOutcome.FocusWindow => after.Windows.FirstOrDefault(w => w.HasFocus) is { } focused
                ? focused.Handle != p.FocusedHandle ? appName(focused) : null
                : WorkspaceChange(p, after),
            PresentOutcome.MoveWindow => after.Windows.FirstOrDefault(w => w.Handle == p.FocusedHandle && p.FocusedHandle != 0) is { } moved
                && moved.WorkspaceName is { } ws && ws != p.WindowWorkspace
                    ? $"{appName(moved)} → workspace {after.LabelFor(ws)}" : null,
            _ => null,
        };
        if (text is null) return null;
        _pending = null;
        return (p.LineId, text);
    }

    /// <summary>The launcher ran a result after an Enter key: <paramref name="text"/> is what may be shown (the caller
    /// passes null for results whose names stay private).</summary>
    public (int LineId, string Text)? OnLauncherRun(string? text, long now)
    {
        if (_pending is not { Kind: PresentOutcome.LauncherRun } p) return null;
        _pending = null;
        if (now - p.At > windowMs || string.IsNullOrWhiteSpace(text)) return null;
        return (p.LineId, text);
    }

    private static string? WorkspaceChange(Pending p, WmSnapshot after) =>
        after.FocusedWorkspace?.Name is { } name && name != p.FocusedWorkspace ? $"workspace {after.LabelFor(name)}" : null;
}
