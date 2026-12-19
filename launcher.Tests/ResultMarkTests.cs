using System.Windows;

namespace GlazeLauncher.Tests;

public sealed class ResultMarkTests
{
    [Fact]
    public void All_provider_kinds_and_plugins_have_a_mark()
    {
        var item = TestData.Item("Sample");
        foreach (var kind in Enum.GetValues<ResultKind>())
        {
            item.Kind = kind;
            Assert.NotEqual(ResultTarget.Other, item.Target);
            Assert.NotNull(item.Mark);
        }
        item.Kind = (ResultKind)PluginKinds.For("sample:recent");
        Assert.Equal(ResultTarget.Plugin, item.Target);
        Assert.Equal("Plugin", item.SubtitleText.Text);
        Assert.Equal(Visibility.Visible, item.SubtitleVisibility);
        Assert.Equal("", item.Subtitle);
    }

    [Fact]
    public void Category_icons_are_shared_frozen_and_distinguishable_without_colour()
    {
        var labels = new HashSet<string>();
        var shapes = new HashSet<string>();
        foreach (var target in Enum.GetValues<ResultTarget>().Where(t => t != ResultTarget.Other))
        {
            var mark = Assert.IsType<ResultMark>(ResultMark.For(target));
            Assert.Same(mark, ResultMark.For(target));
            Assert.True(labels.Add(mark.Label));
            Assert.True(mark.Icon.IsFrozen);
            Assert.Equal(12, mark.Icon.Width);
            Assert.Equal(12, mark.Icon.Height);
            var drawing = Assert.IsType<System.Windows.Media.DrawingGroup>(mark.Icon.Drawing);
            var shape = Assert.IsType<System.Windows.Media.GeometryDrawing>(drawing.Children[1]).Geometry;
            Assert.True(shapes.Add(shape.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    [Fact]
    public void File_and_folder_marks_survive_browsing_and_typed_paths_have_their_own_mark()
    {
        var folder = FileSearchProvider.Item(@"C:\Work", "Work", true, null, null, browsable: false);
        var file = FileSearchProvider.Item(@"C:\Work\notes.txt", "notes.txt", false, null, null);
        Assert.Equal(ResultTarget.Folder, folder.Target);
        Assert.Equal(ResultTarget.File, file.Target);
        folder.Kind = ResultKind.File;
        Assert.Equal(ResultTarget.Folder, folder.Target);
        file.Kind = ResultKind.Path;
        Assert.Equal(ResultTarget.Path, file.Target);
    }

    [Fact]
    public void Navigation_and_header_rows_keep_their_existing_layout()
    {
        Assert.Null(ResultItem.Header("Apps").Mark);
        var link = new ResultItem { Id = "more", Title = "Show all", ScopeLink = SearchScope.Files, UsageKey = "", Actions = _ => [] };
        Assert.Null(link.Mark);
        Assert.Equal(Visibility.Collapsed, link.SubtitleVisibility);
        Assert.Equal(ResultTarget.Key, HelpSearch.KeysRow().Target);
        var choice = new ResultItem { Id = "ws", Title = "Workspace", WorkspaceChoice = true, UsageKey = "", Actions = _ => [] };
        Assert.Equal(ResultTarget.Workspace, choice.Target);
    }
}
