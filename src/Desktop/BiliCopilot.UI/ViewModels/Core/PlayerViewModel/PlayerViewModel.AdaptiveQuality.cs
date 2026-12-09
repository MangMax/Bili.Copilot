// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.PlaybackRouting;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Toolkits;
using Microsoft.Extensions.Logging;
using Richasy.MpvKernel.Player.Models;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 清晰度「自动」四维决策与无感切换编排（#264）：
/// 起播由取源器询问四维决策（带宽证据 × 显示封顶 × 设备记忆 × 权益候选），
/// 播放中每秒采样喂给纯状态机，升降档优先走内核无感切换（预取分片、
/// 虚拟关键帧边界重映射、不整源重载），失败按处置策略降级为保位置重载或稍后重试；
/// HDR/杜比视界/杜比/Hi-Res 不在无感范围，一律传统重载。
/// 手动选择清晰度立即退出自动模式，本媒体不再自动调档。
/// </summary>
public sealed partial class PlayerViewModel
{
    private AdaptiveQualityPolicy _adaptiveQuality = new(AdaptiveBandwidthHistory.Session);
    private bool _adaptiveAutomaticIntent;
    private (int Quality, string? VideoNode)? _adaptiveNodeMark;
    private TimeSpan _adaptiveNodeSettleUntil;
    private bool _adaptiveHasLoadedOnce;
    private Task _adaptiveSwitchWork = Task.CompletedTask;
    private AdaptiveQualityReason _adaptiveSwitchReason;
    private bool _seamlessVideoActive;
    private int _seamlessRetries;
    private AdaptiveDeviceWindow _adaptiveDeviceWindow = new();
    private AdaptiveDeviceVerdict? _adaptiveDeviceVerdict;
    private Guid _adaptiveDevicePlayback = Guid.NewGuid();
    private AdaptiveDeviceStability _adaptiveDeviceStability = new();
    private static readonly object AdaptiveDeviceMemorySync = new();
    private static AdaptiveDeviceMemory? _adaptiveDeviceMemory;
    private (string Codec, bool Hardware)? _adaptiveDeviceActualDecoder;

    /// <summary>
    /// 新媒体的自适应初始化：重置每媒体的状态机与预算，
    /// 「自动」偏好且无手动指定时挂接四维决策与显示/设备封顶，否则本媒体不自动调档。
    /// </summary>
    private void PrepareAdaptivePlayback()
    {
        _adaptiveQuality = new(AdaptiveBandwidthHistory.Session);
        _adaptiveNodeMark = null;
        _adaptiveNodeSettleUntil = default;
        _adaptiveHasLoadedOnce = false;
        _adaptiveSwitchWork = Task.CompletedTask;
        _adaptiveSwitchReason = AdaptiveQualityReason.None;
        _seamlessVideoActive = false;
        _seamlessRetries = 0;
        _adaptiveDeviceWindow = new();
        _adaptiveDeviceVerdict = null;
        _adaptiveDevicePlayback = Guid.NewGuid();
        _adaptiveDeviceStability = new();
        _adaptiveDeviceActualDecoder = null;
        lock (_adaptiveCapsSync)
        {
            _adaptiveLoggedCap = null;
        }

        if (_sourceResolver is not IAdaptiveQualityResolver adaptive)
        {
            _adaptiveAutomaticIntent = false;
            SuspendAdaptiveCaps();
            return;
        }

        _adaptiveAutomaticIntent = SettingsToolkit.ReadLocalSetting(SettingNames.PreferQuality, PreferQualityType.Auto) == PreferQualityType.Auto
            && !(_snapshot?.PreferQuality is > 0);
        _adaptiveQuality.SetAutomatic(_adaptiveAutomaticIntent);
        adaptive.AdaptiveStartQualityProvider = _adaptiveAutomaticIntent ? ProvideAdaptiveStartQuality : null;
        ConfigureAdaptiveCaps();
    }

    /// <summary>
    /// 起播四维决策的宿主侧入口：取源器在「自动」起播时调用。
    /// 决策由纯状态机产出并在此记录（SelectStart 自带 OnStartSelected 语义）。
    /// </summary>
    private int? ProvideAdaptiveStartQuality(IReadOnlyList<AdaptiveQualityCandidate> candidates, int audioBandwidth, double speed)
    {
        if (!_adaptiveAutomaticIntent || candidates.Count == 0)
        {
            return null;
        }

        var cap = ReadAutomaticCap(candidates, speed, loading: true);
        var decision = _adaptiveQuality.SelectStart(NetworkNow, candidates, audioBandwidth, speed, cap);
        if (decision.Action != AdaptiveQualityAction.Start)
        {
            return null;
        }

        AdaptiveQualityDiagnostics.LogDecision(logger, decision);
        return decision.ToQuality;
    }

    /// <summary>
    /// 每秒采样驱动的运行期决策：与故障切换共用中继字节级证据，
    /// 带宽不足扳机（故障切换策略上报）直接 latch 进样本；设备窗口超载在自动模式下纠偏降档。
    /// 升降档决策交给无缝执行管线，全程不打断播放、不弹提示。
    /// </summary>
    private void ObserveAdaptiveQuality(TimeSpan now, NetworkSample sample, PlaybackCacheSample cache, CdnFailoverDecision nodeDecision)
    {
        if (!CanMonitorNetwork || _sourceResolver is not IAdaptiveQualityResolver adaptive
            || _sourceResolver is not MediaSourceResolverBase resolver
            || resolver.CurrentStreams is not { Video: not null } streams
            || Player is not { } player || Session.IsClosing || Session.IsReleased)
        {
            return;
        }

        var automatic = SettingsToolkit.ReadLocalSetting(SettingNames.PreferQuality, PreferQualityType.Auto) == PreferQualityType.Auto
            && _adaptiveAutomaticIntent && !(_snapshot?.PreferQuality is > 0);
        var relayingVideo = player.IsRelaying(MpvRelayStreamKind.Video);
        _adaptiveQuality.SetAutomatic(automatic && relayingVideo);

        var videoStats = player.GetSelectedRelayStatistics(MpvRelayStreamKind.Video) ?? player.GetRelayStatistics(MpvRelayStreamKind.Video);
        var audioStats = player.GetSelectedRelayStatistics(MpvRelayStreamKind.Audio) ?? player.GetRelayStatistics(MpvRelayStreamKind.Audio);
        var videoNode = videoStats?.Current.Url ?? streams.Video.Url;
        var nodeChanged = _adaptiveNodeMark is { } mark && mark.Quality == streams.Quality && mark.VideoNode != videoNode;
        var nodeSettling = (_adaptiveHasLoadedOnce && _failover.IsAwaitingLoad)
            || nodeDecision.Action is CdnFailoverAction.SwitchNode or CdnFailoverAction.RefreshPlayUrl
            || now < _adaptiveNodeSettleUntil;
        if (nodeChanged)
        {
            _adaptiveNodeSettleUntil = now + AdaptiveQualityThresholds.NodeObservationSettle;
        }

        _adaptiveNodeMark = (streams.Quality, videoNode);

        var audioRate = audioStats?.BytesPerSecond ?? 0;
        var throughput = ((videoStats?.BytesPerSecond ?? sample.DownloadRate) + audioRate) * AdaptiveQualityThresholds.BitsPerByte;
        var reloading = IsConnecting || !player.IsPlaybackInitialized;
        var switching = !_adaptiveSwitchWork.IsCompleted;
        var bandwidthLimited = nodeDecision.Action == CdnFailoverAction.ReportBandwidthLimited;
        var limitedRate = bandwidthLimited && _failover.DownloadRate is { } mainRate
            ? (mainRate + audioRate) * AdaptiveQualityThresholds.BitsPerByte
            : (double?)null;
        var observation = new AdaptiveQualitySample(streams.Quality, streams.AudioBandwidth, streams.StandardAudioBandwidth, sample.PlaybackRate,
            cache.CacheSeconds, throughput, videoStats?.ThroughputObservation, sample.PausedForCache, sample.UserPaused, sample.Seeking,
            switching, reloading, nodeSettling, bandwidthLimited, limitedRate, nodeChanged);
        var candidates = adaptive.GetAdaptiveCandidates();
        var speed = sample.PlaybackRate;
        var cap = ReadAutomaticCap(candidates, speed, loading: false);
        var decision = _adaptiveQuality.OnSample(now, observation, candidates, cap);

        // 设备过载窗口：掉帧/音画偏移累计成证据后纠偏，与网络带宽证据正交。
        ObserveAdaptiveDeviceDecoder(sample.DeviceReading, candidates, streams.Quality);
        var deviceSample = new AdaptiveDeviceSample(sample.DeviceReading, speed, cache.CacheSeconds,
            Playing: !sample.CoreIdle && !reloading, Paused: sample.UserPaused, Seeking: sample.Seeking,
            PausedForCache: sample.PausedForCache || cache.PausedForCache, Switching: switching, Reloading: reloading,
            Minimized: _adaptiveWindowMinimized);
        var deviceWindow = _adaptiveDeviceWindow.OnSample(sample.DeviceReading.Timestamp == default ? now : sample.DeviceReading.Timestamp, deviceSample);
        if (deviceWindow is { } window)
        {
            if (window.Verdict != AdaptiveDeviceVerdict.Ok || _adaptiveDeviceVerdict != window.Verdict)
            {
                AdaptiveQualityDiagnostics.LogDeviceWindow(logger, window);
            }

            _adaptiveDeviceVerdict = window.Verdict;
            if (window.Verdict == AdaptiveDeviceVerdict.Overloaded)
            {
                var deviceDecision = _adaptiveQuality.OnDeviceOverload(now, observation, candidates, window.FramesPerSecond, automatic && relayingVideo, cap);
                if (deviceDecision is { } down)
                {
                    decision = down;
                }
                else if (automatic && decision.Action == AdaptiveQualityAction.Up)
                {
                    decision = decision with { Action = AdaptiveQualityAction.Hold, ToQuality = decision.FromQuality, Reason = AdaptiveQualityReason.DeviceCap };
                }
            }
        }

        ObserveAdaptiveDeviceMemory(now, sample, deviceSample, deviceWindow, candidates, automatic);
        if (decision.ReportCap)
        {
            AdaptiveQualityDiagnostics.LogDecision(logger, decision);
        }

        if (decision.Action is not (AdaptiveQualityAction.Up or AdaptiveQualityAction.Down) || !automatic)
        {
            return;
        }

        AdaptiveQualityDiagnostics.LogDecision(logger, decision);
        ExecuteAdaptiveSwitch(decision, candidates);
    }

    /// <summary>
    /// 升降档执行管线：目标优先走内核无缝切换（预取分片 + 虚拟关键帧边界重映射，
    /// 不整源重载、不清缓存）；结果按纯策略分类——提交/忽略/稍后重试/降级重载。
    /// HDR/杜比视界/杜比/Hi-Res 受限目标或受限额定，一律传统重载。
    /// </summary>
    private void ExecuteAdaptiveSwitch(AdaptiveQualityDecision decision, IReadOnlyList<AdaptiveQualityCandidate> candidates)
    {
        if (!IsSessionCurrent() || _sourceResolver is not IAdaptiveQualityResolver adaptive
            || Player is not { } player)
        {
            return;
        }

        _adaptiveSwitchReason = decision.Reason;
        var isCurrent = CapturePlaybackValidity();
        var version = Interlocked.Read(ref _networkEpoch);
        var work = RunAdaptiveSwitchAsync(decision, adaptive, player, isCurrent, version);
        _adaptiveSwitchWork = ObserveAdaptiveSwitchAsync(work, decision, isCurrent, version);
    }

    private async Task ObserveAdaptiveSwitchAsync(Task work, AdaptiveQualityDecision decision, Func<bool> isCurrent, long version)
    {
        try
        {
#pragma warning disable VSTHRD003 // 切换任务由本会话持有，等待它不阻塞 UI 线程。
            await work;
#pragma warning restore VSTHRD003
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Playback | adaptive switch crashed error={Error}", ex.GetType().Name);
            queue.TryEnqueue(() =>
            {
                if (isCurrent() && version == Interlocked.Read(ref _networkEpoch))
                {
                    // 执行管线崩溃视同未提交：预算不计，下一采样周期重新评估。
                    _adaptiveQuality.OnDiscontinuity(NetworkNow);
                }
            });
        }
    }

    private async Task RunAdaptiveSwitchAsync(AdaptiveQualityDecision decision, IAdaptiveQualityResolver adaptive,
        Richasy.MpvKernel.Player.MpvPlayer player, Func<bool> isCurrent, long version)
    {
        await Task.Yield();
        if (!isCurrent() || version != Interlocked.Read(ref _networkEpoch))
        {
            return;
        }

        // HDR/杜比视界/杜比/Hi-Res 不在无感范围：当前档位或目标受限时直接传统重载。
        var currentRestricted = decision.FromQuality is AdaptiveQualityThresholds.HdrQuality or AdaptiveQualityThresholds.DolbyVisionQuality;
        var target = adaptive.BuildSeamlessVideoTarget(decision.ToQuality);
        var seamlessAvailable = !currentRestricted
            && target is { Restrictions: MpvSeamlessRestrictions.None }
            && player.IsRelaying(MpvRelayStreamKind.Video)
            && player.IsPlaybackInitialized && player.PlaybackState != Richasy.MpvKernel.Core.Enums.MpvPlayerState.Paused;
        if (!seamlessAvailable)
        {
            await ReloadForAdaptiveAsync(decision, isCurrent, version);
            return;
        }

        var result = await player.SwitchVideoAsync(target!);
        if (!isCurrent() || version != Interlocked.Read(ref _networkEpoch))
        {
            return;
        }

        queue.TryEnqueue(() =>
        {
            if (!isCurrent() || version != Interlocked.Read(ref _networkEpoch))
            {
                return;
            }

            var stablePlayback = player.IsPlaybackInitialized && player.PlaybackState != Richasy.MpvKernel.Core.Enums.MpvPlayerState.Paused;
            var action = SeamlessSwitchPolicy.Decide(result, true, _seamlessRetries, stablePlayback);
            switch (action)
            {
                case SeamlessSwitchAction.Commit:
                    _seamlessRetries = 0;
                    CommitAdaptiveSeamless(decision, adaptive, player);
                    break;
                case SeamlessSwitchAction.RetryVideo:
                    _seamlessRetries++;
                    _ = RunAdaptiveSwitchAsync(decision, adaptive, player, isCurrent, version);
                    break;
                case SeamlessSwitchAction.Defer:
                    _seamlessRetries = 0;
                    DeferAdaptiveUpgrade(decision, result);
                    break;
                case SeamlessSwitchAction.Reload:
                    _seamlessRetries = 0;
                    if (SeamlessSwitchPolicy.ShouldDeferUpgrade(result, action, silent: true, video: true, decision.FromQuality, decision.ToQuality))
                    {
                        DeferAdaptiveUpgrade(decision, result);
                        break;
                    }

                    _ = ReloadForAdaptiveAsync(decision, isCurrent, version);
                    break;
                default:
                    _seamlessRetries = 0;
                    break;
            }
        });
    }

    /// <summary>
    /// 无缝切换内核已提交：取流侧状态对齐到新档位，选择快照/候选表/清晰度菜单静默跟随，
    /// 预算计数按真实档位变化记账；此后的原地换节点走路由到中继当前选中流。
    /// </summary>
    private void CommitAdaptiveSeamless(AdaptiveQualityDecision decision, IAdaptiveQualityResolver adaptive, Richasy.MpvKernel.Player.MpvPlayer player)
    {
        // 内核预取阶段的故障轮换会让目标流注册在与候选表首个未试项不同的节点上：
        // 提交完成后选中键的中继统计立即可用（注册即携带起始上游，无需等待流量），
        // 以内核实际选中回填而非让取流侧猜测。统计不可用时保持猜测，
        // 采样循环的 SyncSelectionWithRelay 对账兜底校正。
        var kernelSelectedUrl = player.GetSelectedRelayStatistics(MpvRelayStreamKind.Video)?.Current.Url;
        adaptive.AdoptSeamlessVideoStream(decision.ToQuality, kernelSelectedUrl);
        _seamlessVideoActive = true;
        _adaptiveDeviceWindow.OnDiscontinuity(NetworkNow);
        _adaptiveDeviceStability.Reset();
        // 换档后 cache-speed 的码率含义变化：速率窗与缓存趋势不重置会污染故障切换的预测。
        _failover.OnStreamsChanged(NetworkNow);
        if (decision.FromQuality != decision.ToQuality)
        {
            _adaptiveQuality.OnSelectionCompleted(NetworkNow, decision.FromQuality, decision.ToQuality, _adaptiveSwitchReason);
        }

        SyncQualitySelectionMarker(decision.ToQuality);
    }

    /// <summary>升档失败不值得打断播放：留在原档交给重试冷却（30 秒、每目标最多 3 次）。</summary>
    private void DeferAdaptiveUpgrade(AdaptiveQualityDecision decision, MpvSeamlessSwitchResult result)
    {
        if (decision.Action != AdaptiveQualityAction.Up)
        {
            // 降档失败不能无限重试无缝：交回给重载路径由下一采样周期驱动。
            _adaptiveQuality.OnDiscontinuity(NetworkNow);
            return;
        }

        var deferred = _adaptiveQuality.OnUpgradeDeferred(NetworkNow, decision.ToQuality);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Playback | abr upgrade-deferred to={Quality} reason={Reason} retry-in-secs={Retry} attempts={Attempts}",
                decision.ToQuality, result.Reason, deferred.RetryInSeconds, deferred.Attempts);
        }
    }

    /// <summary>
    /// 降级重载兜底：与故障切换重载共用 <see cref="PlaybackRefreshController"/> 的单飞准入（#270），
    /// 任一重载在途时后到的一方被挡下丢弃——不排队。
    /// 丢弃对双方都安全：故障切换重载在途说明网络证据即将被新节点改写，
    /// 自适应错过本次降级后由下一采样周期按新证据重新评估；
    /// 自适应重载在途时故障切换决策本就在 <see cref="ApplyFailoverDecision"/> 被放弃。
    /// 钉档与沉淀窗是副作用，只在取源代理里于准入后生效，被挡下的尝试不留痕迹。
    /// 重载汇入 UI 线程执行：纯状态机由每秒采样在 UI 线程喂入，后台直接改状态会与采样竞争。
    /// </summary>
    private async Task ReloadForAdaptiveAsync(AdaptiveQualityDecision decision, Func<bool> isCurrent, long version)
    {
        await Task.Yield();
        if (!isCurrent() || version != Interlocked.Read(ref _networkEpoch))
        {
            return;
        }

        // 完成源把切换任务链到重载真正结束：重载期间采样保持 switching，
        // 状态机不会在同一证据上再产出第二次重载决策。
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.TryEnqueue(() => _ = CompleteAdaptiveReloadAsync(decision, isCurrent, version, completion)))
        {
            completion.TrySetResult();
        }

#pragma warning disable VSTHRD003 // 切换任务由本会话持有，等待它不阻塞 UI 线程。
        await completion.Task;
#pragma warning restore VSTHRD003
    }

    private async Task CompleteAdaptiveReloadAsync(AdaptiveQualityDecision decision, Func<bool> isCurrent, long version, TaskCompletionSource completion)
    {
        try
        {
            if (!isCurrent() || version != Interlocked.Read(ref _networkEpoch)
                || _sourceResolver is not MediaSourceResolverBase resolver)
            {
                return;
            }

            var reloaded = false;
            await _playbackRefresh.RefreshAsync(
                token =>
                {
                    // 重放链路跨取源与原生加载：在播放器真正进入加载之前，
                    // 用不连续性沉淀窗压住采样循环，避免同一降档证据重复触发第二次重载。
                    _adaptiveQuality.OnDiscontinuity(NetworkNow);
                    _adaptiveDeviceWindow.OnDiscontinuity(NetworkNow);
                    _adaptiveDeviceStability.Reset();
                    // 钉档必须在取源之前：刷新克隆继承该档位后按它出流（#264）。
                    resolver.SetAdaptiveTargetQuality(decision.ToQuality);
                    return resolver.RefreshSourceAsync(token);
                },
                async (source, ct) =>
                {
                    reloaded = await ReopenPlaybackAsync(source, ct,
                        () => isCurrent() && version == Interlocked.Read(ref _networkEpoch), explicitStartPosition: null);
                },
                () => isCurrent() && version == Interlocked.Read(ref _networkEpoch) && ReferenceEquals(resolver, _sourceResolver),
                ex =>
                {
                    logger.LogWarning("Playback | adaptive reload failed error={Error}", ex.GetType().Name);
                    _adaptiveQuality.OnDiscontinuity(NetworkNow);
                });
            if (!reloaded || !isCurrent() || version != Interlocked.Read(ref _networkEpoch))
            {
                return;
            }

            if (decision.FromQuality != decision.ToQuality)
            {
                _adaptiveQuality.OnSelectionCompleted(NetworkNow, decision.FromQuality, decision.ToQuality, _adaptiveSwitchReason);
            }

            SyncQualitySelectionMarker(decision.ToQuality);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Playback | adaptive reload crashed error={Error}", ex.GetType().Name);
            _adaptiveQuality.OnDiscontinuity(NetworkNow);
        }
        finally
        {
            completion.TrySetResult();
        }
    }

    /// <summary>清晰度菜单静默跟随自动调档：不触发选择回调，只更新选中标记。</summary>
    private void SyncQualitySelectionMarker(int quality)
    {
        foreach (var item in Sources)
        {
            item.IsSelected = item.Data.Quality == quality;
        }

        SelectedSource = Sources.FirstOrDefault(p => p.IsSelected);
    }

    /// <summary>
    /// 手动选择清晰度即退出本媒体的自动模式：钉档清空，状态机不再产出决策，
    /// 换新媒体时自动模式按偏好重新评估。
    /// </summary>
    private void ExitAdaptiveAutomatic()
    {
        if (_sourceResolver is MediaSourceResolverBase resolver)
        {
            resolver.SetAdaptiveTargetQuality(null);
        }

        _adaptiveAutomaticIntent = false;
        _adaptiveQuality.SetAutomatic(false);
    }

    private AdaptiveDeviceMemory ReadAdaptiveDeviceMemory()
    {
        lock (AdaptiveDeviceMemorySync)
        {
            _adaptiveDeviceMemory ??= AdaptiveDeviceMemory.Parse(SettingsToolkit.ReadLocalSetting(SettingNames.AdaptiveDeviceCapMemory, ""));
            var changed = _adaptiveDeviceMemory.SyncSettings((int)SettingsToolkit.ReadLocalSetting(SettingNames.PreferDecode, PreferDecodeType.Auto),
                (int)SettingsToolkit.ReadLocalSetting(SettingNames.MpvBuiltInProfile, MpvBuiltInProfile.HighQuality), LogAdaptiveDeviceMemory);
            changed |= _adaptiveDeviceMemory.Expire(DateTimeOffset.UtcNow, LogAdaptiveDeviceMemory);
            if (changed)
            {
                SaveAdaptiveDeviceMemory();
            }

            return _adaptiveDeviceMemory;
        }
    }

    private static void SaveAdaptiveDeviceMemory()
    {
        if (_adaptiveDeviceMemory is not null)
        {
            SettingsToolkit.WriteLocalSetting(SettingNames.AdaptiveDeviceCapMemory, _adaptiveDeviceMemory.Serialize());
        }
    }

    private void LogAdaptiveDeviceMemory(AdaptiveDeviceMemoryEvent item)
        => AdaptiveQualityDiagnostics.LogDeviceMemory(logger, item);

    /// <summary>从 mpv 的 hwdec 读取真实解码器，喂给设备记忆的编码键控上限。</summary>
    private void ObserveAdaptiveDeviceDecoder(AdaptiveDeviceReading reading, IReadOnlyList<AdaptiveQualityCandidate> candidates, int quality)
    {
        if (string.IsNullOrEmpty(reading.HardwareDecoder))
        {
            return;
        }

        var codec = candidates.FirstOrDefault(candidate => candidate.Quality == quality)?.Codec ?? "";
        lock (AdaptiveDeviceMemorySync)
        {
            var memory = ReadAdaptiveDeviceMemory();
            _adaptiveDeviceActualDecoder = (codec, reading.HardwareDecoder != "no");
            if (memory.ObserveDecoder(codec, reading.HardwareDecoder != "no"))
            {
                SaveAdaptiveDeviceMemory();
            }
        }
    }

    private AdaptiveQualityDeviceCap ReadAdaptiveDeviceCap(IReadOnlyList<AdaptiveQualityCandidate> candidates, double speed)
    {
        lock (AdaptiveDeviceMemorySync)
        {
            var memory = ReadAdaptiveDeviceMemory();
            var software = SettingsToolkit.ReadLocalSetting(SettingNames.PreferDecode, PreferDecodeType.Auto) == PreferDecodeType.Software;
            double Read(string codec)
            {
                var hardware = _adaptiveDeviceActualDecoder is { } actual && actual.Codec == codec
                    ? actual.Hardware : software ? false : memory.LastDecoder(codec);
                return hardware is { } hw ? memory.Read(codec, hw, DateTimeOffset.UtcNow, LogAdaptiveDeviceMemory) * 0.9 : 0;
            }

            var cap = new AdaptiveQualityDeviceCap(_adaptiveQuality.DeviceMaximumPixelRate, speed,
                AvcMaximum: Read("avc"), HevcMaximum: Read("hevc"), Av1Maximum: Read("av1"));
            return cap with
            {
                Quality = cap.IsLimited ? candidates.Where(candidate => candidate.IsEligible && cap.Allows(candidate))
                    .OrderByDescending(candidate => candidate.PixelRate).ThenByDescending(candidate => candidate.Quality).FirstOrDefault()?.Quality : null,
            };
        }
    }

    /// <summary>
    /// 设备记忆的喂送与验证：超载按编码×软硬解记账（跨播放确认后才生效封顶），
    /// 稳定窗口内不再掉帧则清除记忆——解码能力记忆 7 天过期由 Expire 保证。
    /// </summary>
    private void ObserveAdaptiveDeviceMemory(TimeSpan now, NetworkSample sample, AdaptiveDeviceSample deviceSample,
        AdaptiveDeviceWindowResult? window, IReadOnlyList<AdaptiveQualityCandidate> candidates, bool automatic)
    {
        var current = _sourceResolver is MediaSourceResolverBase resolver && resolver.CurrentStreams is { } streams
            ? candidates.FirstOrDefault(candidate => candidate.Quality == streams.Quality) : null;
        var hardware = sample.DeviceReading.HardwareDecoder;
        var fps = sample.DeviceReading.FramesPerSecond;
        if (current is null || string.IsNullOrEmpty(hardware) || fps is not > 0 || !double.IsFinite(fps.Value))
        {
            _adaptiveDeviceStability.Reset();
            return;
        }

        lock (AdaptiveDeviceMemorySync)
        {
            var memory = ReadAdaptiveDeviceMemory();
            var hw = hardware != "no";
            var overloaded = window?.Verdict == AdaptiveDeviceVerdict.Overloaded;
            var rate = current.Pixels * fps.Value;
            if (overloaded && automatic)
            {
                memory.Overloaded(current.Codec, hw, rate, _adaptiveDevicePlayback, DateTimeOffset.UtcNow, LogAdaptiveDeviceMemory);
                SaveAdaptiveDeviceMemory();
            }

            var remembered = memory.Read(current.Codec, hw, DateTimeOffset.UtcNow, LogAdaptiveDeviceMemory);
            var valid = deviceSample.Playing && !deviceSample.Paused && !deviceSample.Seeking && !deviceSample.PausedForCache
                && !deviceSample.Switching && !deviceSample.Reloading && !deviceSample.Minimized && deviceSample.CacheSeconds >= 5
                && sample.DeviceReading.FrameDrops is >= 0 && sample.DeviceReading.Avsync is { } sync && double.IsFinite(sync);
            if (_adaptiveDeviceStability.OnSample(now, current.Codec, hw, rate * deviceSample.Speed, remembered, valid, overloaded, deviceSample.Speed)
                && memory.Clear(current.Codec, hw, LogAdaptiveDeviceMemory))
            {
                SaveAdaptiveDeviceMemory();
            }
        }
    }
}



