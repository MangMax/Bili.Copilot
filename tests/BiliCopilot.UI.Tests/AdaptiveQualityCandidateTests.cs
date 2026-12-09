using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 候选档位的纯数学（#264）：码率需求、像素量与像素率、准入规则。
/// </summary>
public sealed class AdaptiveQualityCandidateTests
{
    [Fact]
    public void EligibilityExcludesHdrDolbyVisionAndEightK()
    {
        Assert.False(new AdaptiveQualityCandidate(125, 1_000_000).IsEligible);
        Assert.False(new AdaptiveQualityCandidate(126, 1_000_000).IsEligible);
        Assert.False(new AdaptiveQualityCandidate(120, 1_000_000, IsHdr: true).IsEligible);
        Assert.False(new AdaptiveQualityCandidate(120, 1_000_000, IsDolbyVision: true).IsEligible);
        Assert.False(new AdaptiveQualityCandidate(127, 1_000_000, IsEightK: true).IsEligible);
        Assert.True(new AdaptiveQualityCandidate(120, 1_000_000).IsEligible);
        Assert.True(new AdaptiveQualityCandidate(64, 500_000).IsEligible);
    }

    [Fact]
    public void RequiredBandwidthScalesWithAudioSpeedAndRatio()
    {
        var candidate = new AdaptiveQualityCandidate(80, 1_000_000);
        var need = candidate.RequiredBandwidth(200_000, 2.0, 1.5);
        Assert.Equal((1_000_000d + 200_000) * 2.0 * 1.5, need);
    }

    [Fact]
    public void RequiredBandwidthNeverGoesNegative()
    {
        var candidate = new AdaptiveQualityCandidate(80, 0);
        Assert.Equal(0d, candidate.RequiredBandwidth(0, 1, 1.5));
    }

    [Fact]
    public void PixelFallbackUsesQualityTiers()
    {
        Assert.Equal(360, new AdaptiveQualityCandidate(16, 0).PixelHeight);
        Assert.Equal(480, new AdaptiveQualityCandidate(32, 0).PixelHeight);
        Assert.Equal(720, new AdaptiveQualityCandidate(64, 0).PixelHeight);
        Assert.Equal(1080, new AdaptiveQualityCandidate(80, 0).PixelHeight);
        Assert.Equal(1080, new AdaptiveQualityCandidate(116, 0).PixelHeight);
        Assert.Equal(2160, new AdaptiveQualityCandidate(120, 0).PixelHeight);
    }

    [Fact]
    public void ActualDimensionsOverrideQualityFallback()
    {
        var candidate = new AdaptiveQualityCandidate(80, 0, Width: 1280, Height: 720, FramesPerSecond: 30);
        Assert.Equal(720, candidate.PixelHeight);
        Assert.Equal(1280, candidate.PixelWidth);
        Assert.Equal(1280d * 720 * 30, candidate.PixelRate);
    }
}
