using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 丢帧窗口判定（#264）：连续 10 个有效秒级间隔，丢帧率+音画偏移定超载。
/// </summary>
public sealed class AdaptiveDeviceWindowTests
{
    private static AdaptiveDeviceSample Healthy(long drops, double avsync, double fps = 30, double cacheSeconds = 10)
        => new(new AdaptiveDeviceReading(drops, avsync, fps, "d3d11va"), 1, cacheSeconds);

    private static void FeedWindow(AdaptiveDeviceWindow window, int seconds, Func<int, AdaptiveDeviceSample> sample)
    {
        for (var i = 0; i < seconds; i++)
        {
            window.OnSample(TimeSpan.FromSeconds(i), sample(i));
        }
    }

    private static AdaptiveDeviceWindowResult? FeedUntilVerdict(AdaptiveDeviceWindow window, int seconds, Func<int, AdaptiveDeviceSample> sample)
    {
        AdaptiveDeviceWindowResult? result = null;
        for (var i = 0; i < seconds && result is null; i++)
        {
            result = window.OnSample(TimeSpan.FromSeconds(i), sample(i));
        }

        return result;
    }

    [Fact]
    public void CleanPlaybackProducesOkVerdict()
    {
        var window = new AdaptiveDeviceWindow();
        // 首个窗口前 5 秒为起播沉降期，窗口需要 10 个连续有效间隔。
        var result = FeedUntilVerdict(window, 25, i => Healthy(drops: 0, avsync: 0.02));
        Assert.NotNull(result);
        Assert.Equal(AdaptiveDeviceVerdict.Ok, result!.Value.Verdict);
    }

    [Fact]
    public void HeavyDropsWithPositiveAvsyncIsOverloaded()
    {
        var window = new AdaptiveDeviceWindow();
        // 每秒丢 2 帧（30fps 约 6.7%）且视频持续落后音频。
        var result = FeedUntilVerdict(window, 25, i => Healthy(drops: i * 2, avsync: 0.3 + i * 0.01));
        Assert.NotNull(result);
        Assert.Equal(AdaptiveDeviceVerdict.Overloaded, result!.Value.Verdict);
        Assert.True(result.Value.DropPercent >= 5);
    }

    [Fact]
    public void HeavyDropsWithoutAvsyncIsDisplayLimited()
    {
        var window = new AdaptiveDeviceWindow();
        var result = FeedUntilVerdict(window, 25, i => Healthy(drops: i * 2, avsync: 0.0));
        Assert.NotNull(result);
        Assert.Equal(AdaptiveDeviceVerdict.DisplayLimited, result!.Value.Verdict);
    }

    [Fact]
    public void PausedSamplesResetTheWindow()
    {
        var window = new AdaptiveDeviceWindow();
        FeedWindow(window, 5, i => Healthy(drops: i * 2, avsync: 0.3));
        window.OnSample(TimeSpan.FromSeconds(5), Healthy(10, 0.3) with { Paused = true });
        var result = FeedUntilVerdict(window, 0, i => Healthy(0, 0.3));
        Assert.Null(result);
    }

    [Fact]
    public void LowCacheSamplesResetTheWindow()
    {
        var window = new AdaptiveDeviceWindow();
        FeedWindow(window, 5, i => Healthy(drops: 0, avsync: 0.02));
        window.OnSample(TimeSpan.FromSeconds(5), Healthy(0, 0.02, cacheSeconds: 2));
        var result = window.OnSample(TimeSpan.FromSeconds(6), Healthy(0, 0.02));
        Assert.Null(result);
    }

    [Fact]
    public void SpeedChangeStartsNewWindow()
    {
        var window = new AdaptiveDeviceWindow();
        FeedWindow(window, 5, i => Healthy(drops: 0, avsync: 0.02));
        window.OnSample(TimeSpan.FromSeconds(5), Healthy(0, 0.02) with { Speed = 2 });
        var result = window.OnSample(TimeSpan.FromSeconds(6), Healthy(0, 0.02) with { Speed = 2 });
        Assert.Null(result);
    }

    [Fact]
    public void SampleGapsInvalidateIntervals()
    {
        var window = new AdaptiveDeviceWindow();
        window.OnSample(TimeSpan.FromSeconds(0), Healthy(0, 0.02));
        window.OnSample(TimeSpan.FromSeconds(5), Healthy(0, 0.02));
        var result = window.OnSample(TimeSpan.FromSeconds(6), Healthy(0, 0.02));
        Assert.Null(result);
    }
}
