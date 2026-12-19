namespace GlazeLauncher;

/// <summary>
/// The first-run tip (<c>home.keysTip</c>): one row on top of the home screen, "F1 is Help, Ctrl+K acts on a
/// result". It never takes the first selection, so Enter on the home screen still runs the first recent item. Using
/// either key (or Enter on the tip, which opens the Keys scope) or its "Hide this tip" action turns the setting off;
/// Settings › Home screen turns it back on.
/// </summary>
internal sealed class KeysTipSearchProvider(Func<bool> shown, Action dismiss) : ISearchProvider
{
    public const string Id = "tip:keys";
    public const string Title = "Tip: F1 is Help (every key, and what the launcher can do), Ctrl+K acts on a result";

    public int Priority => 0;
    public ResultKind Kind => ResultKind.Workspace;

    public IEnumerable<ProviderResult> Search(SearchContext context)
    {
        if (context.Scope != SearchScope.All || !context.IsHome || context.Query.WorkspaceToken is not null || !shown()) yield break;
        yield return new ProviderResult(Item(dismiss), default, Pinned: true);
    }

    internal static ResultItem Item(Action dismiss) => new()
    {
        Target = ResultTarget.Key,
        Id = Id,
        Title = Title,
        Subtitle = "↵ shows the keys · shown until you use one of them",
        Glyph = "\uE82F",
        UsageKey = "",
        ScopeLink = SearchScope.Keys,
        NotDefault = true,
        Actions = _ =>
        [
            new ResultAction("Hide this tip", "\uE711", () => { dismiss(); return Task.CompletedTask; },
                Flags: ActionFlags.NoUsage | ActionFlags.KeepOpen, ThenQuery: "",
                Detail: "Settings › Home screen shows it again"),
        ],
    };
}
