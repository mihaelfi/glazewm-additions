namespace GlazeLauncher.Tests;

/// <summary>Workspace groups (11–19, 21–29, …), slot 0, and what a typed workspace number means.</summary>
public sealed class WorkspaceGroupsTests : IDisposable
{
    // Monitors listed in GlazeWM's order: right of the primary, the primary, left of the primary.
    private static readonly WmMonitor Right = TestData.Monitor(1920);
    private static readonly WmMonitor Primary = TestData.Monitor(0, focus: true);
    private static readonly WmMonitor Left = TestData.Monitor(-1920);
    private static readonly WmMonitor[] Monitors = [Right, Primary, Left];

    public WorkspaceGroupsTests() => WorkspaceGroups.LeftToRight = false;

    public void Dispose() => WorkspaceGroups.LeftToRight = false;

    [Fact]
    public void Primary_first_puts_the_primary_in_group_1_then_left_to_right()
    {
        Assert.Equal([1, 2, 0], WorkspaceGroups.Assign(Monitors));
    }

    [Fact]
    public void Left_to_right_orders_by_position_only()
    {
        WorkspaceGroups.LeftToRight = true;

        Assert.Equal([2, 1, 0], WorkspaceGroups.Assign(Monitors));
    }

    [Fact]
    public void Monitors_in_a_column_go_top_to_bottom()
    {
        WmMonitor[] monitors = [TestData.Monitor(1920, 1080), TestData.Monitor(0), TestData.Monitor(1920, 0)];

        Assert.Equal([1, 2, 0], WorkspaceGroups.Assign(monitors));
    }

    [Fact]
    public void At_most_six_groups()
    {
        var monitors = Enumerable.Range(0, 8).Select(i => TestData.Monitor(i * 1920)).ToList();

        Assert.Equal([0, 1, 2, 3, 4, 5], WorkspaceGroups.Assign(monitors));
    }

    [Fact]
    public void Group_of_a_monitor_follows_the_order()
    {
        var snapshot = new WmSnapshot(Monitors, [], []);

        Assert.Equal(1, WorkspaceGroups.GroupOf(snapshot, Primary));
        Assert.Equal(2, WorkspaceGroups.GroupOf(snapshot, Left));
        Assert.Equal(3, WorkspaceGroups.GroupOf(snapshot, Right));
        Assert.Equal(1, WorkspaceGroups.GroupOf(snapshot, null));
        Assert.Equal(1, WorkspaceGroups.GroupOf(snapshot, TestData.Monitor(9999)));

        WorkspaceGroups.LeftToRight = true;
        Assert.Equal(1, WorkspaceGroups.GroupOf(snapshot, Left));
        Assert.Equal(2, WorkspaceGroups.GroupOf(snapshot, Primary));
    }

    [Theory]
    [InlineData("23", true, 2, 3)]
    [InlineData("11", true, 1, 1)]
    [InlineData("10", true, 1, 0)]   // slot 0 (Alt+0)
    [InlineData("20", true, 2, 0)]
    [InlineData("69", true, 6, 9)]
    [InlineData("70", false, 0, 0)]  // no seventh group
    [InlineData("05", false, 0, 0)]
    [InlineData("1", false, 0, 0)]
    [InlineData("123", false, 0, 0)]
    [InlineData("ab", false, 0, 0)]
    public void Workspace_names_parse_into_group_and_slot(string name, bool ok, int group, int slot)
    {
        Assert.Equal(ok, WorkspaceGroups.TryParse(name, out int g, out int s));
        Assert.Equal((group, slot), (g, s));
    }

    [Fact]
    public void One_digit_is_a_slot_on_the_target_monitor_two_digits_are_literal()
    {
        var snapshot = TestData.TwoMonitors();

        Assert.Equal("13", snapshot.ResolveWorkspace("3"));        // GlazeWM's focused monitor, the primary
        Assert.Equal("10", snapshot.ResolveWorkspace("0"));
        Assert.Equal("23", snapshot.WithTarget(snapshot.Monitors[1]).ResolveWorkspace("3"));
        Assert.Equal("13", snapshot.WithTarget(snapshot.Monitors[1]).ResolveWorkspace("13"));
        Assert.Equal("13", snapshot.WithTarget(TestData.Monitor(5000)).ResolveWorkspace("3")); // unknown monitor: ignored
    }

    [Fact]
    public void Labels_come_from_GlazeWM_and_fall_back_to_the_name()
    {
        var snapshot = new WmSnapshot([Primary], [TestData.Workspace("11", focus: true, label: "Mail")], []);

        Assert.Equal("Mail", snapshot.LabelFor("11"));
        Assert.Equal("12", snapshot.LabelFor("12"));
        Assert.Equal("?", snapshot.LabelFor(null));
    }

    [Fact]
    public void The_focused_workspace_is_the_one_GlazeWM_focused()
    {
        var snapshot = TestData.TwoMonitors();

        Assert.Equal("11", snapshot.FocusedWorkspace?.Name);
        Assert.Same(snapshot.Monitors[0], snapshot.FocusedMonitor);
    }
}
