namespace GlazeLauncher;

/// <summary>
/// One Segoe Fluent / MDL2 icon per action verb, so the same action looks the same on every kind of result.
/// </summary>
internal static class Glyphs
{
    public const string Open = "\uE8E5";
    public const string OpenNew = "\uE710";
    public const string Folder = "\uE838";
    public const string Location = "\uE838";
    public const string Switch = "\uE8A7";
    public const string Move = "\uE7C4";
    public const string Bring = "\uE896";
    public const string Monitor = "\uE7F4";
    public const string Admin = "\uE7EF";
    public const string Terminal = "\uE756";
    public const string Copy = "\uE8C8";
    public const string Close = "\uE8BB";
    public const string EndTask = "\uE71A";
    public const string Remove = "\uE74D";
    public const string Alias = "\uE8EC";
    public const string Pin = "\uE718";
    public const string Unpin = "\uE77A";
    public const string Info = "\uE946";
    public const string Web = "\uE774";
    public const string VsCode = "\uE943";
    public const string OpenWith = "\uE7AC";
    public const string Run = "\uE768";
    public const string Search = "\uE721";
    /// <summary>A running process (Processes, <c>&amp;</c>).</summary>
    public const string Process = "\uE9F5";
    /// <summary>A program's windows (Show its windows ›).</summary>
    public const string Windows = "\uE737";
}

/// <summary>The second-Enter texts: one wording everywhere ("Press ↵ again to …"; screen readers say "Enter").</summary>
internal static class ConfirmText
{
    /// <summary>"Press ↵ again to <paramref name="what"/>".</summary>
    public static string Again(string what) => "Press ↵ again to " + what;

    /// <summary>The armed text of an action without its own: "Press ↵ again: Title".</summary>
    public static string For(ResultAction action) => action.ConfirmTitle ?? "Press ↵ again: " + action.Title;
}
