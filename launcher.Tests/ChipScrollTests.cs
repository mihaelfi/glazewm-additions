namespace GlazeLauncher.Tests;

public sealed class ChipScrollTests
{
    // A row 300 wide showing chips in content 800 wide (scrollable 0–500); the fade margin is 28.

    [Fact]
    public void A_row_that_fits_always_stays_at_the_start()
    {
        Assert.Equal(0, ChipScroll.OffsetToShow(left: 250, width: 40, offset: 0, viewport: 600, extent: 590));
        Assert.Equal(0, ChipScroll.OffsetToShow(250, 40, offset: 120, viewport: 600, extent: 600));
        Assert.Equal((false, false), ChipScroll.Hidden(0, 600, 590));
    }

    [Fact]
    public void A_chip_already_in_view_doesnt_move_the_row()
    {
        Assert.Equal(100, ChipScroll.OffsetToShow(left: 200, width: 50, offset: 100, viewport: 300, extent: 800));
    }

    [Fact]
    public void A_chip_past_the_right_edge_comes_in_with_the_margin()
    {
        // 600 + 60 + 28 − 300 = 388: the chip's right edge sits 28 left of the row's.
        Assert.Equal(388, ChipScroll.OffsetToShow(left: 600, width: 60, offset: 0, viewport: 300, extent: 800));
        // The last chip: clamped to the end, no gap beyond the content.
        Assert.Equal(500, ChipScroll.OffsetToShow(left: 740, width: 60, offset: 0, viewport: 300, extent: 800));
    }

    [Fact]
    public void A_chip_past_the_left_edge_comes_in_with_the_margin_and_the_first_one_goes_to_the_start()
    {
        Assert.Equal(172, ChipScroll.OffsetToShow(left: 200, width: 50, offset: 400, viewport: 300, extent: 800));
        Assert.Equal(0, ChipScroll.OffsetToShow(left: 0, width: 40, offset: 400, viewport: 300, extent: 800));
    }

    [Fact]
    public void A_chip_wider_than_the_room_shows_its_start()
    {
        Assert.Equal(372, ChipScroll.OffsetToShow(left: 400, width: 280, offset: 0, viewport: 300, extent: 800));
    }

    [Fact]
    public void Hints_show_only_on_a_side_with_hidden_chips()
    {
        Assert.Equal((false, true), ChipScroll.Hidden(0, 300, 800));
        Assert.Equal((true, true), ChipScroll.Hidden(200, 300, 800));
        Assert.Equal((true, false), ChipScroll.Hidden(500, 300, 800));
    }

    [Fact]
    public void The_wheel_scrolls_a_step_per_notch_within_the_range()
    {
        Assert.Equal(60, ChipScroll.AfterWheel(0, -120, 300, 800));    // towards the user: further right
        Assert.Equal(40, ChipScroll.AfterWheel(100, 120, 300, 800));
        Assert.Equal(0, ChipScroll.AfterWheel(30, 240, 300, 800));
        Assert.Equal(500, ChipScroll.AfterWheel(480, -360, 300, 800));
        Assert.Equal(0, ChipScroll.AfterWheel(0, -120, 600, 590));     // nothing to scroll
    }
}
