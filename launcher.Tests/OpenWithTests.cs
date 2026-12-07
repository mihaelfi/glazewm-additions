namespace GlazeLauncher.Tests;

/// <summary>Open with › Choose an app…: ranking and grouping indexed copies of the same program.</summary>
public sealed class OpenWithTests
{
    private static readonly string[] Preferred =
        [@"C:\Program Files\", @"C:\Program Files (x86)\", @"C:\Users\me\AppData\Local\Programs\", @"C:\Windows|", @"C:\Windows\System32|"];

    [Fact]
    public void Program_Files_the_users_programs_and_Windows_itself_come_first()
    {
        Assert.Equal(0, OpenWith.ExeRank(@"C:\Program Files\Notepad++\notepad++.exe", Preferred));
        Assert.Equal(0, OpenWith.ExeRank(@"C:\Program Files (x86)\Tool\tool.exe", Preferred));
        Assert.Equal(0, OpenWith.ExeRank(@"C:\Users\me\AppData\Local\Programs\Microsoft VS Code\Code.exe", Preferred));
        Assert.Equal(0, OpenWith.ExeRank(@"c:\windows\notepad.exe", Preferred));
        Assert.Equal(0, OpenWith.ExeRank(@"C:\Windows\System32\notepad.exe", Preferred));
        // Deeper in Windows (side-by-side copies), a Wine prefix, a build output: later.
        Assert.Equal(1, OpenWith.ExeRank(@"C:\Windows\WinSxS\amd64_notepad\notepad.exe", Preferred));
        Assert.Equal(1, OpenWith.ExeRank(@"D:\games\wine\drive_c\windows\notepad.exe", Preferred));
        Assert.Equal(1, OpenWith.ExeRank(@"C:\Program FilesX\a.exe", Preferred));
    }

    [Fact]
    public void Copies_of_one_program_share_a_row_with_the_best_placed_copy_on_it()
    {
        var list = new List<OpenWith.Candidate>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string[] hits =
        [
            @"D:\wine\a\drive_c\windows\notepad.exe", @"D:\wine\b\drive_c\windows\notepad.exe", @"D:\src\notepadish\bin\notepadish.exe",
            @"C:\Windows\WinSxS\x\notepad.exe", @"C:\Windows\notepad.exe", @"C:\Program Files\Notepad++\notepad++.exe",
        ];
        OpenWith.GroupCopies(list, seen, hits, Preferred, max: 8);

        Assert.Equal(["notepad", "notepad++", "notepadish"], list.Select(c => c.Name));
        var notepad = list[0];
        Assert.Equal(@"C:\Windows\notepad.exe", notepad.Exe);
        // The rest by place, then the shorter path, then the index's order.
        Assert.Equal([@"C:\Windows\WinSxS\x\notepad.exe", @"D:\wine\a\drive_c\windows\notepad.exe", @"D:\wine\b\drive_c\windows\notepad.exe"],
            notepad.Copies);
        Assert.Equal(@"C:\Windows\notepad.exe · 3 more copies", OpenWith.CandidateDetail(notepad));
        Assert.Equal(@"C:\Program Files\Notepad++\notepad++.exe", OpenWith.CandidateDetail(list[1]));
    }

    [Fact]
    public void Copies_of_an_apps_program_go_under_the_app_and_the_row_limit_holds()
    {
        var list = new List<OpenWith.Candidate> { new("Notepad", @"C:\Windows\System32\notepad.exe") };
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\Windows\System32\notepad.exe" };
        OpenWith.GroupCopies(list, seen,
            [@"C:\Windows\System32\notepad.exe", @"D:\wine\drive_c\windows\notepad.exe", @"D:\x\one.exe", @"D:\x\two.exe"], Preferred, max: 2);

        Assert.Equal(["Notepad", "one"], list.Select(c => c.Name));                     // two is past the limit
        Assert.Equal([@"D:\wine\drive_c\windows\notepad.exe"], list[0].Copies);         // the app's own exe isn't repeated
        Assert.Equal(@"C:\Windows\System32\notepad.exe · 1 more copy", OpenWith.CandidateDetail(list[0]));
    }
}
