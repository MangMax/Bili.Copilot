// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.Tests;

public sealed class MpvRenderProfilePolicyTests
{
    private static RenderAdapterInfo Adapter(ulong dedicatedMiB, uint vendorId = 0x10DE, bool querySucceeded = true)
        => new(querySucceeded, vendorId, dedicatedMiB * 1024 * 1024);

    [Fact]
    public void AutoProfileUsesFastForIntegratedGpuBelowThreshold()
    {
        // Intel 核显通常上报 128 MiB 专用显存.
        var decision = MpvRenderProfilePolicy.Decide(MpvBuiltInProfile.Auto, Adapter(128));
        Assert.True(decision.UseFast);
        Assert.Equal("weak-gpu", decision.Reason);
    }

    [Fact]
    public void AutoProfileKeepsHighQualityForCapableGpu()
    {
        var decision = MpvRenderProfilePolicy.Decide(MpvBuiltInProfile.Auto, Adapter(8192));
        Assert.False(decision.UseFast);
        Assert.Equal("capable-gpu", decision.Reason);
    }

    [Fact]
    public void AutoProfileUsesFastExactlyBelowThresholdBoundary()
    {
        var below = MpvRenderProfilePolicy.Decide(MpvBuiltInProfile.Auto, Adapter(1535));
        var exact = MpvRenderProfilePolicy.Decide(MpvBuiltInProfile.Auto, Adapter(1536));
        Assert.True(below.UseFast);
        Assert.False(exact.UseFast);
    }

    [Fact]
    public void AutoProfileUsesFastForMicrosoftBasicRenderAdapter()
    {
        // 软件渲染（Microsoft 基本显示适配器）厂商 ID 是 0x1414，显存报 0.
        var decision = MpvRenderProfilePolicy.Decide(MpvBuiltInProfile.Auto, Adapter(0, vendorId: 0x1414));
        Assert.True(decision.UseFast);
        Assert.Equal("software", decision.Reason);
    }

    [Fact]
    public void AutoProfileFallsBackToHighQualityWhenQueryFails()
    {
        // 查询失败时无法判定硬件能力，保守保持默认渲染链.
        var decision = MpvRenderProfilePolicy.Decide(MpvBuiltInProfile.Auto, Adapter(0, querySucceeded: false));
        Assert.False(decision.UseFast);
        Assert.Equal("query-failed", decision.Reason);
    }

    [Theory]
    [InlineData(MpvBuiltInProfile.Fast, true)]
    [InlineData(MpvBuiltInProfile.HighQuality, false)]
    public void ManualSelectionIsNeverOverridden(MpvBuiltInProfile setting, bool expectedFast)
    {
        // 手动选择优先：无论硬件强弱都不被自动判定覆盖.
        Assert.Equal(expectedFast, MpvRenderProfilePolicy.Decide(setting, Adapter(128)).UseFast);
        Assert.Equal(expectedFast, MpvRenderProfilePolicy.Decide(setting, Adapter(8192)).UseFast);
    }

    [Fact]
    public void CustomConfigDisablesAllProfileHandling()
    {
        var decision = MpvRenderProfilePolicy.Decide(MpvBuiltInProfile.Auto, Adapter(128), hasCustomConfig: true);
        Assert.False(decision.UseFast);
        Assert.Equal("manual", decision.Reason);
    }

    [Fact]
    public void LegacyHighQualityMigratesToAuto()
        => Assert.Equal(MpvBuiltInProfile.Auto, MpvRenderProfilePolicy.MigrateLegacyProfile(MpvBuiltInProfile.HighQuality));

    [Theory]
    [InlineData(MpvBuiltInProfile.Fast)]
    [InlineData(MpvBuiltInProfile.Auto)]
    public void MigrationKeepsNonHighQualitySettings(MpvBuiltInProfile profile)
        => Assert.Equal(profile, MpvRenderProfilePolicy.MigrateLegacyProfile(profile));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Auto")]
    [InlineData("auto")]
    public void AdapterPreferenceNormalizesEmptyAndAutoToNull(string? input)
        => Assert.Null(MpvRenderProfilePolicy.NormalizeAdapterPreference(input));

    [Fact]
    public void AdapterPreferenceTrimsRealNames()
        => Assert.Equal("NVIDIA GeForce RTX 4070", MpvRenderProfilePolicy.NormalizeAdapterPreference("  NVIDIA GeForce RTX 4070  "));

    [Theory]
    [InlineData(MpvBuiltInProfile.Auto, 0)]
    [InlineData(MpvBuiltInProfile.HighQuality, 1)]
    [InlineData(MpvBuiltInProfile.Fast, 2)]
    public void ComboBoxIndexRoundTrips(MpvBuiltInProfile profile, int index)
    {
        Assert.Equal(index, MpvRenderProfilePolicy.ToComboBoxIndex(profile));
        Assert.Equal(profile, MpvRenderProfilePolicy.FromComboBoxIndex(index));
    }
}
