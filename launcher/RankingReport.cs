using System.Text;

namespace GlazeLauncher;

/// <summary>
/// The first result after each search since the launcher opened (pure, so it's testable): at a pick, how many characters
/// had been typed when the picked result became first and stayed first, and how often the first result changed.
/// </summary>
internal sealed class TypingTrace
{
    private readonly List<(string Text, string? TopId)> _states = [];

    public void Reset() => _states.Clear();

    public void Add(string text, string? topId)
    {
        if (_states.Count > 0 && _states[^1] == (text, topId)) return;
        _states.Add((text, topId));
    }

    /// <summary>For a pick of <paramref name="pickedId"/> at <paramref name="finalText"/>: <c>TopAt</c> is the length of
    /// the shortest text, on the way to the final one, from which the pick was first without a break (null when it wasn't
    /// first at the end); <c>TopChanges</c> counts the times the first result changed on that way.</summary>
    public (int? TopAt, int TopChanges) For(string finalText, string pickedId)
    {
        // The way to the final text: the states after the last one that isn't a start of it (a deleted or other text).
        int from = _states.Count;
        while (from > 0 && finalText.StartsWith(_states[from - 1].Text, StringComparison.OrdinalIgnoreCase)) from--;
        int? topAt = null;
        for (int i = _states.Count - 1; i >= from && _states[i].TopId == pickedId; i--) topAt = _states[i].Text.Length;
        int changes = 0;
        string? previous = null;
        for (int i = from; i < _states.Count; i++)
        {
            if (_states[i].Text.Length == 0) continue;
            if (previous is not null && _states[i].TopId != previous) changes++;
            previous = _states[i].TopId;
        }
        return (topAt, changes);
    }
}

/// <summary>The pick log in numbers (<c>debug:ranking-report</c>): how often the pick was first, its mean rank, MRR, and
/// how many characters it took to get it first. For deciding whether the order's next stages are worth it.</summary>
internal static class RankingReport
{
    internal sealed record Metrics(int Picks, double TopRate, double MeanRank, double Mrr, double? MeanKeystrokes, double NeverFirstRate,
        double MeanTopChanges);

    /// <summary>Picks with a known rank; null when there are none.</summary>
    public static Metrics? Measure(IEnumerable<PickRow> rows)
    {
        var ranked = rows.Where(r => r.Rank > 0).ToList();
        if (ranked.Count == 0) return null;
        var typed = ranked.Where(r => r.QueryLength > 0).ToList();
        var reached = typed.Where(r => r.TopAt is not null).ToList();
        return new Metrics(
            ranked.Count,
            ranked.Count(r => r.Rank == 1) / (double)ranked.Count,
            ranked.Average(r => (double)r.Rank),
            ranked.Average(r => 1.0 / r.Rank),
            reached.Count == 0 ? null : reached.Average(r => (double)r.TopAt!.Value),
            typed.Count == 0 ? 0 : typed.Count(r => r.TopAt is null) / (double)typed.Count,
            typed.Count == 0 ? 0 : typed.Average(r => (double)r.TopChanges));
    }

    public static string Build(IReadOnlyList<PickRow> rows, DateTime now)
    {
        var text = new StringBuilder();
        text.AppendLine($"GlazeLauncher ranking report, {now.ToLocalTime():yyyy-MM-dd HH:mm}");
        text.AppendLine($"{rows.Count} picks in the log" + (rows.Count > 0
            ? $", {new DateTime(rows[0].Ticks, DateTimeKind.Utc).ToLocalTime():yyyy-MM-dd} to {new DateTime(rows[^1].Ticks, DateTimeKind.Utc).ToLocalTime():yyyy-MM-dd}"
            : ""));
        text.AppendLine("top-1 = picked at rank 1; MRR = mean of 1/rank; keys = characters typed when the pick became first for good;");
        text.AppendLine("No sustained first recorded = no final run at rank 1. Changes include refreshes.");
        text.AppendLine();
        var summary = RankingSummary.Create(rows);
        foreach (var (name, counts) in new[] { ("Typed", summary.Typed), ("Empty query", summary.Empty) })
            text.AppendLine($"{name} ({counts.Total})  top-1 {counts.FirstRate}  top-3 {counts.ThreeRate}  {counts.Breakdown}");
        text.AppendLine($"Characters after settling in first place (includes pastes)  {summary.MeanExtra} across {summary.Settled} picks");
        text.AppendLine($"Paired typed picks {summary.Paired}  higher with learning {summary.Higher}  same {summary.Same}  lower {summary.Lower}  outside previous list {summary.Outside}");
        text.AppendLine($"Paired top-1  learned {summary.LearnedFirst}  previous {summary.LegacyFirst}");
        text.AppendLine($"Paired top-3  learned {summary.LearnedThree}  previous {summary.LegacyThree}");
        foreach (var (name, moves) in new[] { ("Longer query", summary.Edits), ("Refresh", summary.Refreshes) })
            text.AppendLine($"{name} displaced first results  2–3 {moves.Near}  4+ {moves.Lower}  below cutoff {moves.Hidden}  absent {moves.Gone}");
        text.AppendLine();
        long week = (now - TimeSpan.FromDays(7)).Ticks;
        Line("All", rows);
        Line("Typed", rows.Where(r => r.QueryLength > 0));
        Line("Empty query", rows.Where(r => r.QueryLength == 0));
        Line("Last 7 days", rows.Where(r => r.Ticks >= week));
        Line("Before that", rows.Where(r => r.Ticks < week));
        Line("Learning on", rows.Where(r => r.Learning));
        Line("Learning off", rows.Where(r => !r.Learning));
        text.AppendLine();
        foreach (var group in rows.GroupBy(r => r.Kind).OrderByDescending(g => g.Count()))
            Line(PluginKinds.IsPlugin(group.Key) ? "Plugin" : group.Key.ToString(), group);
        return text.ToString();

        void Line(string name, IEnumerable<PickRow> subset)
        {
            if (Measure(subset) is not { } m) return;
            text.AppendLine($"{name,-14} {m.Picks,6} picks  top-1 {m.TopRate,6:P0}  mean rank {m.MeanRank,5:0.00}  MRR {m.Mrr,5:0.000}  "
                + $"keys {(m.MeanKeystrokes is { } k ? k.ToString("0.0") : "-"),4}  no sustained first recorded {m.NeverFirstRate,5:P0}  changes {m.MeanTopChanges,4:0.0}");
        }
    }
}
