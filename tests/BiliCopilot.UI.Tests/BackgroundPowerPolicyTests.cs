// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.Tests;

public sealed class BackgroundPowerPolicyTests
{
    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    public void EfficiencyOnlyWhenBackgroundedWithoutPlayback(bool visible, bool playing, bool expected)
        => Assert.Equal(expected, BackgroundPowerManager.ShouldUseEfficiencyMode(visible, playing));

    [Fact]
    public void BackgroundAudioPlaybackPreventsEfficiencyMode()
    {
        // 后台听视频：窗口不可见但有活动播放，绝不能进效率模式.
        Assert.False(BackgroundPowerManager.ShouldUseEfficiencyMode(isWindowVisible: false, hasActivePlayback: true));
    }

    [Fact]
    public void ManagerOnlyAppliesOnStateTransitions()
    {
        var applies = new List<bool>();
        var foreground = false;
        var manager = new BackgroundPowerManager(() => foreground, () => false, enabled =>
        {
            applies.Add(enabled);
            return true;
        });

        manager.Update();
        manager.Update();
        Assert.True(manager.IsEnabled);
        Assert.Single(applies);

        foreground = true;
        manager.Update();
        Assert.False(manager.IsEnabled);
        Assert.Equal([true, false], applies);
    }

    [Fact]
    public void PlaybackStartDisablesEfficiencyModeWhileBackgrounded()
    {
        var applies = new List<bool>();
        var playing = false;
        var manager = new BackgroundPowerManager(() => false, () => playing, enabled =>
        {
            applies.Add(enabled);
            return true;
        });

        manager.Update();
        Assert.True(manager.IsEnabled);

        playing = true;
        manager.Update();
        Assert.False(manager.IsEnabled);
        Assert.Equal([true, false], applies);
    }

    [Fact]
    public void FailedPlatformCallDoesNotLatchState()
    {
        var calls = 0;
        var manager = new BackgroundPowerManager(() => false, () => false, _ =>
        {
            calls++;
            return false;
        });

        manager.Update();
        Assert.False(manager.IsEnabled);
        Assert.Equal(1, calls);

        // 平台调用失败时状态不落闩，下次状态重估会重试.
        manager.Update();
        Assert.Equal(2, calls);
    }

    [Fact]
    public void ReleaseExitsEfficiencyMode()
    {
        var applies = new List<bool>();
        var manager = new BackgroundPowerManager(() => false, () => false, enabled =>
        {
            applies.Add(enabled);
            return true;
        });

        manager.Update();
        Assert.True(manager.IsEnabled);
        manager.Release();
        Assert.False(manager.IsEnabled);
        Assert.Equal([true, false], applies);

        // 未处于效率模式时 Release 不做任何事.
        manager.Release();
        Assert.Equal(2, applies.Count);
    }
}
