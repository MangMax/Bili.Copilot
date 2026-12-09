using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 显示像素封顶（#264）：1080P 显示器上自动档不会选 4K。
/// </summary>
public sealed class AdaptiveQualityDisplayCapTests
{
    private static readonly AdaptiveQualityCandidate[] Levels =
    [
        new(32, 0, Width: 640, Height: 360),
        new(64, 0, Width: 854, Height: 480),
        new(80, 0, Width: 1280, Height: 720),
        new(112, 0, Width: 1920, Height: 1080),
        new(116, 0, Width: 1920, Height: 1080),
        new(120, 0, Width: 3840, Height: 2160),
    ];

    [Fact]
    public void FullHdMonitorRejectsFourKCandidates()
    {
        var cap = AdaptiveQualityDisplayCap.Calculate(1920, 1080, Levels);
        Assert.True(cap.MaximumPixels > 0);
        Assert.False(cap.Allows(new AdaptiveQualityCandidate(120, 0, Width: 3840, Height: 2160)));
        Assert.True(cap.Allows(new AdaptiveQualityCandidate(112, 0, Width: 1920, Height: 1080)));
    }

    [Fact]
    public void FourKMonitorAllowsFourKCandidates()
    {
        var cap = AdaptiveQualityDisplayCap.Calculate(3840, 2160, Levels);
        Assert.True(cap.Allows(new AdaptiveQualityCandidate(120, 0, Width: 3840, Height: 2160)));
    }

    [Fact]
    public void SmallWindowCapsBelowOneThousandEightyP()
    {
        var cap = AdaptiveQualityDisplayCap.Calculate(1280, 720, Levels);
        Assert.False(cap.Allows(new AdaptiveQualityCandidate(112, 0, Width: 1920, Height: 1080)));
        Assert.True(cap.Allows(new AdaptiveQualityCandidate(80, 0, Width: 1280, Height: 720)));
    }

    [Fact]
    public void UnknownDisplayImposesNoCap()
    {
        var cap = AdaptiveQualityDisplayCap.Calculate(0, 0, Levels);
        Assert.Equal(0, cap.MaximumPixels);
        Assert.True(cap.Allows(new AdaptiveQualityCandidate(120, 0, Width: 3840, Height: 2160)));
    }

    [Fact]
    public void CapQualityIsHighestFittingTier()
    {
        var cap = AdaptiveQualityDisplayCap.Calculate(1920, 1080, Levels);
        Assert.NotNull(cap.Quality);
        Assert.Equal(116, cap.Quality!.Value);
    }
}

/// <summary>
/// 解码能力封顶（#264）：按编码记忆上限，超限档位被拒之门外。
/// </summary>
public sealed class AdaptiveQualityDeviceCapTests
{
    [Fact]
    public void UnlimitedDeviceAllowsEverything()
    {
        var cap = new AdaptiveQualityDeviceCap(0);
        Assert.False(cap.IsLimited);
        Assert.True(cap.Allows(new AdaptiveQualityCandidate(120, 0, Width: 3840, Height: 2160, FramesPerSecond: 60, Codec: "hevc")));
    }

    [Fact]
    public void CodecKeyedMemoryBlocksMatchingCodec()
    {
        var hevcRate = 3840d * 2160 * 30;
        var cap = new AdaptiveQualityDeviceCap(0, HevcMaximum: hevcRate);
        Assert.True(cap.IsLimited);
        Assert.False(cap.Allows(new AdaptiveQualityCandidate(120, 0, Width: 3840, Height: 2160, FramesPerSecond: 60, Codec: "hevc")));
        Assert.True(cap.Allows(new AdaptiveQualityCandidate(120, 0, Width: 3840, Height: 2160, FramesPerSecond: 60, Codec: "avc")));
    }

    [Fact]
    public void SpeedAmplifiesPixelRate()
    {
        var rate = 1920d * 1080 * 30;
        var cap = new AdaptiveQualityDeviceCap(0, AvcMaximum: rate * 1.5);
        var candidate = new AdaptiveQualityCandidate(112, 0, Width: 1920, Height: 1080, FramesPerSecond: 30, Codec: "avc");
        Assert.False((cap with { Speed = 2.0 }).Allows(candidate));
        Assert.True((cap with { Speed = 1.0 }).Allows(candidate));
    }

    [Fact]
    public void StartCandidatesNeverFailsStartupOnMemoryAlone()
    {
        var levels = new[]
        {
            new AdaptiveQualityCandidate(32, 0, Width: 640, Height: 360, FramesPerSecond: 30, Codec: "avc"),
            new AdaptiveQualityCandidate(116, 0, Width: 1920, Height: 1080, FramesPerSecond: 60, Codec: "avc"),
        };
        var cap = new AdaptiveQualityCap(default, new AdaptiveQualityDeviceCap(0, AvcMaximum: 1));
        var start = cap.StartCandidates(levels);
        Assert.Single(start);
        Assert.Equal(32, start[0].Quality);
    }
}
