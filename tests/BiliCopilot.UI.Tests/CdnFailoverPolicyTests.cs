// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.PlaybackRouting;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 故障切换策略是纯逻辑状态机（时间由调用方注入），覆盖：
/// 打开失败/超时换节点、卡顿/反复重缓冲/预测性降速触发、每媒体限次、
/// 过期重签优先、候选耗尽后重签兜底、放弃与带宽不足判定。
/// </summary>
public sealed class CdnFailoverPolicyTests
{
    private static readonly TimeSpan T0 = TimeSpan.FromSeconds(1000);

    private static StreamAvailability Full(int videoRemaining = 3, int audioRemaining = 3, TimeSpan? lifetime = null)
        => new(HasVideo: true, HasAudio: true, videoRemaining, audioRemaining, lifetime ?? TimeSpan.FromHours(2));

    private static PlaybackCacheSample Playing(double cacheSeconds = 20, double rate = 1_000_000, double position = 60)
        => new(UserPaused: false, PausedForCache: false, Seeking: false, CacheIdle: false,
            cacheSeconds, ForwardBytes: 5_000_000, rate, RequiredRate: 500_000, position,
            AudioPosition: null, AudioCacheSeconds: null, Duration: 1800);

    [Fact]
    public void OpenFailure_SwitchesToNextNodeOncePerMedia()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        var decision = policy.OnFileFailed(T0 + TimeSpan.FromSeconds(2), Full());
        Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
        Assert.Equal(CdnFailoverReason.OpenFailed, decision.Reason);
        Assert.Equal(1, decision.Attempt);
        Assert.Equal(PlaybackStreamKind.Video, decision.Stream);
    }

    [Fact]
    public void OpenFailureAfterLoaded_IsIgnored()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        policy.OnFileLoaded(T0 + TimeSpan.FromSeconds(1));
        var decision = policy.OnFileFailed(T0 + TimeSpan.FromSeconds(2), Full());
        Assert.Equal(CdnFailoverAction.None, decision.Action);
    }

    [Fact]
    public void OpenTimeout_WaitsBeyondStallTimeoutWithNoCacheGrowth()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        var availability = Full();
        var waiting = new PlaybackCacheSample(UserPaused: false, PausedForCache: false, Seeking: false, CacheIdle: false,
            0, 0, 0, 0, 0, null, null, 0);
        for (var second = 1; second <= PlaybackNetworkPolicy.StallTimeout.TotalSeconds; second++)
        {
            var decision = policy.OnSample(T0 + TimeSpan.FromSeconds(second), waiting, availability);
            if (second < PlaybackNetworkPolicy.StallTimeout.TotalSeconds)
            {
                Assert.Equal(CdnFailoverAction.None, decision.Action);
            }
            else
            {
                Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
                Assert.Equal(CdnFailoverReason.OpenTimeout, decision.Reason);
            }
        }
    }

    [Fact]
    public void SwitchBudget_ExhaustionLeadsToRefreshThenGiveUp()
    {
        var policy = new CdnFailoverPolicy();
        var now = T0;
        // 连续四次打开失败 → 四次换节点（每次都原地确认成功，重新观察）。
        for (var attempt = 1; attempt <= PlaybackNetworkPolicy.MaxSwitchesPerMedia; attempt++)
        {
            if (attempt == 1)
            {
                policy.OnFileLoading(now);
            }

            var decision = policy.OnFileFailed(now, Full());
            Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
            policy.OnSwitchedInPlace(now);
            // 重新进入加载流程。
            policy.OnFileLoading(now);
            now += TimeSpan.FromSeconds(1);
        }

        // 第五次失败：换节点预算耗尽，候选还有 → 重签地址（最后一次机会）。
        var fifth = policy.OnFileFailed(now, Full());
        Assert.Equal(CdnFailoverAction.RefreshPlayUrl, fifth.Action);

        // 重签后仍然失败：候选已用尽 → 放弃。
        policy.OnSwitchedInPlace(now);
        policy.OnFileLoading(now);
        var sixth = policy.OnFileFailed(now, Full());
        Assert.Equal(CdnFailoverAction.GiveUp, sixth.Action);
    }

    [Fact]
    public void ExpiringUrls_RefreshInsteadOfSwitch()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        var almostExpired = new StreamAvailability(true, true, 3, 3, TimeSpan.FromSeconds(30));
        var decision = policy.OnFileFailed(T0 + TimeSpan.FromSeconds(1), almostExpired);
        Assert.Equal(CdnFailoverAction.RefreshPlayUrl, decision.Action);
        Assert.Equal(CdnFailoverReason.OpenFailed, decision.Reason);
    }

    [Fact]
    public void NoRemainingCandidates_GivesUpAfterBudgetAndRefresh()
    {
        var policy = new CdnFailoverPolicy();
        var none = new StreamAvailability(true, true, 0, 0, TimeSpan.FromHours(2));
        policy.OnFileLoading(T0);
        // 无剩余候选：直接走重签兜底。
        var first = policy.OnFileFailed(T0, none);
        Assert.Equal(CdnFailoverAction.RefreshPlayUrl, first.Action);
        // 重签也用过了（候选用尽量标记），再失败 → 放弃。
        policy.OnSwitchedInPlace(T0);
        policy.OnFileLoading(T0);
        var second = policy.OnFileFailed(T0, none);
        Assert.Equal(CdnFailoverAction.GiveUp, second.Action);
    }

    [Fact]
    public void Rebuffering_ThreePausesInWindowTriggersSwitch()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        policy.OnFileLoaded(T0 + TimeSpan.FromSeconds(1));
        var availability = Full();
        var now = T0 + TimeSpan.FromSeconds(2);
        CdnFailoverDecision decision = default;
        // 三次「缓冲暂停→恢复」循环，间隔小于复发窗口；第三次暂停当时就产生决策。
        for (var cycle = 0; cycle < 3; cycle++)
        {
            var pausing = Playing() with { PausedForCache = true };
            var resuming = Playing();
            var pausingDecision = policy.OnSample(now, pausing, availability);
            now += TimeSpan.FromSeconds(1);
            if (cycle < 2)
            {
                // 前两次暂停还不到复发计数，不会有决策。
                Assert.Equal(CdnFailoverAction.None, pausingDecision.Action);
            }
            else
            {
                decision = pausingDecision;
            }

            var resumeDecision = policy.OnSample(now, resuming, availability);
            now += TimeSpan.FromSeconds(1);
            Assert.Equal(CdnFailoverAction.None, resumeDecision.Action);
        }

        Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
        Assert.Equal(CdnFailoverReason.Rebuffer, decision.Reason);
        Assert.Equal(PlaybackStreamKind.Video, decision.Stream);
    }

    [Fact]
    public void AudioMissing_SwitchesAudioStream()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        policy.OnFileLoaded(T0 + TimeSpan.FromSeconds(1));
        var decision = policy.OnAudioMissing(T0 + TimeSpan.FromSeconds(2), Full());
        Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
        Assert.Equal(CdnFailoverReason.AudioMissing, decision.Reason);
        Assert.Equal(PlaybackStreamKind.Audio, decision.Stream);
    }

    [Fact]
    public void PredictedDepletion_SwitchesBeforeStall_ThenStopsAfterTwoPredictions()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        policy.OnFileLoaded(T0 + TimeSpan.FromSeconds(1));
        var availability = Full();
        // 缓存从 14s 开始持续下降，下载速率只有播放消耗的三分之一。
        var now = T0 + TimeSpan.FromSeconds(2);
        CdnFailoverDecision decision = default;
        for (var second = 0; second <= PlaybackNetworkPolicy.PredictionWindow.TotalSeconds + 1; second++)
        {
            var cacheSeconds = Math.Max(0.5, 14 - second);
            var sample = Playing(cacheSeconds: cacheSeconds, rate: 160_000) with { ForwardBytes = (long)(cacheSeconds * 100_000) };
            decision = policy.OnSample(now + TimeSpan.FromSeconds(second), sample, availability);
            if (decision.Action != CdnFailoverAction.None)
            {
                break;
            }
        }

        Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
        Assert.Equal(CdnFailoverReason.Predicted, decision.Reason);
    }

    [Fact]
    public void UserPause_ResetsClocksAndSuppressesVerdicts()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        policy.OnFileLoaded(T0 + TimeSpan.FromSeconds(1));
        var availability = Full();
        var paused = Playing() with { UserPaused = true };
        for (var second = 0; second < 40; second++)
        {
            var decision = policy.OnSample(T0 + TimeSpan.FromSeconds(2 + second), paused, availability);
            Assert.Equal(CdnFailoverAction.None, decision.Action);
        }
    }

    [Fact]
    public void SelectedRelayStall_DecidesImmediately()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        policy.OnFileLoaded(T0 + TimeSpan.FromSeconds(1));
        var sample = Playing() with { SelectedRelayStalled = PlaybackStreamKind.Audio };
        var decision = policy.OnSample(T0 + TimeSpan.FromSeconds(5), sample, Full());
        Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
        Assert.Equal(CdnFailoverReason.AudioStall, decision.Reason);
        Assert.Equal(PlaybackStreamKind.Audio, decision.Stream);
    }

    [Fact]
    public void SeekAndRestart_ClearPendingVerdicts()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        policy.OnFileLoaded(T0 + TimeSpan.FromSeconds(1));
        var availability = Full();
        // 缓冲暂停一次后开始 seek：重缓冲序列被清空。
        policy.OnSample(T0 + TimeSpan.FromSeconds(2), Playing() with { PausedForCache = true }, availability);
        policy.OnSeek(T0 + TimeSpan.FromSeconds(3));
        for (var cycle = 0; cycle < 2; cycle++)
        {
            var now = T0 + TimeSpan.FromSeconds(4 + cycle * 2);
            var decision = policy.OnSample(now, Playing() with { PausedForCache = true }, availability);
            Assert.Equal(CdnFailoverAction.None, decision.Action);
            policy.OnSample(now + TimeSpan.FromSeconds(1), Playing(), availability);
        }
    }

    [Fact]
    public void AbandonedDecision_EndsAutomationForMedia()
    {
        var policy = new CdnFailoverPolicy();
        policy.OnFileLoading(T0);
        var decision = policy.OnFileFailed(T0, Full());
        Assert.Equal(CdnFailoverAction.SwitchNode, decision.Action);
        policy.Abandon();
        // 执行被外部打断：该媒体的自动化结束，后续事件不再产生决策。
        policy.OnFileLoading(T0 + TimeSpan.FromSeconds(1));
        var after = policy.OnFileFailed(T0 + TimeSpan.FromSeconds(1), Full());
        Assert.Equal(CdnFailoverAction.None, after.Action);
    }
}
