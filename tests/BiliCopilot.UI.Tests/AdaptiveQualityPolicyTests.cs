using BiliCopilot.UI.Resolvers;
using Richasy.MpvKernel.Relay;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 四维决策状态机（#264）：起播档位、网络升降档、防抖/冷却/预算、
/// 吞吐证据跨媒体共享、手动退出自动、带宽不足联动。
/// </summary>
public sealed class AdaptiveQualityPolicyTests
{
    private static readonly AdaptiveQualityCandidate[] Levels =
    [
        new(32, 300_000, Width: 640, Height: 360, FramesPerSecond: 30, Codec: "avc"),
        new(64, 700_000, Width: 854, Height: 480, FramesPerSecond: 30, Codec: "avc"),
        new(80, 1_500_000, Width: 1280, Height: 720, FramesPerSecond: 30, Codec: "avc"),
        new(112, 2_800_000, Width: 1920, Height: 1080, FramesPerSecond: 30, Codec: "avc"),
        new(116, 5_000_000, Width: 1920, Height: 1080, FramesPerSecond: 60, Codec: "avc"),
    ];

    private static AdaptiveQualityPolicy Create() => new(new AdaptiveBandwidthHistory());

    private static AdaptiveQualitySample Sample(int quality, double cacheSeconds = 15, bool pausedForCache = false,
        bool bandwidthLimited = false, double? limitedRate = null, RelayThroughputObservation? observation = null,
        int audioBandwidth = 150_000, double speed = 1)
        => new(quality, audioBandwidth, audioBandwidth, speed, cacheSeconds, 0, observation,
            PausedForCache: pausedForCache, BandwidthLimited: bandwidthLimited, LimitedBitsPerSecond: limitedRate);

    private static RelayThroughputObservation Observation(double bytesPerSecond, long sequence, bool networkLimited = false)
        => new(bytesPerSecond, (long)(bytesPerSecond * 2), TimeSpan.FromSeconds(2),
            networkLimited ? TimeSpan.FromSeconds(1.2) : TimeSpan.FromSeconds(0.3), networkLimited, sequence, DateTimeOffset.UtcNow);

    private static TimeSpan T(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void StartWithoutEvidencePicksModestInitialTier()
    {
        var policy = Create();
        var decision = policy.SelectStart(T(0), Levels, 150_000, 1);
        Assert.Equal(AdaptiveQualityAction.Start, decision.Action);
        Assert.Equal(AdaptiveQualityReason.NoEvidence, decision.Reason);
        Assert.Equal(64, decision.ToQuality);
    }

    [Fact]
    public void StartWithoutEvidenceFallsToLowestWhenNoModestTier()
    {
        var policy = Create();
        var decision = policy.SelectStart(T(0), [Levels[^2], Levels[^1]], 150_000, 1);
        Assert.Equal(112, decision.ToQuality);
    }

    [Fact]
    public void StartWithFreshEvidencePicksAffordableTier()
    {
        var history = new AdaptiveBandwidthHistory();
        history.Record(new AdaptiveBandwidthEstimate(10_000_000, TimeSpan.Zero, AdaptiveBandwidthSource.Session));
        var policy = new AdaptiveQualityPolicy(history);
        var decision = policy.SelectStart(T(10), Levels, 150_000, 1);
        Assert.Equal(AdaptiveQualityReason.Affordable, decision.Reason);
        Assert.Equal(116, decision.ToQuality);
    }

    [Fact]
    public void StartWithThinEvidencePicksLowerTier()
    {
        var history = new AdaptiveBandwidthHistory();
        history.Record(new AdaptiveBandwidthEstimate(2_000_000, TimeSpan.Zero, AdaptiveBandwidthSource.Session));
        var policy = new AdaptiveQualityPolicy(history);
        var decision = policy.SelectStart(T(10), Levels, 150_000, 1);
        Assert.Equal(64, decision.ToQuality);
    }

    [Fact]
    public void StaleEvidenceIsIgnored()
    {
        var history = new AdaptiveBandwidthHistory();
        history.Record(new AdaptiveBandwidthEstimate(50_000_000, TimeSpan.Zero, AdaptiveBandwidthSource.Session));
        var policy = new AdaptiveQualityPolicy(history);
        var decision = policy.SelectStart(T(60 * 20), Levels, 150_000, 1);
        Assert.Equal(AdaptiveQualityReason.NoEvidence, decision.Reason);
        Assert.Equal(64, decision.ToQuality);
    }

    [Fact]
    public void BandwidthLimitedTriggersDownshift()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        var decision = policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
        Assert.Equal(AdaptiveQualityAction.Down, decision.Action);
        Assert.Equal(AdaptiveQualityReason.BandwidthLimited, decision.Reason);
        Assert.Equal(80, decision.ToQuality);
    }

    [Fact]
    public void RepeatedRebuffersTriggerDownshift()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        // 两次独立的卡顿时长超过 60 秒窗口内 2 次即触发降档。
        policy.OnSample(T(1), Sample(112, pausedForCache: true), Levels);
        policy.OnSample(T(2), Sample(112), Levels);
        policy.OnSample(T(3), Sample(112, pausedForCache: true), Levels);
        var second = policy.OnSample(T(4), Sample(112, pausedForCache: true), Levels);
        Assert.Equal(AdaptiveQualityAction.Down, second.Action);
        Assert.Equal(AdaptiveQualityReason.RebufferCount, second.Reason);
    }

    [Fact]
    public void LongBufferingDurationTriggersDownshift()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        policy.OnSample(T(1), Sample(112, pausedForCache: true), Levels);
        AdaptiveQualityDecision decision = default;
        for (var i = 2; i <= 10; i++)
        {
            decision = policy.OnSample(T(i), Sample(112, pausedForCache: true), Levels);
        }

        Assert.Equal(AdaptiveQualityAction.Down, decision.Action);
    }

    [Fact]
    public void LowestTierNeverDownshiftsFurther()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        policy.OnSample(T(1), Sample(32, pausedForCache: true), Levels);
        policy.OnSample(T(2), Sample(32), Levels);
        var decision = policy.OnSample(T(3), Sample(32, pausedForCache: true), Levels);
        Assert.Equal(AdaptiveQualityAction.Hold, decision.Action);
        Assert.Equal(AdaptiveQualityReason.Lowest, decision.Reason);
    }

    [Fact]
    public void ManualModeNeverSwitches()
    {
        var policy = Create();
        policy.SetAutomatic(false);
        var decision = policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 100_000), Levels);
        Assert.Equal(AdaptiveQualityAction.Hold, decision.Action);
        Assert.Equal(AdaptiveQualityReason.Manual, decision.Reason);
    }

    [Fact]
    public void NoRelayEvidenceNeverUpgrades()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        for (var i = 1; i < 30; i++)
        {
            var decision = policy.OnSample(T(i), Sample(64), Levels);
            Assert.NotEqual(AdaptiveQualityAction.Up, decision.Action);
        }
    }

    [Fact]
    public void StrongEvidenceUpgradesAfterDebounceWindow()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        long sequence = 0;
        AdaptiveQualityDecision decision = default;
        for (var i = 1; i <= 20; i++)
        {
            decision = policy.OnSample(T(i), Sample(64, observation: Observation(20_000_000 / 8d, ++sequence)), Levels);
            if (decision.Action == AdaptiveQualityAction.Up)
            {
                break;
            }
        }

        Assert.Equal(AdaptiveQualityAction.Up, decision.Action);
        Assert.True(decision.ToQuality > 64);
        Assert.True(sequence >= 5, $"upgrade fired too early at sample {sequence}");
    }

    [Fact]
    public void UpgradeTargetJumpsOnlyAsFarAsEvidenceAffords()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        long sequence = 0;
        AdaptiveQualityDecision decision = default;
        for (var i = 1; i <= 20 && decision.Action != AdaptiveQualityAction.Up; i++)
        {
            decision = policy.OnSample(T(i), Sample(64, observation: Observation(3_000_000 / 8d, ++sequence)), Levels);
        }

        Assert.Equal(AdaptiveQualityAction.Up, decision.Action);
        Assert.Equal(80, decision.ToQuality);
    }

    [Fact]
    public void DowngradeCooldownBlocksImmediateRecovery()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
        policy.OnSelectionCompleted(T(2), 112, 80);
        long sequence = 0;
        for (var i = 3; i < 60; i++)
        {
            var decision = policy.OnSample(T(i), Sample(80, observation: Observation(20_000_000 / 8d, ++sequence)), Levels);
            Assert.NotEqual(AdaptiveQualityAction.Up, decision.Action);
        }
    }

    [Fact]
    public void RecoveryUpgradeRequiresLongerCacheAndRatio()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
        policy.OnSelectionCompleted(T(2), 112, 80);
        long sequence = 0;
        for (var i = 3; i < 92; i++)
        {
            policy.OnSample(T(i), Sample(80, observation: Observation(20_000_000 / 8d, ++sequence), cacheSeconds: 25), Levels);
        }

        AdaptiveQualityDecision decision = default;
        for (var i = 92; i < 130 && decision.Action != AdaptiveQualityAction.Up; i++)
        {
            decision = policy.OnSample(T(i), Sample(80, observation: Observation(20_000_000 / 8d, ++sequence), cacheSeconds: 25), Levels);
        }

        Assert.Equal(AdaptiveQualityAction.Up, decision.Action);
    }

    [Fact]
    public void RecoveryUpgradeNeedsMoreCacheThanInitialUpgrade()
    {
        // 恢复期缓存门槛 20 秒：只有 15 秒缓存时即使带宽充足也不升档。
        var policy = Create();
        policy.SetAutomatic(true);
        policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
        policy.OnSelectionCompleted(T(2), 112, 80);
        long sequence = 0;
        for (var i = 3; i < 140; i++)
        {
            var decision = policy.OnSample(T(i), Sample(80, observation: Observation(20_000_000 / 8d, ++sequence), cacheSeconds: 15), Levels);
            Assert.NotEqual(AdaptiveQualityAction.Up, decision.Action);
        }
    }

    [Fact]
    public void SwitchBudgetCapsTotalAutomaticSwitches()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        // 加一档下限更低的高码率层级凑够 6 次降档预算的阶梯。
        var extended = Levels.Concat([
            new AdaptiveQualityCandidate(16, 150_000, Width: 480, Height: 270, FramesPerSecond: 30, Codec: "avc"),
            new AdaptiveQualityCandidate(6, 60_000, Width: 320, Height: 180, FramesPerSecond: 30, Codec: "avc"),
        ]).ToArray();
        var now = 1d;
        var quality = 116;
        for (var i = 0; i < AdaptiveQualityThresholds.MaxSwitchesPerMedia; i++)
        {
            var decision = policy.OnSample(T(now), Sample(quality, bandwidthLimited: true, limitedRate: 50_000), extended);
            Assert.Equal(AdaptiveQualityAction.Down, decision.Action);
            policy.OnSelectionCompleted(T(now + 0.5), quality, decision.ToQuality);
            quality = decision.ToQuality;
            now += 1;
        }

        var capped = policy.OnSample(T(now + 1), Sample(quality, bandwidthLimited: true, limitedRate: 50_000), extended);
        Assert.Equal(AdaptiveQualityAction.Hold, capped.Action);
        Assert.Equal(AdaptiveQualityReason.SwitchLimit, capped.Reason);
        Assert.True(capped.ReportCap);
    }

    [Fact]
    public void ThroughputEvidenceIsSharedAcrossMediaInstances()
    {
        var history = new AdaptiveBandwidthHistory();
        var first = new AdaptiveQualityPolicy(history);
        first.ObserveThroughput(T(1), Observation(20_000_000 / 8d, 1));
        var second = new AdaptiveQualityPolicy(history);
        var decision = second.SelectStart(T(3), Levels, 150_000, 1);
        Assert.Equal(AdaptiveQualityReason.Affordable, decision.Reason);
        Assert.Equal(116, decision.ToQuality);
    }

    [Fact]
    public void NetworkLimitedObservationCanLowerEvidence()
    {
        var history = new AdaptiveBandwidthHistory();
        var policy = new AdaptiveQualityPolicy(history);
        policy.ObserveThroughput(T(1), Observation(20_000_000 / 8d, 1));
        policy.ObserveThroughput(T(2), Observation(2_000_000 / 8d, 2, networkLimited: true));
        var estimate = policy.GetEstimate(T(2));
        Assert.True(estimate.BitsPerSecond < 20_000_000, $"evidence should drop, got {estimate.BitsPerSecond}");
    }

    [Fact]
    public void FloorObservationOnlyRaisesEvidence()
    {
        var history = new AdaptiveBandwidthHistory();
        var policy = new AdaptiveQualityPolicy(history);
        policy.ObserveThroughput(T(1), Observation(20_000_000 / 8d, 1));
        policy.ObserveThroughput(T(2), Observation(2_000_000 / 8d, 2, networkLimited: false));
        var estimate = policy.GetEstimate(T(2));
        Assert.Equal(20_000_000, estimate.BitsPerSecond);
    }

    [Fact]
    public void UserPausedSamplesSettleWithoutDecisions()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        var decision = policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 100_000) with { UserPaused = true }, Levels);
        Assert.Equal(AdaptiveQualityAction.Hold, decision.Action);
        Assert.Equal(AdaptiveQualityReason.Settling, decision.Reason);
    }

    [Fact]
    public void SeekingSamplesSettleWithoutDecisions()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        var decision = policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 100_000) with { Seeking = true }, Levels);
        Assert.Equal(AdaptiveQualityAction.Hold, decision.Action);
    }

    [Fact]
    public void AudioBandwidthExcessDoesNotLowerVideo()
    {
        var policy = Create();
        policy.SetAutomatic(true);
        // 特殊音轨（Hi-Res 等）独自撑爆连接不是降视频的理由：标准音轨需求仍低于实测下行。
        policy.OnSample(T(1), Sample(112, pausedForCache: true, audioBandwidth: 1_000_000) with { StandardAudioBandwidth = 150_000, DownloadBitsPerSecond = 3_200_000 }, Levels);
        policy.OnSample(T(2), Sample(112, audioBandwidth: 1_000_000) with { StandardAudioBandwidth = 150_000, DownloadBitsPerSecond = 3_200_000 }, Levels);
        var decision = policy.OnSample(T(3), Sample(112, pausedForCache: true, audioBandwidth: 1_000_000) with { StandardAudioBandwidth = 150_000, DownloadBitsPerSecond = 3_200_000 }, Levels);
        Assert.Equal(AdaptiveQualityAction.Hold, decision.Action);
        Assert.Equal(AdaptiveQualityReason.AudioBandwidthOnly, decision.Reason);
    }

    [Fact]
    public void HdrAndDolbyVisionAreNeverCandidates()
    {
        var policy = Create();
        var withHdr = Levels.Concat([new AdaptiveQualityCandidate(125, 8_000_000, IsHdr: true, Width: 3840, Height: 2160)]).ToArray();
        var history = new AdaptiveBandwidthHistory();
        history.Record(new AdaptiveBandwidthEstimate(50_000_000, TimeSpan.Zero, AdaptiveBandwidthSource.Session));
        var fresh = new AdaptiveQualityPolicy(history);
        var decision = fresh.SelectStart(T(5), withHdr, 150_000, 1);
        Assert.Equal(116, decision.ToQuality);
        Assert.NotEqual(125, decision.ToQuality);
    }

    [Fact]
    public void EightKIsNeverCandidate()
    {
        var history = new AdaptiveBandwidthHistory();
        history.Record(new AdaptiveBandwidthEstimate(200_000_000, TimeSpan.Zero, AdaptiveBandwidthSource.Session));
        var policy = new AdaptiveQualityPolicy(history);
        var levels = Levels.Concat([new AdaptiveQualityCandidate(127, 30_000_000, Width: 7680, Height: 4320)]).ToArray();
        var decision = policy.SelectStart(T(5), levels, 150_000, 1);
        Assert.NotEqual(127, decision.ToQuality);
    }

    [Fact]
    public void BlockedReloadLeavesNoTraceAndEvidenceReproducesDownshift()
    {
        // #270 挡下安全性：重载被单飞控制器挡下时连钉档前的沉淀窗都不执行，
        // 策略层零副作用。粘性带宽不足证据不依赖完成记账——
        // 决策在下一采样周期直接重新产出，被挡下的降级永远不会丢。
        var policy = Create();
        policy.SetAutomatic(true);
        var first = policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
        Assert.Equal(AdaptiveQualityAction.Down, first.Action);

        // 挡下场景：没有任何 OnDiscontinuity/OnSelectionCompleted——策略层完全不知道这次尝试。
        for (var i = 2; i < 30; i++)
        {
            var decision = policy.OnSample(T(i), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
            Assert.Equal(AdaptiveQualityAction.Down, decision.Action);
            Assert.Equal(80, decision.ToQuality);
        }
    }

    [Fact]
    public void AdmittedReloadSettleWindowSuppressesThenEvidenceReproducesDownshift()
    {
        // 准入场景的对照：钉档代理先开沉淀窗压住采样循环，重载确认完成才记账。
        var policy = Create();
        policy.SetAutomatic(true);
        var first = policy.OnSample(T(1), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
        Assert.Equal(AdaptiveQualityAction.Down, first.Action);

        policy.OnDiscontinuity(T(2));
        for (var i = 3; i <= 6; i++)
        {
            var settling = policy.OnSample(T(i), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
            Assert.Equal(AdaptiveQualityAction.Hold, settling.Action);
            Assert.Equal(AdaptiveQualityReason.Settling, settling.Reason);
        }

        // 沉淀窗结束（DiscontinuitySettle=5 秒）后同一证据重新产出降级，不依赖完成记账。
        var resumed = policy.OnSample(T(7), Sample(112, bandwidthLimited: true, limitedRate: 1_000_000), Levels);
        Assert.Equal(AdaptiveQualityAction.Down, resumed.Action);
        Assert.Equal(80, resumed.ToQuality);

        // 重载确认完成后记账：扳机清除，回到静默（恢复冷却内 Hold）。
        policy.OnSelectionCompleted(T(8), 112, 80);
        var settled = policy.OnSample(T(9), Sample(80), Levels);
        Assert.Equal(AdaptiveQualityAction.Hold, settled.Action);
    }
}
