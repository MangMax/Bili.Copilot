// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.PlaybackRouting;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Toolkits;
using Microsoft.Extensions.Logging;
using Richasy.MpvKernel;
using Richasy.MpvKernel.Core;
using Richasy.MpvKernel.Core.Enums;
using Richasy.MpvKernel.Core.Models;
using Richasy.MpvKernel.Player.Models;
using System.Globalization;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 播放中自动换 CDN 节点的监视器（#263）：1 秒采样 mpv 播放/缓存状态喂给
/// <see cref="CdnFailoverPolicy"/> 纯逻辑状态机，决策在后台上静默执行——
/// 中转运行在内核播放器内（MpvMediaSource.Relay），能原地换节点/原地重签就不打断播放
/// （mpv 完全无感），失败才降级为传统 loadfile 重载。
/// 不打断播放、不弹提示；限次与冷却由策略模块保证。
/// </summary>
public sealed partial class PlayerViewModel
{
    private readonly CdnFailoverPolicy _failover = new();
    private CancellationTokenSource? _failoverCts;
    private NetworkSampler? _networkSampler;
    private long _networkEpoch;
    private volatile MpvCacheStateEventArgs? _networkCacheState;
    private MpvError? _deferredLoadError;

    // 音频停滞判定：位置推进而音轨不送达的证据窗口。
    private (TimeSpan Time, double Position)? _audioProgressMark;
    private TimeSpan? _audioStarvedSince;
    private bool _wasSeekingSample;

    private static TimeSpan NetworkNow => TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>
    /// 点播（视频/PGC）播放才监视；直播与本地媒体走既有恢复路径。
    /// 中转不可用（回环无法启动/地址不支持）时自动降级为 loadfile 重载，机制全部保留。
    /// </summary>
    private bool CanMonitorNetwork
        => !IsLive && !IsDownloadedPlayback
            && _sourceResolver is VideoMediaSourceResolver or PgcMediaSourceResolver;

    private void StartNetworkMonitor()
    {
        StopNetworkMonitor();
        if (!CanMonitorNetwork || Client is not { IsDisposed: false } client || Session.IsClosing || Session.IsReleased)
        {
            return;
        }

        _failover.Reset();
        _failoverCts = new CancellationTokenSource();
        _deferredLoadError = null;
        _audioProgressMark = null;
        _audioStarvedSince = null;
        _wasSeekingSample = false;
        _networkCacheState = null;
        client.ReachFileLoading += OnNetworkFileLoading;
        client.ReachFileLoaded += OnNetworkFileLoaded;
        client.FileFailed += OnNetworkFileFailed;
        client.ReachFileEnd += OnNetworkFileEnded;
        if (Player is { } player)
        {
            player.RelayUpstreamFailed += OnRelayUpstreamFailed;
            player.SeamlessRelayUpstreamFailed += OnRelayUpstreamFailed;
        }

        _networkSampler = new NetworkSampler(client, () => Player, sample => PostNetworkEvent(() => TakeNetworkSample(sample)));
        _networkSampler.Start();
    }

    private void StopNetworkMonitor()
    {
        Interlocked.Increment(ref _networkEpoch);
        // cts 只取消不 Dispose：在途的自动决策执行与音轨缺失检查还持有它，
        // 它们随后自行退出；CancellationTokenSource 无定时器时纯托管对象，交给 GC。
        var cts = _failoverCts;
        _failoverCts = null;
        cts?.Cancel();
        if (Client is { } client)
        {
            client.ReachFileLoading -= OnNetworkFileLoading;
            client.ReachFileLoaded -= OnNetworkFileLoaded;
            client.FileFailed -= OnNetworkFileFailed;
            client.ReachFileEnd -= OnNetworkFileEnded;
        }

        if (Player is { } player)
        {
            player.RelayUpstreamFailed -= OnRelayUpstreamFailed;
            player.SeamlessRelayUpstreamFailed -= OnRelayUpstreamFailed;
        }

        // 采样器字段保留：释放路径的 JoinNetworkSamplerAsync 还要等它退出，
        // 下一个媒体起播时被新实例替换（旧循环已停，完成状态无人等待亦无妨）。
        _networkSampler?.Stop();
    }

    partial void CancelNetworkFailover()
    {
        Interlocked.Increment(ref _networkEpoch);
        _failover.Abandon();
        _failoverCts?.Cancel();
    }

    /// <summary>
    /// 释放路径汇入点：采样器循环停止后才允许销毁 mpv 客户端。
    /// 采样器最坏情况被一次原生 RPC 阻塞，汇合设上限，超时不再等待（客户端释放后原生读取会失败退出）。
    /// </summary>
    private async Task JoinNetworkSamplerAsync()
    {
        var sampler = _networkSampler;
        if (sampler is null)
        {
            return;
        }

        try
        {
#pragma warning disable VSTHRD003 // 汇合点语义就是有意识地等待别处启动的采样循环。
            await sampler.Completion.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
#pragma warning restore VSTHRD003
        }
        catch (TimeoutException)
        {
            logger.LogWarning("播放网络采样器未在时限内退出");
        }

        if (ReferenceEquals(_networkSampler, sampler))
        {
            _networkSampler = null;
        }
    }

    // 事件到达于 mpv 事件线程：先进 UI 线程，再按代际决定是否还有效。
    private void PostNetworkEvent(Action handler)
    {
        var epoch = Interlocked.Read(ref _networkEpoch);
        queue.TryEnqueue(() =>
        {
            if (epoch == Interlocked.Read(ref _networkEpoch) && IsSessionCurrent())
            {
                handler();
            }
        });
    }

    private void OnNetworkFileLoading(object? sender, EventArgs e)
        => PostNetworkEvent(() =>
        {
            _networkCacheState = null;
            _deferredLoadError = null;
            _failover.OnFileLoading(NetworkNow);
            // 整源加载一律离开无缝选中态：新文件的视频走原始中转键。
            _seamlessVideoActive = false;
        });

    private void OnNetworkFileLoaded(object? sender, EventArgs e)
        => PostNetworkEvent(() =>
        {
            _deferredLoadError = null;
            _failover.OnFileLoaded(NetworkNow);
            _adaptiveHasLoadedOnce = true;
            ScheduleAudioMissingCheck();
        });

    /// <summary>
    /// 音轨缺失确认：独立音轨挂载失败时 mpv 照常起播，只是永远无声。
    /// 起播 <see cref="PlaybackNetworkPolicy.AudioTrackConfirmDelay"/> 后轨列表里仍没有音轨，
    /// 视为音轨节点不可达，交给策略换音频节点。判定失败（查询失败/已释放）宁可不做，不误判。
    /// </summary>
    private void ScheduleAudioMissingCheck()
    {
        if (_sourceResolver?.CurrentStreams is not { Audio: not null, Video: not null }
            || _failoverCts is not { } cts || cts.IsCancellationRequested
            || Client is not { IsDisposed: false } client)
        {
            return;
        }

        var epoch = Interlocked.Read(ref _networkEpoch);
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(PlaybackNetworkPolicy.AudioTrackConfirmDelay, cts.Token);
                var tracks = await client.GetTracksAsync();
                var hasAudio = tracks.IsSuccess && tracks.Value.Any(track => track.Type == MpvTrackType.Audio);
                if (!hasAudio && !client.IsDisposed)
                {
                    PostNetworkEvent(() =>
                    {
                        if (epoch == Interlocked.Read(ref _networkEpoch))
                        {
                            ApplyFailoverDecision(_failover.OnAudioMissing(NetworkNow, BuildStreamAvailability()));
                        }
                    });
                }
            }
            catch
            {
                // 轨道查询失败只影响音轨缺失判定，播放本身不受影响。
            }
        });
    }

    private void OnNetworkFileFailed(object? sender, MpvError e)
    {
        // 只有地址能背锅的失败才进策略：打不开，或者它不是媒体。
        // 解码器或输出失败在每个节点上都会同样失败。
        if (e is not (MpvError.LoadingFailed or MpvError.UnknownFormat))
        {
            return;
        }

        PostNetworkEvent(() =>
        {
            ApplyFailoverDecision(_failover.OnFileFailed(NetworkNow, BuildStreamAvailability()));
        });
    }

    private void OnNetworkFileEnded(object? sender, EventArgs e)
        => PostNetworkEvent(() =>
        {
            _failover.OnFileEnded();
            if (!_failover.IsAwaitingLoad)
            {
                // 加载阶段已结束且没有自动处理在途：被延迟的错误终归要呈现。
                ShowDeferredLoadError();
            }
        });

    /// <summary>
    /// 中转自行放弃某地址：选择快照跟随到实际在用的节点，
    /// 过期地址不算节点的错（在每个节点上都会同样失败）。
    /// </summary>
    private void OnRelayUpstreamFailed(object? sender, MpvRelayUpstreamFailedEventArgs e)
        => PostNetworkEvent(() =>
        {
            if (!ReferenceEquals(sender, Player) || _sourceResolver is not MediaSourceResolverBase resolver
                || resolver.CurrentStreams is not { } streams)
            {
                return;
            }

            var expiring = streams.Deadline - DateTimeOffset.UtcNow < PlaybackNetworkPolicy.MinimumUrlLifetime;
            var kind = e.Kind == MpvRelayStreamKind.Video ? PlaybackStreamKind.Video : PlaybackStreamKind.Audio;
            if (!resolver.NoteRelayFailover(kind, e.Failure.Failed.Url, e.Failure.Current.Url, blame: !expiring))
            {
                return;
            }

            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "播放网络：中转自行换节点 reason={Reason} from={From} to={To} stream={Stream} mode=relay",
                    e.Failure.Reason, e.Failure.Failed.Label, e.Failure.Current.Label,
                    kind == PlaybackStreamKind.Video ? "video" : "audio");
            }
        });

    private void TakeNetworkSample(NetworkSample sample)
    {
        // seek 上沿先复位重缓冲序列：seek 会清空前向缓存，之后的等待不是节点失败的证据。
        if (sample.Seeking && !_wasSeekingSample)
        {
            _failover.OnSeek(NetworkNow);
            _adaptiveQuality.OnDiscontinuity(NetworkNow);
            _adaptiveDeviceWindow.OnDiscontinuity(NetworkNow);
            _adaptiveDeviceStability.Reset();
        }

        _wasSeekingSample = sample.Seeking;
        var cache = _networkCacheState;
        var forwardBytes = cache?.FwBytes ?? 0;
        var cacheSeconds = sample.CacheDuration ?? DeriveCacheSeconds(cache, sample.Position);
        var streams = _sourceResolver?.CurrentStreams;
        var mainBandwidth = streams is { Video: not null } ? streams.VideoBandwidth : streams?.AudioBandwidth ?? 0;

        // 中转统计的下载速率是 mpv 只能从自己缓存估计的真实上游速率。
        var relayed = streams is { Video: not null }
            ? Player?.GetRelayStatistics(MpvRelayStreamKind.Video)
            : streams is { Audio: not null } ? Player?.GetRelayStatistics(MpvRelayStreamKind.Audio) : null;
        SyncSelectionWithRelay();
        var playback = new PlaybackCacheSample(
            sample.UserPaused,
            sample.PausedForCache,
            sample.Seeking,
            cache?.EofCached == true,
            cacheSeconds,
            forwardBytes,
            relayed?.BytesPerSecond > 0 ? relayed.Value.BytesPerSecond : sample.DownloadRate,
            mainBandwidth > 0 ? mainBandwidth / 8d * sample.PlaybackRate : 0,
            sample.Position,
            null,
            null,
            sample.Duration)
        {
            CoreIdle = sample.CoreIdle,
            SelectedRelayStalled = DetectSelectedRelayStall(sample),
        };
        var decision = _failover.OnSample(NetworkNow, playback, BuildStreamAvailability());
        ApplyFailoverDecision(decision, playback);
        ObserveAdaptiveQuality(NetworkNow, sample, playback, decision);
    }

    private double DeriveCacheSeconds(MpvCacheStateEventArgs? cache, double position)
    {
        if (cache is null)
        {
            return 0;
        }

        foreach (var range in cache.SeekableRanges)
        {
            if (position >= range.Start - 0.5 && position < range.End)
            {
                return Math.Max(0, range.End - position);
            }
        }

        return 0;
    }

    /// <summary>
    /// 独立音轨停滞判定：播放位置在推进，而音频中转流长时间没有任何送达，
    /// 且音频文件尚未被完整送达（完整送达后静默是正常的）。
    /// mpv 只对主文件暂停缓冲，干瘪的独立音轨在那里不可见，必须由中转统计兜底。
    /// </summary>
    private PlaybackStreamKind? DetectSelectedRelayStall(NetworkSample sample)
    {
        // 只有视频为主、音频独立挂载的 DASH 形态才存在音轨停滞问题。
        if (_sourceResolver?.CurrentStreams is not { Audio: not null, Video: not null }
            || sample.UserPaused || sample.Seeking
            || Player is not { } player
            || !player.IsRelaying(MpvRelayStreamKind.Audio))
        {
            _audioProgressMark = null;
            _audioStarvedSince = null;
            return null;
        }

        var audio = player.GetRelayStatistics(MpvRelayStreamKind.Audio);
        if (audio is not { } stats)
        {
            return null;
        }

        var fullyDelivered = stats.Length is { } length && stats.ForwardBytes >= length;
        var quiet = stats.BytesPerSecond <= 0 && stats.DeliveredBytesPerSecond <= 0
            && (stats.LastDeliveredAt is null || DateTimeOffset.UtcNow - stats.LastDeliveredAt.Value > TimeSpan.FromSeconds(4))
            && (stats.LastByteReceivedAt is null || DateTimeOffset.UtcNow - stats.LastByteReceivedAt.Value > TimeSpan.FromSeconds(4));
        if (fullyDelivered || !quiet || sample.Position < 1)
        {
            _audioProgressMark = null;
            _audioStarvedSince = null;
            return null;
        }

        // 画面必须真实推进才判定：暂停/卡住的视频不算音频的错。
        var now = NetworkNow;
        if (_audioProgressMark is not { } mark || Math.Abs(sample.Position - mark.Position) >= 1.0)
        {
            _audioProgressMark = (now, sample.Position);
            _audioStarvedSince = null;
            return null;
        }

        if (now - mark.Time < PlaybackNetworkPolicy.AudioStallTimeout + TimeSpan.FromSeconds(3))
        {
            return null;
        }

        // 接近文件尾时音频可能先播完，不做判定。
        if (sample.Duration > 0 && sample.Duration - sample.Position < PlaybackNetworkPolicy.AudioStallEndMargin.TotalSeconds)
        {
            return null;
        }

        _audioStarvedSince ??= now;
        return now - _audioStarvedSince.Value >= PlaybackNetworkPolicy.AudioStallTimeout
            ? PlaybackStreamKind.Audio
            : null;
    }

    private StreamAvailability BuildStreamAvailability()
    {
        var streams = _sourceResolver?.CurrentStreams;
        var lifetime = streams?.Deadline is { } deadline ? deadline - DateTimeOffset.UtcNow : (TimeSpan?)null;
        return new StreamAvailability(
            streams?.Video is not null,
            streams?.Audio is not null,
            streams?.VideoRemaining ?? 0,
            streams?.AudioRemaining ?? 0,
            lifetime);
    }

    /// <summary>
    /// 中转自行轮换后把选择快照对齐到中转实际在用的节点（不归咎）：
    /// 事件可能先于样本到达而错过，采样路径定期对账。
    /// </summary>
    private void SyncSelectionWithRelay()
    {
        if (_sourceResolver is not MediaSourceResolverBase resolver || Player is not { } player)
        {
            return;
        }

        // 无缝切换生效后视频走在选中轨的中继键上：对账必须读选中键统计，
        // 原始键在提交后不再轮换，读它会把选择快照拖回旧地址。
        if ((player.GetSelectedRelayStatistics(MpvRelayStreamKind.Video) ?? player.GetRelayStatistics(MpvRelayStreamKind.Video)) is { } video)
        {
            resolver.NoteRelayFailover(PlaybackStreamKind.Video, video.Current.Url, video.Current.Url, blame: false);
        }

        if (player.GetRelayStatistics(MpvRelayStreamKind.Audio) is { } audio)
        {
            resolver.NoteRelayFailover(PlaybackStreamKind.Audio, audio.Current.Url, audio.Current.Url, blame: false);
        }
    }

    private void ApplyFailoverDecision(CdnFailoverDecision decision, PlaybackCacheSample sample = default)
    {
        if (decision.Action == CdnFailoverAction.None)
        {
            return;
        }

        if (!IsSessionCurrent() || !CanMonitorNetwork || _playbackRefresh.IsRefreshing)
        {
            _failover.Abandon();
            return;
        }

        var reason = decision.Reason.ToString();
        if (decision.Action == CdnFailoverAction.GiveUp)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("播放网络：自动换节点放弃 reason={Reason} attempts={Attempts}", reason, decision.Attempt);
            }

            if (decision.Reason is CdnFailoverReason.OpenFailed or CdnFailoverReason.OpenTimeout)
            {
                _deferredLoadError ??= MpvError.LoadingFailed;
            }

            ShowDeferredLoadError();
            return;
        }

        if (decision.Action == CdnFailoverAction.ReportBandwidthLimited)
        {
            if (logger.IsEnabled(LogLevel.Information))
            {
                var download = (_failover.DownloadRate ?? 0) * 8 / 1000;
                var required = sample.RequiredRate * 8 / 1000;
                logger.LogInformation(
                    "播放网络：带宽不足 dl-kbps={DownloadKbps} need-kbps={RequiredKbps} qn={Quality} attempts={Attempts}",
                    download.ToString("0", CultureInfo.InvariantCulture),
                    required.ToString("0", CultureInfo.InvariantCulture),
                    _sourceResolver?.CurrentStreams?.Quality ?? 0,
                    decision.Attempt);
            }

            return;
        }

        var token = _failoverCts?.Token ?? CancellationToken.None;
        var epoch = Interlocked.Read(ref _networkEpoch);
        var work = decision.Action == CdnFailoverAction.SwitchNode
            ? ExecuteNodeSwitchAsync(decision, reason, epoch, token)
            : ExecutePlayUrlRefreshAsync(decision, reason, epoch, token);
        _ = ObserveFailoverWorkAsync(work);
    }

    private async Task ObserveFailoverWorkAsync(Task work)
    {
        try
        {
#pragma warning disable VSTHRD003 // 决策执行任务由本会话持有，等待它不阻塞 UI 线程。
            await work;
#pragma warning restore VSTHRD003
        }
        catch (OperationCanceledException)
        {
            _failover.Abandon();
        }
        catch (Exception ex)
        {
            logger.LogWarning("播放网络：换节点执行失败 {Error}", ex.GetType().Name);
            _failover.Abandon();
        }
    }

    /// <summary>
    /// 原地换节点：内核中转在已送达字节处向下一候选续传，mpv 的缓存与位置全部保留。
    /// 失败（无剩余候选/中转未知该地址/媒体不在中转）降级为传统 loadfile 重载。
    /// </summary>
    private async Task ExecuteNodeSwitchAsync(CdnFailoverDecision decision, string reason, long epoch, CancellationToken token)
    {
        await Task.Yield();
        token.ThrowIfCancellationRequested();
        if (epoch != Interlocked.Read(ref _networkEpoch) || !IsSessionCurrent()
            || _sourceResolver is not MediaSourceResolverBase resolver || Player is not { } player)
        {
            _failover.Abandon();
            return;
        }

        var kind = decision.Stream == PlaybackStreamKind.Video ? MpvRelayStreamKind.Video : MpvRelayStreamKind.Audio;
        if (!player.IsRelaying(kind))
        {
            // 媒体没有走中转（回环不可用或地址不支持）：原地切换无从谈起，直接降级重载。
            await ReloadForFailoverAsync(decision, reason, epoch, null, rejectCurrent: true);
            return;
        }

        // 先推进本地选择：切换前在用的节点被放弃（记入已试表与冷却），
        // 无论内核切换成败，重载取址都不再选它。
        var next = resolver.MoveToNextStream(decision.Stream);
        // 无缝切换生效后视频走在虚拟轨的中继键上：原地换节点必须路选中流，
        // 否则内核查无原始键地址，静默失败退化成重载打断播放。
        var switched = next is not null && (_seamlessVideoActive && kind == MpvRelayStreamKind.Video
            ? player.TrySwitchSelectedRelayNode(kind, next.Url)
            : player.TrySwitchRelayNode(kind, next.Url));
        if (switched)
        {
            _failover.OnSwitchedInPlace(NetworkNow);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation(
                    "播放网络：换节点 reason={Reason} stream={Stream} to={Category} attempt={Attempt} mode=relay",
                    reason, decision.Stream, next.Category, decision.Attempt);
            }

            return;
        }

        await ReloadForFailoverAsync(decision, reason, epoch, null, rejectCurrent: next is null);
    }

    /// <summary>
    /// 原地重签：重新请求播放地址并整体替换中转的上游表，mpv 无感。
    /// 中转不接受新表（长度不符/全不可达/媒体不在中转）时降级为传统重载，
    /// 复用已经取到的新源，不重复请求播放地址。
    /// </summary>
    private async Task ExecutePlayUrlRefreshAsync(CdnFailoverDecision decision, string reason, long epoch, CancellationToken token)
    {
        await Task.Yield();
        if (_sourceResolver is not MediaSourceResolverBase resolver || Player is not { } player)
        {
            _failover.Abandon();
            return;
        }

        MpvMediaSource? fresh = null;
        try
        {
            fresh = await resolver.RefreshSourceAsync(token);
        }
        catch (OperationCanceledException)
        {
            _failover.Abandon();
            return;
        }
        catch (Exception ex)
        {
            logger.LogWarning("播放网络：重新取址失败 {Error}", ex.GetType().Name);
        }

        token.ThrowIfCancellationRequested();
        if (epoch != Interlocked.Read(ref _networkEpoch) || !IsSessionCurrent() || fresh is null)
        {
            _failover.Abandon();
            return;
        }

        var updated = false;
        try
        {
            // 无缝切换生效后视频走在虚拟轨上：整体替换原始键的上游表
            // 触不到实际在播的流，假成功会让刷新决策落空——此时直接走重载，
            // 重载经 PrepareRelayedLoad 注册中转且不丢播放位置。
            updated = !_seamlessVideoActive && await player.TryUpdateRelayAsync(fresh, token);
        }
        catch (Exception ex)
        {
            logger.LogWarning("播放网络：中转重签失败 {Error}", ex.GetType().Name);
        }

        token.ThrowIfCancellationRequested();
        if (!updated)
        {
            // 降级重载复用刚取到的新源：地址表已是最新，重载不再请求第二次。
            await ReloadForFailoverAsync(decision, reason, epoch, fresh, rejectCurrent: false);
            return;
        }

        if (epoch != Interlocked.Read(ref _networkEpoch) || !IsSessionCurrent())
        {
            _failover.Abandon();
            return;
        }

        _failover.OnSwitchedInPlace(NetworkNow);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("播放网络：重签地址 reason={Reason} attempt={Attempt} mode=relay", reason, decision.Attempt);
        }
    }

    /// <summary>
    /// 降级路径：与手动刷新共用 <see cref="PlaybackRefreshController"/> 的单飞准入与代际防护，
    /// 位置/倍速/音量的保留逻辑与手动刷新一致；重载经由内核 PrepareRelayedLoad 注册中转，
    /// 播放留在中转通道内。prefetched 为原地重签已取到的新源时不再重复取址。
    /// </summary>
    private async Task ReloadForFailoverAsync(CdnFailoverDecision decision, string reason, long epoch, MpvMediaSource? prefetched, bool rejectCurrent)
    {
        if (_sourceResolver is not MediaSourceResolverBase resolver || !IsPlaybackRefreshAvailable)
        {
            _failover.Abandon();
            ShowDeferredLoadError();
            return;
        }

        if (rejectCurrent)
        {
            // 重载同样意味着放弃当前节点：记入冷却，重载取址时它被排到最后。
            resolver.RejectCurrentStream(decision.Stream);
        }

        var isCurrent = CapturePlaybackValidity();
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("播放网络：降级重载 reason={Reason} attempt={Attempt} mode=reload", reason, decision.Attempt);
        }

        if (prefetched is not null)
        {
            await _playbackRefresh.RefreshAsync(
                _ => Task.FromResult(prefetched),
                (source, ct) => ReopenPlaybackAsync(source, ct, () => isCurrent() && epoch == Interlocked.Read(ref _networkEpoch), explicitStartPosition: null),
                () => isCurrent() && epoch == Interlocked.Read(ref _networkEpoch) && ReferenceEquals(resolver, _sourceResolver),
                ReportPlaybackRefreshFailure);
            return;
        }

        await _playbackRefresh.RefreshAsync(
            resolver.RefreshSourceAsync,
            (source, ct) => ReopenPlaybackAsync(source, ct, () => isCurrent() && epoch == Interlocked.Read(ref _networkEpoch), explicitStartPosition: null),
            () => isCurrent() && epoch == Interlocked.Read(ref _networkEpoch) && ReferenceEquals(resolver, _sourceResolver),
            ReportPlaybackRefreshFailure);
    }

    private void ShowDeferredLoadError()
    {
        if (_deferredLoadError is null || !IsSessionCurrent())
        {
            return;
        }

        _deferredLoadError = null;
        if (!IsConnecting && ErrorMessage is null)
        {
            ErrorMessage = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.MpvErrorLoadingFailed);
            CheckBlackBackgroundVisible();
        }
    }

    /// <summary>采样线程读到的原始数据。</summary>
    private readonly record struct NetworkSample(
        bool UserPaused,
        bool PausedForCache,
        bool Seeking,
        bool CoreIdle,
        double Position,
        double Duration,
        double PlaybackRate,
        double DownloadRate,
        double? CacheDuration,
        BiliCopilot.UI.Resolvers.AdaptiveDeviceReading DeviceReading = default);

    /// <summary>
    /// 后台采样循环：typed 异步 API 为主，同步原生字符串属性补足缓存时长与暂停标志。
    /// 绝不触碰 UI；结果经 PostNetworkEvent 回 UI 线程消费。
    /// </summary>
    private sealed class NetworkSampler
    {
        private readonly MpvClient _client;
        private readonly Func<Richasy.MpvKernel.Player.MpvPlayer?> _getPlayer;
        private readonly Action<NetworkSample> _publish;
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _stopped;

        public NetworkSampler(MpvClient client, Func<Richasy.MpvKernel.Player.MpvPlayer?> getPlayer, Action<NetworkSample> publish)
        {
            _client = client;
            _getPlayer = getPlayer;
            _publish = publish;
        }

#pragma warning disable VSTHRD003 // 汇合点语义就是有意识地暴露给释放路径等待的采样循环任务。
        public Task Completion => _completion.Task;
#pragma warning restore VSTHRD003

        public void Start() => _ = RunAsync();

        public void Stop() => _stopped = true;

        private static string? ReadNativeString(MpvClient client, string property)
        {
            try
            {
                var value = client.GetPropertyString(property);
                return string.IsNullOrEmpty(value) ? null : value;
            }
            catch
            {
                return null;
            }
        }

        private async Task RunAsync()
        {
            try
            {
                using var timer = new PeriodicTimer(PlaybackNetworkPolicy.SampleInterval);
                while (!_stopped && await timer.WaitForNextTickAsync().ConfigureAwait(false))
                {
                    if (_stopped || _client.IsDisposed)
                    {
                        break;
                    }

                    var player = _getPlayer();
                    if (player is null || !ReferenceEquals(player.Client, _client))
                    {
                        continue;
                    }

                    var state = await _client.GetPlayerStateAsync().ConfigureAwait(false);
                    var position = await _client.GetCurrentPositionAsync().ConfigureAwait(false);
                    var duration = await _client.GetDurationAsync().ConfigureAwait(false);
                    var speed = await _client.GetSpeedAsync().ConfigureAwait(false);
                    if (_stopped || _client.IsDisposed)
                    {
                        break;
                    }

                    var playerState = state.IsSuccess ? state.Value : MpvPlayerState.Idle;
                    // cache-speed 没有 typed API，走同步字符串属性：读取发生在采样线程，
                    // 客户端销毁前由 JoinNetworkSamplerAsync 汇入。
                    var cacheSpeed = double.TryParse(ReadNativeString(_client, "cache-speed"), CultureInfo.InvariantCulture, out var rate)
                        && double.IsFinite(rate) ? rate : 0;
                    double? cacheDuration = null;
                    if (double.TryParse(ReadNativeString(_client, "demuxer-cache-duration"), CultureInfo.InvariantCulture, out var seconds)
                        && double.IsFinite(seconds))
                    {
                        cacheDuration = seconds;
                    }

                    var userPaused = playerState == MpvPlayerState.Paused
                        || string.Equals(ReadNativeString(_client, "pause"), "yes", StringComparison.OrdinalIgnoreCase);
                    // 设备证据（#264）：掉帧计数/音画偏移/容器帧率/真实解码器，
                    // 设备窗口与编码键控的记忆封顶以此判定解码过载。
                    long? frameDrops = long.TryParse(ReadNativeString(_client, "frame-drop-count"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var drops)
                        ? drops : null;
                    double? avsync = double.TryParse(ReadNativeString(_client, "avsync"), NumberStyles.Float, CultureInfo.InvariantCulture, out var sync)
                        && double.IsFinite(sync) ? sync : null;
                    double? containerFps = double.TryParse(ReadNativeString(_client, "container-fps"), NumberStyles.Float, CultureInfo.InvariantCulture, out var fps)
                        && double.IsFinite(fps) ? fps : null;
                    var hardwareDecoder = ReadNativeString(_client, "hwdec-current");
                    var sample = new NetworkSample(
                        userPaused,
                        playerState == MpvPlayerState.Buffering,
                        playerState == MpvPlayerState.Seeking,
                        playerState == MpvPlayerState.Idle,
                        position.IsSuccess ? position.Value : 0,
                        duration.IsSuccess ? duration.Value : 0,
                        speed.IsSuccess && speed.Value > 0 ? speed.Value : 1,
                        cacheSpeed,
                        cacheDuration,
                        new(frameDrops, avsync, containerFps, hardwareDecoder, TimeSpan.FromMilliseconds(Environment.TickCount64)));
                    _publish(sample);
                }
            }
            catch
            {
                // 采样停止只影响自动换节点，播放本身不受影响。
            }
            finally
            {
                _completion.TrySetResult();
            }
        }
    }
}
