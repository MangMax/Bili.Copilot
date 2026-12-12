using BiliCopilot.UI.Controls.Components;

public sealed class CenteredHeaderPanelTests
{
    [Theory]
    [InlineData(1408, 446, 32, false)]
    [InlineData(1092, 446, 32, false)]
    [InlineData(1091, 446, 32, true)]
    [InlineData(360, 300, 72, true)]
    public void BatchModePreservesMidpointAndFitsActions(double width, double actionWidth, double actionHeight, bool wraps)
    {
        var title = new LayoutChild(0, 28, 20);
        var tabs = new LayoutChild(1, 176, 38);
        var normal = new LayoutChild(2, 76, 32);
        var batch = new LayoutChild(2, actionWidth, actionHeight) { Visibility = Visibility.Collapsed };
        var panel = new CenteredHeaderPanel { Children = { title, tabs, normal, batch } };
        panel.Layout(width);
        Assert.Equal(width / 2, tabs.Slot.X + tabs.Slot.Width / 2);

        normal.Visibility = Visibility.Collapsed;
        batch.Visibility = Visibility.Visible;
        var size = panel.Layout(width);
        Assert.Equal(width / 2, tabs.Slot.X + tabs.Slot.Width / 2);
        Assert.True(title.Slot.X + title.Slot.Width <= tabs.Slot.X);
        Assert.Equal(width, batch.Slot.X + batch.Slot.Width);
        Assert.True(batch.Slot.Y + batch.Slot.Height <= size.Height);
        Assert.Equal(wraps, batch.Slot.Y >= tabs.Slot.Y + tabs.Slot.Height);
        if (!wraps) Assert.True(tabs.Slot.X + tabs.Slot.Width <= batch.Slot.X);
    }

    [Fact]
    public void LongPartitionListGetsSymmetricScrollableViewport()
    {
        var tabs = new LayoutChild(1, 1600, 38);
        var panel = new CenteredHeaderPanel { Children = { new(0, 104, 24), tabs, new(2, 200, 32) } };
        Assert.Equal(56, panel.Layout(900).Height);
        Assert.Equal(476, tabs.DesiredSize.Width);
        Assert.Equal(450, tabs.Slot.X + tabs.Slot.Width / 2);
    }
}
