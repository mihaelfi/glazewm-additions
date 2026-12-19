namespace GlazeLauncher;

/// <summary>Where the previous first result went on a change of leader.</summary>
internal readonly record struct LeaderLoss(int Near, int Lower, int Hidden, int Gone)
{
    public static LeaderLoss operator +(LeaderLoss a, LeaderLoss b) =>
        new(a.Near + b.Near, a.Lower + b.Lower, a.Hidden + b.Hidden, a.Gone + b.Gone);
}

// A zero legacy rank means outside the displayed list. No evidence means no paired observation.
internal sealed record PickEvidence(int LegacyRank, LeaderLoss Edits, LeaderLoss Refreshes);

/// <summary>One uninterrupted prefix, in memory only. Only counts and the picked rank leave this object.</summary>
internal sealed class RankingSession
{
    private readonly TypingTrace _trace = new();
    private string _text = "";
    private SearchScope _scope;
    private string? _first, _legacyTop, _legacyAlternative;
    private LeaderLoss _edits, _refreshes;
    private readonly Dictionary<string, int> _legacyRanks = new(StringComparer.Ordinal);

    public void Reset()
    {
        _text = "";
        _first = _legacyTop = _legacyAlternative = null;
        _edits = _refreshes = default;
        _trace.Reset();
        _legacyRanks.Clear();
    }

    public TopHold Begin(string text, SearchScope scope, bool hard)
    {
        if (scope != _scope || !text.StartsWith(_text, StringComparison.OrdinalIgnoreCase)) Reset();
        _scope = scope;
        return TopHold.For(text.Length == _text.Length, hard, _legacyTop, _text, text, true, _legacyAlternative);
    }

    private static bool Public(ResultItem row) =>
        !row.NoHistory && !(row.Kind is { } kind && Ranking.IsPrivate(kind));

    public void Observe(string text, List<ResultItem> live, List<ResultItem> legacy, string? legacyTop,
        string? legacyAlternative, Func<string, bool> candidateExists)
    {
        var first = live.FirstOrDefault(NumberedResults.IsPick);
        if (first is not null && !Public(first)) { Reset(); return; }
        if (_first is { } old && first?.Is(old) != true)
        {
            int position = 0;
            bool found = false;
            foreach (var row in live)
            {
                if (!NumberedResults.IsPick(row)) continue;
                position++;
                if (row.Is(old)) { found = true; break; }
            }
            var change = found
                ? position <= 3 ? new LeaderLoss(1, 0, 0, 0) : new LeaderLoss(0, 1, 0, 0)
                : candidateExists(old) ? new LeaderLoss(0, 0, 1, 0) : new LeaderLoss(0, 0, 0, 1);
            if (text.Length == _text.Length) _refreshes += change;
            else _edits += change;
        }
        _text = text;
        _first = first?.Id;
        _trace.Add(text, _first);
        _legacyRanks.Clear();
        _legacyTop = _legacyAlternative = null;
        int rank = 0;
        foreach (var row in legacy)
        {
            if (!NumberedResults.IsPick(row)) continue;
            rank++;
            if (!Public(row)) continue;
            _legacyRanks.TryAdd(row.Id, rank);
            if (row.Id == legacyTop) _legacyTop = row.Id;
            if (row.Id == legacyAlternative) _legacyAlternative = row.Id;
        }
    }

    public PickContext Pick(string text, SearchScope scope, ResultItem item, int rank, int candidates)
    {
        if (_text.Length == 0 || text != _text || !Public(item))
            return new(text, scope, rank, candidates);
        var (at, changes) = _trace.For(text, item.Id);
        return new(text, scope, rank, candidates, at, changes,
            new PickEvidence(_legacyRanks.GetValueOrDefault(item.Id), _edits, _refreshes));
    }
}
