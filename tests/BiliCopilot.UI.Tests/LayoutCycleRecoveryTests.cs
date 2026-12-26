using BiliCopilot.UI.Toolkits;

public sealed class LayoutCycleRecoveryTests
{
    [Theory]
    [InlineData(false, "MomentPage")]
    [InlineData(true, null)]
    [InlineData(true, " ")]
    public void NoAccountOrNoSavedPageOffersManualRecovery(bool signedIn, string? page)
    {
        var recovery = new LayoutCycleRecovery();
        Assert.Equal(LayoutCycleAction.ShowRecovery, recovery.Begin(signedIn, [], () => page));
        Assert.Equal(LayoutCycleAction.Ignore, recovery.Begin(signedIn, [], () => page));
    }

    [Fact]
    public void SavedPageCanTriggerOneRestartEvenIfTheNextLaunchSavesANewPage()
    {
        var first = new LayoutCycleRecovery();
        Assert.Equal(LayoutCycleAction.ResetPageAndRestart, first.Begin(true, ["App.exe"], () => "MomentPage"));
        Assert.Equal(LayoutCycleAction.Ignore, first.Begin(true, ["App.exe"], () => "PopularPage"));

        var restarted = new LayoutCycleRecovery();
        Assert.Equal(LayoutCycleAction.ShowRecovery, restarted.Begin(true, ["App.exe", LayoutCycleRecovery.RestartArgument], () => "PopularPage"));

        var manualLaunch = new LayoutCycleRecovery();
        Assert.Equal(LayoutCycleAction.ResetPageAndRestart, manualLaunch.Begin(true, ["App.exe"], () => "VideoPartitionPage"));
    }
}
