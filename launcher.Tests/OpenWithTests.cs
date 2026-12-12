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

    private static readonly (string Name, string Exe)[] Apps =
    [
        ("Visual Studio Code", @"C:\Users\me\AppData\Local\Programs\Microsoft VS Code\Code.exe"),
        ("Notepad", @"C:\Windows\System32\notepad.exe"),
        ("Visual Studio 2022", @"C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe"),
        ("Rider 2025.3", @"C:\Users\me\AppData\Local\Programs\Rider\bin\rider64.exe"),
        ("Visual Studio 2019", @"C:\Program Files (x86)\Microsoft Visual Studio\2019\Professional\Common7\IDE\devenv.exe"),
        ("Visual Studio 2022 (copy)", @"C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe"),
    ];

    [Fact]
    public void A_solution_lists_Visual_Studio_Rider_and_VS_Code_when_installed()
    {
        Assert.True(new LauncherSettings().OpenWithSolutionIdes);
        var ides = OpenWith.SolutionIdes(".sln", Apps);
        Assert.Equal(["Visual Studio 2019", "Visual Studio 2022", "Rider 2025.3", "Visual Studio Code"], ides.Select(i => i.Name));
        Assert.Equal(OpenWithRule.DefaultArguments, ides[1].Arguments);                 // the solution itself
        Assert.Equal("\"{folder}\"", ides[3].Arguments);                                 // VS Code: its folder
        Assert.Equal(@"D:\src\app", OpenWith.Expand(ides[3].Arguments, @"D:\src\app\App.sln").Trim('"'));

        Assert.Equal(4, OpenWith.SolutionIdes(".SLNX", Apps).Count);
        Assert.Empty(OpenWith.SolutionIdes(".csproj", Apps));
        Assert.Empty(OpenWith.SolutionIdes(".sln", [("Notepad", @"C:\Windows\System32\notepad.exe")]));   // none installed
    }

    [Fact]
    public void A_folder_lists_VS_Code_Rider_and_Visual_Studio_once_each_in_that_order()
    {
        var editors = OpenWith.FolderEditors([.. Apps, ("VS Code", @"C:\Users\me\AppData\Local\Programs\Microsoft VS Code\Code.exe")]);
        Assert.Equal(["Visual Studio Code", "Rider 2025.3", "Visual Studio 2019", "Visual Studio 2022"], editors.Select(e => e.Name));
        Assert.Empty(OpenWith.FolderEditors([("Notepad", @"C:\Windows\System32\notepad.exe")]));
    }

    [Fact]
    public void Folders_get_Open_folder_with_when_the_launcher_has_its_Open_with()
    {
        using var dir = new TempDir();
        try
        {
            OpenWith.Shared = null;
            Assert.DoesNotContain(ActionKits.Folder(@"D:\Projects"), a => a.Id == "folder.openWith");
            OpenWith.Shared = new OpenWith(TestData.Settings(dir), TestData.Shell(), new IndexClient());
            var folder = ActionKits.Folder(@"D:\Projects");
            Assert.Equal("folder.openWith", folder[1].Id);
            Assert.NotNull(folder[1].Children);
            Assert.True(folder[1].Flags.HasFlag(ActionFlags.NoShortcuts));
            Assert.Empty(ActionKits.FolderWith("Projects"));   // only full paths
        }
        finally { OpenWith.Shared = null; }
    }
}
