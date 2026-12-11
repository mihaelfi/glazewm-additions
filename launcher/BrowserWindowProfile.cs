using System.Windows.Media;

namespace GlazeLauncher;

/// <summary>Which browser profile a window belongs to, and whether it's a private (InPrivate / Incognito) window.</summary>
/// <param name="Directory">The profile's folder ("Default", "Profile 1"); null when it couldn't be told.</param>
/// <param name="Name">The profile's shown name ("Work"); null when unknown.</param>
/// <param name="MultipleProfiles">The browser has more than one profile (rows then name it).</param>
internal sealed record WindowProfile(string? Directory, string? Name, bool IsPrivate, bool MultipleProfiles = false,
    ImageSource? Avatar = null)
{
    public static readonly WindowProfile Unknown = new(null, null, false);

    /// <summary>The profile or the private state is known: it never changes for a window's lifetime.</summary>
    public bool Settled => Directory is not null || IsPrivate;

    /// <summary>What rows say about the window after the browser's name: "Work" (when the browser has several profiles),
    /// "InPrivate" / "Incognito", or null.</summary>
    public string? Label(BrowserProfile browser) =>
        IsPrivate ? PrivateWord(browser) : MultipleProfiles ? Name : null;

    public static string PrivateWord(BrowserProfile browser) => browser.Name == "Edge" ? "InPrivate" : "Incognito";
}

/// <summary>
/// Tells a browser window's profile apart without an extension. All of a Chromium browser's profiles share one process,
/// so the process command line can't; the window says it instead. Edge puts the profile in the window title
/// ("Inbox - Work - Microsoft​ Edge"); Chrome in the window's accessible name ("Inbox - Google Chrome - Work"); both name
/// it on the profile button ("Work Profile"). A browser with one profile needs none of that. Private windows say
/// "InPrivate" or "Incognito" in the same places. Pure: the reader passes the texts in.
/// </summary>
internal static class BrowserWindowProfiles
{
    private static readonly string[] Brands = ["Microsoft Edge", "Google Chrome", "Chrome", "Edge", "Chromium"];
    private static readonly string[] PrivateWords = ["InPrivate", "Incognito"];
    private static readonly string[] TitleSeparators = [" - ", " – ", " — "];

    /// <param name="texts">The window's title and accessible name (either may be null).</param>
    /// <param name="avatar">The profile button's accessible name, when it was read.</param>
    public static WindowProfile Identify(IReadOnlyList<BrowserProfileFolder> profiles, IEnumerable<string?> texts, string? avatar = null)
    {
        var titles = texts.Where(text => !string.IsNullOrWhiteSpace(text)).Select(text => Clean(text!)).ToList();
        bool many = profiles.Count > 1;
        bool isPrivate = titles.Any(title => Segments(title).Skip(1).Any(MentionsPrivate)) || avatar is not null && MentionsPrivate(avatar);
        if (isPrivate) return new WindowProfile(null, null, true, many);
        if (profiles.Count == 1) return new WindowProfile(profiles[0].Directory, profiles[0].Name, false);
        if (profiles.Count == 0) return WindowProfile.Unknown;

        foreach (var title in titles)
            if (FromTitle(profiles, title) is { } profile) return new WindowProfile(profile.Directory, profile.Name, false, many);
        if (avatar is not null && FromAvatar(profiles, Clean(avatar)) is { } byAvatar)
            return new WindowProfile(byAvatar.Directory, byAvatar.Name, false, many);
        return WindowProfile.Unknown with { MultipleProfiles = many };
    }

    /// <summary>The profile named by the last segment before or after the browser's name; never the first segment (the
    /// page's own title, which may happen to be a profile's name).</summary>
    private static BrowserProfileFolder? FromTitle(IReadOnlyList<BrowserProfileFolder> profiles, string title)
    {
        var segments = Segments(title);
        int brand = segments.FindLastIndex(IsBrand);
        if (brand < 1) return null;
        bool edge = segments[brand].StartsWith("Microsoft Edge", StringComparison.OrdinalIgnoreCase)
            || segments[brand].Equals("Edge", StringComparison.OrdinalIgnoreCase);
        int index = edge && brand == segments.Count - 1 ? brand - 1 : brand + 1;
        return index >= 1 && index < segments.Count
            ? Single(profiles, profile => profile.AllNames.Any(name => string.Equals(name, segments[index], StringComparison.OrdinalIgnoreCase)))
            : null;
    }

    /// <summary>The profile whose name is in the button's name as whole words ("Work Profile", "Profile 1, Work").</summary>
    private static BrowserProfileFolder? FromAvatar(IReadOnlyList<BrowserProfileFolder> profiles, string avatar) =>
        Single(profiles, profile => profile.AllNames.Any(name => ContainsWord(avatar, name)));

    private static BrowserProfileFolder? Single(IReadOnlyList<BrowserProfileFolder> profiles, Func<BrowserProfileFolder, bool> matches)
    {
        BrowserProfileFolder? found = null;
        foreach (var profile in profiles)
        {
            if (!matches(profile)) continue;
            if (found is not null) return null; // two profiles answer to it: can't tell
            found = profile;
        }
        return found;
    }

    private static List<string> Segments(string title) =>
        title.Split(TitleSeparators, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();

    private static bool IsBrand(string segment)
    {
        // "Google Chrome (Incognito)", "Microsoft Edge Beta"
        var text = segment.Trim('[', ']', ' ');
        return Brands.Any(brand => text.Equals(brand, StringComparison.OrdinalIgnoreCase)
            || text.StartsWith(brand + " (", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith(brand + " Beta", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith(brand + " Dev", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith(brand + " Canary", StringComparison.OrdinalIgnoreCase));
    }

    private static bool MentionsPrivate(string text) => PrivateWords.Any(word => ContainsWord(text, word));

    private static bool ContainsWord(string text, string word)
    {
        if (word.Length == 0) return false;
        for (int at = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); at >= 0;
             at = text.IndexOf(word, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            bool startOk = at == 0 || !char.IsLetterOrDigit(text[at - 1]);
            int end = at + word.Length;
            bool endOk = end == text.Length || !char.IsLetterOrDigit(text[end]);
            if (startOk && endOk) return true;
        }
        return false;
    }

    /// <summary>Edge writes "Microsoft\u200B Edge"; zero-width characters are dropped before matching.</summary>
    private static string Clean(string text) =>
        string.Concat(text.Where(c => c is not ('\u200B' or '\u200C' or '\u200D' or '\u2060' or '\uFEFF'))).Trim();
}
