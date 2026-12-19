namespace GlazeLauncher;

/// <summary>Aggregate positions for a single cohort. Unranked picks never count as misses.</summary>
internal readonly record struct RankCounts(int First, int Second, int Third, int Lower, int Unknown)
{
    public int TopThree => First + Second + Third;
    public int Known => TopThree + Lower;
    public int Total => Known + Unknown;
    public string FirstRate => Rate(First, Known);
    public string ThreeRate => Rate(TopThree, Known);
    public static string Rate(int count, int total) => total == 0 ? "—" : $"{count / (double)total:P0}";
    public string Breakdown => $"1st {First:N0}   ·   2nd {Second:N0}   ·   3rd {Third:N0}   ·   4th or lower {Lower:N0}   ·   Unknown {Unknown:N0}";

    public RankCounts Add(int rank) => rank switch
    {
        1 => this with { First = First + 1 },
        2 => this with { Second = Second + 1 },
        3 => this with { Third = Third + 1 },
        > 3 => this with { Lower = Lower + 1 },
        _ => this with { Unknown = Unknown + 1 }
    };
}

/// <summary>Shared by Settings and the text report. Never holds an identifier or a query.</summary>
internal sealed class RankingSummary
{
    public RankCounts Typed { get; private set; }
    public RankCounts Empty { get; private set; }
    public int Total => Typed.Total + Empty.Total;
    public string Period { get; private set; } = "";
    public int Settled { get; private set; }
    public long Extra { get; private set; }
    public string MeanExtra => Settled == 0 ? "—" : $"{(double)Extra / Settled:0.0}";
    public int Higher { get; private set; }
    public int Same { get; private set; }
    public int Lower { get; private set; }
    public int Paired => Higher + Same + Lower;
    public int Outside { get; private set; }
    public int LearnedFirst { get; private set; }
    public int LegacyFirst { get; private set; }
    public int LearnedThree { get; private set; }
    public int LegacyThree { get; private set; }
    public LeaderLoss Edits { get; private set; }
    public LeaderLoss Refreshes { get; private set; }

    public static RankingSummary Create(IReadOnlyList<PickRow> rows)
    {
        var s = new RankingSummary();
        if (rows.Count == 0) return s;
        static string Day(long ticks) => new DateTime(ticks, DateTimeKind.Utc).ToLocalTime().ToString("d MMM yyyy");
        string start = Day(rows.Min(r => r.Ticks)), end = Day(rows.Max(r => r.Ticks));
        s.Period = start == end ? start : $"{start} – {end}";
        foreach (var r in rows)
        {
            if (r.QueryLength == 0) { s.Empty = s.Empty.Add(r.Rank); continue; }
            s.Typed = s.Typed.Add(r.Rank);
            if (r.Rank == 1 && r.TopAt is > 0 and int at && at <= r.QueryLength)
            {
                s.Settled++;
                s.Extra += r.QueryLength - at;
            }
            if (!r.Learning || r.Rank < 1 || r.Evidence is not { LegacyRank: >= 0 } pair) continue;
            s.Edits += pair.Edits;
            s.Refreshes += pair.Refreshes;
            if (r.Rank == 1) s.LearnedFirst++;
            if (pair.LegacyRank == 1) s.LegacyFirst++;
            if (r.Rank <= 3) s.LearnedThree++;
            if (pair.LegacyRank is > 0 and <= 3) s.LegacyThree++;
            if (pair.LegacyRank == 0) s.Outside++;
            if (pair.LegacyRank == 0 || r.Rank < pair.LegacyRank) s.Higher++;
            else if (r.Rank == pair.LegacyRank) s.Same++;
            else s.Lower++;
        }
        return s;
    }
}
