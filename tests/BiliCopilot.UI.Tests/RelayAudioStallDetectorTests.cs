// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.PlaybackRouting;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 音轨停滞判定是纯逻辑：死锁场景（音轨断流冻结位置后仍能检出）是核心回归，
/// 其余覆盖用户暂停/seek/文件尾/完整送达/预读填满型静默边界。
/// </summary>
public sealed class RelayAudioStallDetectorTests
{
    private static bool Judge(
        bool userPaused = false,
        bool seeking = false,
        double position = 120,
        double duration = 1800,
        long? length = 2_000_000,
        long forwardBytes = 500_000,
        double bytesPerSecond = 0,
        double? silence = 8)
        => RelayAudioStallDetector.IsStalled(
            userPaused, seeking, position, duration, length, forwardBytes, bytesPerSecond, silence);

    [Fact]
    public void Deadlock_FrozenPlaybackWithSilentUpstream_IsStalled()
    {
        // 真机死锁场景：位置冻结（检测器不看位置）、音轨上游接收静默超过 6 秒、未完整送达。
        Assert.True(Judge(silence: 8));
    }

    [Fact]
    public void SilenceBelowTimeout_IsNotStalled()
    {
        Assert.False(Judge(silence: 5.9));
        Assert.False(Judge(silence: 2));
    }

    [Fact]
    public void NeverReceivedAnyByte_IsStalled()
    {
        // 上游一个字节都没来过：连接从未建立成功，等静默超时无意义。
        Assert.True(Judge(silence: null));
    }

    [Fact]
    public void ReceivingBytes_IsNotStalled()
    {
        Assert.False(Judge(bytesPerSecond: 1024, silence: 8));
    }

    [Fact]
    public void UserPaused_IsNotStalled()
    {
        Assert.False(Judge(userPaused: true));
    }

    [Fact]
    public void Seeking_IsNotStalled()
    {
        Assert.False(Judge(seeking: true));
    }

    [Fact]
    public void FullyDelivered_IsNotStalled()
    {
        // 音频文件已全部送达：之后上游静默是正常的，特别是预读填满型冻结。
        Assert.False(Judge(forwardBytes: 2_000_000));
        Assert.False(Judge(forwardBytes: 2_500_000));
    }

    [Fact]
    public void UnknownLength_IsNotStalled()
    {
        Assert.False(Judge(length: null));
    }

    [Fact]
    public void NearFileEnd_IsNotStalled()
    {
        // 距文件尾 10 秒内：音轨可能先播完，不做判定。
        Assert.False(Judge(position: 1795, duration: 1800));
        Assert.False(Judge(position: 1791, duration: 1800));
    }

    [Fact]
    public void BeforeEndMargin_StillJudges()
    {
        Assert.True(Judge(position: 1789, duration: 1800));
    }

    [Fact]
    public void StartPosition_IsNotStalled()
    {
        // 起播前的静默由起播超时链路负责。
        Assert.False(Judge(position: 0.5));
    }

    [Fact]
    public void UnknownDuration_StillJudges()
    {
        Assert.True(Judge(duration: 0));
    }
}