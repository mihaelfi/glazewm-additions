namespace GlazeLauncher.Tests;

/// <summary>Review links (roadmap W6): reading the settings box and matching pages and folders. Example data is github.com.</summary>
public sealed class ReviewLinkTests
{
    [Fact]
    public void The_box_takes_one_address_and_folder_per_line_and_names_the_lines_it_cant_use()
    {
        var problems = new List<string>();
        var links = ReviewLink.Parse("""
            https://github.com/owner/repo/pull/ => C:\src\repo\

            github.com/owner/other => C:\src\other
            https://github.com/owner/other/pull/ => src\other
            https://github.com/owner/third/pull/  C:\src\third
            https://user:secret@github.com/owner/x/pull/ => C:\src\x
            https://github.com/owner/repo/pull/ => "C:\src\repo"
            """, problems);
        Assert.Equal([(@"https://github.com/owner/repo/pull/", @"C:\src\repo")], links.Select(l => (l.Url, l.Folder)));   // once
        Assert.Equal(4, problems.Count);
        Assert.Contains("line 3", problems[0]);          // no scheme
        Assert.Contains("full path", problems[1]);
        Assert.Contains("=>", problems[2]);
        Assert.Contains("line 6", problems[3]);          // a user name and password in the address
        Assert.Equal(@"https://github.com/owner/repo/pull/ => C:\src\repo", ReviewLink.Format(links));
    }

    [Theory]
    [InlineData("https://github.com/owner/repo/pull/42", true)]
    [InlineData("https://github.com/owner/repo/pull/42/files?diff=split#r1", true)]
    [InlineData("https://GitHub.com/Owner/Repo/pull/42", true)]     // host and path, any case
    [InlineData("https://github.com/owner/repo2/pull/42", false)]   // another repository
    [InlineData("https://github.com/owner/repo/pulls", false)]      // not under /pull/
    [InlineData("http://github.com/owner/repo/pull/42", false)]     // another scheme
    [InlineData("https://github.com:8443/owner/repo/pull/42", false)]
    [InlineData("https://gist.github.com/owner/repo/pull/42", false)]
    [InlineData("not a url", false)]
    public void A_page_is_under_the_links_address_at_a_whole_segment(string url, bool expected)
    {
        Assert.Equal(expected, ReviewLink.Matches(url, "https://github.com/owner/repo/pull/"));
    }

    [Fact]
    public void A_prefix_without_a_slash_still_ends_at_a_segment()
    {
        Assert.True(ReviewLink.Matches("https://github.com/owner/repo/pulls", "https://github.com/owner/repo"));
        Assert.True(ReviewLink.Matches("https://github.com/owner/repo", "https://github.com/owner/repo"));
        Assert.False(ReviewLink.Matches("https://github.com/owner/repo2/pull/1", "https://github.com/owner/repo"));
        Assert.True(ReviewLink.Matches("https://github.com/anything", "https://github.com/"));
    }

    [Theory]
    [InlineData(@"C:\src\repo", @"C:\src\repo", true)]
    [InlineData(@"c:\SRC\repo\", @"C:\src\repo", true)]
    [InlineData(@"C:\src\repo\frontend", @"C:\src\repo", true)]     // the editor on a subfolder of the checkout
    [InlineData(@"C:\src", @"C:\src\repo", true)]                   // on a folder that holds it
    [InlineData(@"C:\src\repo2", @"C:\src\repo", false)]
    [InlineData(@"D:\src\repo", @"C:\src\repo", false)]
    public void An_editor_folder_and_a_checkout_are_related_by_whole_segments(string editor, string checkout, bool expected) =>
        Assert.Equal(expected, ReviewLink.Related(editor, checkout));
}
