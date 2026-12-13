// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Live;
using BiliCopilot.UI.Logging;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.PlaybackRouting;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Player;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Humanizer;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models.Media;
using Richasy.MpvKernel;
using Richasy.MpvKernel.Core;
using Richasy.MpvKernel.Core.Enums;
using Richasy.MpvKernel.Core.Models;
using Richasy.WinUIKernel.Share.Base;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Windows.Media;
using Windows.Storage.Streams;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 播放器视图模型.
/// </summary>
public sealed partial class PlayerViewModel
{
    partial void ReportPlaybackRefreshFailure(Exception exception)
    {
        if (IsLive)
        {
            var kind = exception is LivePlaybackUnavailableException unavailable
                ? unavailable.Kind
                : LivePlaybackFailureClassifier.ClassifyPlayback(exception);
            logger.LogWarning(exception, "直播刷新播放失败：{Kind}", kind);
            ShowLivePlaybackFailure(LivePlaybackFailureClassifier.ToLiveFailureKind(kind), canRetry: true);
            return;
        }

        logger.LogWarning(exception, "刷新播放失败");
        Window?.ShowTip(exception.Message, InfoType.Error);
    }

    /// <summary>
    /// 初始化播放器.
    /// </summary>
    /// <returns><see cref="Task"/>.</returns>
    private async Task InitializeInternalAsync()
    {
        if (Connector is null)
        {
            Connector = _snapshot.Type switch
            {
                BiliMediaType.Video => new VideoConnectorViewModel(this),
                BiliMediaType.Pgc => new PgcConnectorViewModel(this),
                BiliMediaType.Live => new LiveConnectorViewModel(this),
                _ => default,
            };

            if (Connector != null)
            {
                Connector.PlaylistInitialized += OnConnectorPlaylistInitialized;
                Connector.NewMediaRequest += OnConnectorNewMediaRequest;
                Connector.RequestOpenExtraPanel += OnRequestOpenExtraPanel;
                Connector.PropertiesUpdated += OnConnectorPropertiesUpdated;
            }
        }

        Subtitles.Clear();
        IsSubtitleEmpty = true;

        if (Client?.IsDisposed != false)
        {
            _nativeMp = new Windows.Media.Playback.MediaPlayer();
            _nativeMp.CommandManager.IsEnabled = false; // 禁用原生播放器的命令管理器.
            _smtc = _nativeMp.SystemMediaTransportControls;
            _smtc.IsEnabled = true; // 启用系统媒体控制.
            _smtc.IsPlayEnabled = true;
            _smtc.IsPauseEnabled = true;
            _smtc.ButtonPressed += OnSmtcButtonPressed;
            var gpuNames = AppToolkit.GetGpuNames();
            HasNvidiaGpu = gpuNames.Any(p => p.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase));
            var mpvPath = SettingsToolkit.ReadLocalSetting(SettingNames.CustomLibmpvPath, string.Empty);
            if (string.IsNullOrEmpty(mpvPath) || !File.Exists(mpvPath))
            {
                var architecture = RuntimeInformation.ProcessArchitecture;
                var identifier = architecture == Architecture.Arm64 ? "arm64" : "x64";
                mpvPath = Path.Combine(Package.Current.InstalledPath, "Assets", "libmpv", identifier, "libmpv-2.dll");
            }

            var configPath = string.Empty;
            var decodeType = SettingsToolkit.ReadLocalSetting(SettingNames.PreferDecode, PreferDecodeType.Auto);
            if (decodeType == PreferDecodeType.Custom)
            {
                configPath = await AppToolkit.EnsureMpvConfigExistAsync();
            }

            var hasCustomConfig = !string.IsNullOrEmpty(configPath);
            var d3d11AdapterSetting = SettingsToolkit.ReadLocalSetting(SettingNames.D3D11AdapterName, "Auto");
            var vulkanDeviceSetting = SettingsToolkit.ReadLocalSetting(SettingNames.VulkanDeviceName, "Auto");
            var preferredAdapterName = MpvGpuAdapterPolicy.SelectPreferredAdapterName(
                decodeType, hasCustomConfig, d3d11AdapterSetting, vulkanDeviceSetting);
            var adapterSelection = await DxgiRenderAdapterQuery.TryQueryAdapterAsync(preferredAdapterName);
            var gpuAdapterPlan = MpvGpuAdapterPolicy.Resolve(
                decodeType, hasCustomConfig, d3d11AdapterSetting, vulkanDeviceSetting, adapterSelection);
            var renderAdapter = adapterSelection.Adapter;

            var options = new MpvInitializeOptions
            {
                UseConfig = false,
                LoadScripts = true,
            };
            Client = await MpvClient.CreateAsync(mpvPath, options, logger: MpvLogging.CreateLogger());
            _mediaDisplaySource?.Dispose();
            _mediaDisplaySource = new(Client, queue, Window!.BeginRatioMedia, Window.UpdateRatioMedia);
            Client.ErrorOccurred += OnClientErrorOccurred;
            Client.CacheStateChanged += OnClientCacheStateChanged;
            Client.Shutdown += OnClientShutdown;
            // 新建的 MpvClient 存活：复位死闸门，#228 的重建路径走这里恢复命令通道。
            _playbackCoreGate.Reset();
            SetSubtitleDelaySecondsCommand.Execute(SubtitleDelaySeconds);

            if (decodeType == PreferDecodeType.Auto)
            {
                await Client.SetVideoOutputAsync(VideoOutputType.GpuNext);
                await Client.SetGpuApiAsync(GpuApiType.D3D11);
                await Client.SetGpuContextAsync(GpuContextType.Auto);
                await Client.SetHardwareDecodeAsync(HardwareDecodeType.Auto);
            }
            else if (decodeType == PreferDecodeType.D3D11)
            {
                await Client.SetVideoOutputAsync(VideoOutputType.GpuNext);
                await Client.SetGpuApiAsync(GpuApiType.D3D11);
                await Client.SetGpuContextAsync(GpuContextType.D3D11);
                await Client.SetHardwareDecodeAsync(HardwareDecodeType.D3D11va);
            }
            else if (decodeType == PreferDecodeType.D3D12)
            {
                await Client.SetVideoOutputAsync(VideoOutputType.GpuNext);
                await Client.SetGpuApiAsync(GpuApiType.D3D11);
                await Client.SetGpuContextAsync(GpuContextType.D3D11);
                await Client.SetHardwareDecodeAsync(HardwareDecodeType.D3D12vaCopy);
            }
            else if (decodeType == PreferDecodeType.NVDEC)
            {
                await Client.SetVideoOutputAsync(VideoOutputType.GpuNext);
                await Client.SetGpuApiAsync(GpuApiType.D3D11);
                await Client.SetGpuContextAsync(GpuContextType.D3D11);
                await Client.SetHardwareDecodeAsync(HardwareDecodeType.Nvdec);
            }
            else if (decodeType == PreferDecodeType.Vulkan)
            {
                await Client.SetVideoOutputAsync(VideoOutputType.GpuNext);
                await Client.SetGpuApiAsync(GpuApiType.Vulkan);
                await Client.SetGpuContextAsync(GpuContextType.WindowsVulkan);
                await Client.SetHardwareDecodeAsync(HardwareDecodeType.Vulkan);
            }
            else if (decodeType == PreferDecodeType.Software)
            {
                await Client.SetHardwareDecodeAsync(HardwareDecodeType.None);
            }

            if (gpuAdapterPlan.EffectiveD3D11Adapter is not null)
            {
                await Client.SetD3D11AdapterAsync(gpuAdapterPlan.EffectiveD3D11Adapter);
            }

            if (gpuAdapterPlan.EffectiveVulkanDevice is not null)
            {
                await Client.SetVulkanDeviceAsync(gpuAdapterPlan.EffectiveVulkanDevice);
            }

            await Client.SetMuteAsync(IsMute);

            if (!string.IsNullOrEmpty(configPath))
            {
                var configLines = await File.ReadAllLinesAsync(configPath);
                MaxVolume = 130;

                // 查找以 volume-max 开头的行，获取等号后面的数字值.
                var volumeMaxLine = Array.Find(configLines, line => line.TrimStart().StartsWith("volume-max", StringComparison.OrdinalIgnoreCase));
                if (volumeMaxLine != null)
                {
                    // 提取等号后的数字值（等号后可能跟着空格）.
                    var match = Regex.Match(volumeMaxLine, @"=\s*(\d+(\.\d+)?)");
                    if (match.Success && double.TryParse(match.Groups[1].Value, out var maxVolume))
                    {
                        MaxVolume = maxVolume;
                    }
                }

                await Client.SetConfigFileAsync(configPath);
            }
            else
            {
                // 未使用自定义配置文件时，使用附加设置.
                var preferAudioChannelLayout = SettingsToolkit.ReadLocalSetting(SettingNames.PreferAudioChannelLayout, Richasy.MpvKernel.Core.Enums.AudioChannelLayoutType.Auto);
                if (preferAudioChannelLayout != AudioChannelLayoutType.Auto)
                {
                    if (preferAudioChannelLayout == AudioChannelLayoutType.Custom)
                    {
                        await Client.SetAudioChannelLayoutAsync(AudioChannelLayoutType.Custom, ["7.1", "5.1", "stereo"]);
                    }
                    else
                    {
                        await Client.SetAudioChannelLayoutAsync(preferAudioChannelLayout);
                    }
                }

                await ApplyDemuxerCacheProfileAsync(Client);

                var profile = SettingsToolkit.ReadMpvBuiltInProfile();
                var renderProfile = MpvRenderProfilePolicy.Decide(profile, renderAdapter, hasCustomConfig: false);
                if (renderProfile.UseFast)
                {
                    await Client.SetLoadAutoProfilesAsync(true);
                    await Client.SetBuiltInProfileAsync("fast");
                }

                if (logger.IsEnabled(LogLevel.Information))
                {
                    var adapterApplied = gpuAdapterPlan.EffectiveD3D11Adapter is not null
                        ? "d3d11"
                        : gpuAdapterPlan.EffectiveVulkanDevice is not null
                            ? "vulkan"
                            : "none";
                    logger.LogInformation(
                        "Playback | render-profile setting={Setting} applied={Applied} vendor=0x{Vendor:x4} dedicated-mb={DedicatedMb} reason={Reason} adapter-requested={AdapterRequested} adapter-matched={AdapterMatched} adapter-applied={AdapterApplied}",
                        profile.ToString().ToLowerInvariant(),
                        renderProfile.UseFast ? "fast" : "default",
                        renderAdapter.VendorId,
                        renderAdapter.DedicatedMebibytes,
                        renderProfile.Reason,
                        adapterSelection.WasPreferredRequested ? "true" : "false",
                        adapterSelection.AdapterMatched ? "true" : "false",
                        adapterApplied);
                }

                var hrSeek = SettingsToolkit.ReadLocalSetting(SettingNames.HrSeek, HrSeekType.Default);
                await Client.SetHrSeekAsync(hrSeek);

                MaxVolume = SettingsToolkit.ReadLocalSetting(SettingNames.MaxVolume, 100d);
                await Client.SetMaxVolumeAsync(Convert.ToInt32(MaxVolume));

                var audioExclusive = SettingsToolkit.ReadLocalSetting(SettingNames.AudioExclusiveEnabled, false);
                await Client.SetAudioExclusiveAsync(audioExclusive);
            }

            var logLevel = SettingsToolkit.ReadLocalSetting(SettingNames.MpvLogLevel, MpvLogLevel.Warn);
            await Client.SetLogLevelAsync(logLevel);
            await Client.UseIdleAsync(true);
            await Client.UseKeepOpenAsync(true);
            await Client.SetTlsVerifyAsync(false);
            await Client.SetAutoCreatePlaylistAsync(AutoCreatePlaylistKind.No);
        }

        if (_rightKeyLongPressTimer == null)
        {
            _rightKeyLongPressTimer = queue.CreateTimer();
            _rightKeyLongPressTimer.Interval = TimeSpan.FromMilliseconds(RightKeyLongPressDelay);
            _rightKeyLongPressTimer.Tick += OnRightKeyLongPressTimerTick;
        }

        if (_tripleTimer == null)
        {
            _tripleTimer = queue.CreateTimer();
            _tripleTimer.Interval = TimeSpan.FromSeconds(0.2);
            _tripleTimer.Tick += OnTripleTimerTick;
        }

        if (_volumeCommitTimer == null)
        {
            _volumeCommitTimer = queue.CreateTimer();
            _volumeCommitTimer.Interval = TimeSpan.FromMilliseconds(VolumeCommitDelay);
            _volumeCommitTimer.Tick += OnVolumeCommitTimerTick;
        }
    }

    private void OnVolumeCommitTimerTick(DispatcherQueueTimer sender, object args)
    {
        sender.Stop();
        CommitPendingVolume();
    }

    private void ScheduleVolumeCommit(double volume)
    {
        _volumeCommitTracker.Record(volume);
        if (_volumeCommitTimer == null)
        {
            return;
        }

        _volumeCommitTimer.Stop();
        _volumeCommitTimer.Start();
    }

    private void CommitPendingVolume()
    {
        if (_volumeCommitTracker.TryTakePending(out var volume))
        {
            SettingsToolkit.WriteLocalSetting(SettingNames.PlayerVolume, volume);
        }
    }

    private void FlushPendingVolume()
    {
        if (_volumeCommitTimer != null)
        {
            _volumeCommitTimer.Tick -= OnVolumeCommitTimerTick;
            _volumeCommitTimer.Stop();
            _volumeCommitTimer = null;
        }

        CommitPendingVolume();
    }

    private void OnRightKeyLongPressTimerTick(DispatcherQueueTimer sender, object args)
    {
        if (_isRightKeyDown && !_isRightKeyTripleSpeed)
        {
            _isRightKeyTripleSpeed = true;
            TripleSpeedCommand.Execute(default);
        }

        _rightKeyLongPressTimer?.Stop();
    }

    private void OnTripleTimerTick(DispatcherQueueTimer sender, object args)
    {
        // 检查鼠标左键是否在按，同时检查键盘右方向键是否在按.
        var isLeftMouseClick = (PInvoke.GetAsyncKeyState(0x01) & 0x8000) != 0;
        var isRightArrowKeyPressed = (PInvoke.GetAsyncKeyState(0x27) & 0x8000) != 0;
        if (IsHoldingSpeedChanging && !isLeftMouseClick && !isRightArrowKeyPressed && !IsTouching)
        {
            RestoreSpeedCommand.Execute(default);
        }
    }

    private void OnConnectorPropertiesUpdated(object? sender, PlayerInformationUpdatedEventArgs e)
    {
        _mediaMetadata = e;
        ListeningCover = e.Cover as Uri;
        var video = sender as VideoConnectorViewModel;
        ListeningPartTitle = video?.ListeningPartTitle;
        ListeningPartDuration = video?.ListeningPartDuration ?? 0;
        var author = video is null ? e.Subtitle : video.ListeningAuthor;
        ListeningAuthor = author;
        ListeningSubtitle = ListeningPartTitle is null ? author
            : string.IsNullOrWhiteSpace(author) ? ListeningPartTitle : $"{author} · {ListeningPartTitle}";
        UpdateSystemMediaMetadata();
    }

    private void UpdateSystemMediaMetadata()
    {
        if (_smtc is null || _mediaMetadata is not { } e)
        {
            return;
        }

        var updater = _smtc.DisplayUpdater;
        if (IsAudioOnly)
        {
            // 听视频时系统媒体浮层按「音乐」展示，标题、作者与封面仍然来自当前稿件。
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = e.Title ?? string.Empty;
            updater.MusicProperties.Artist = ListeningSubtitle ?? string.Empty;
        }
        else
        {
            updater.Type = MediaPlaybackType.Video;
            updater.VideoProperties.Title = e.Title;
            updater.VideoProperties.Subtitle = e.Subtitle;
        }

        if (e.Cover is RandomAccessStreamReference streamRef)
        {
            updater.Thumbnail = streamRef;
        }
        else if (e.Cover is Uri uri)
        {
            updater.Thumbnail = RandomAccessStreamReference.CreateFromUri(uri);
        }
        else
        {
            updater.Thumbnail = null;
        }

        updater.Update();
    }

    private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var action = args.Button switch
        {
            SystemMediaTransportControlsButton.Play or SystemMediaTransportControlsButton.Pause => SmtcPlayerAction.PlayPause,
            SystemMediaTransportControlsButton.Next => SmtcPlayerAction.Next,
            SystemMediaTransportControlsButton.Previous => SmtcPlayerAction.Previous,
            _ => SmtcPlayerAction.None,
        };

        // 入队到执行之间可能已经关闭、换集或替换播放器；入队前捕获会话，执行时复查。
        var isCurrent = CapturePlaybackValidity();
        queue.TryEnqueue(() => RunSmtcAction(action, isCurrent));
    }

    partial void ExecuteSmtcPlayerAction(SmtcPlayerAction action)
    {
        if (action is SmtcPlayerAction.PlayPause)
        {
            PlayPauseCommand.Execute(default);
        }
        else if (action == SmtcPlayerAction.Next && IsNextButtonEnabled)
        {
            PlayNextCommand.Execute(default);
        }
        else if (action == SmtcPlayerAction.Previous && IsPrevButtonEnabled)
        {
            PlayPreviousCommand.Execute(default);
        }
    }

    private void OnClientCacheStateChanged(object? sender, MpvCacheStateEventArgs e)
    {
        // 缓存快照同时喂给自动换节点监视器（mpv 事件线程写入，UI 线程读取）。
        _networkCacheState = e;
        CacheStateChanged?.Invoke(this, e);
    }

    /// <summary>
    /// mpv 核心退出（MPV_EVENT_SHUTDOWN）时触发：标记会话 dead，
    /// 后续一切发往 <see cref="Client"/>/<see cref="Player"/> 的命令在入口短路（#225），
    /// 界面保持可交互并显示可重试错误，而不是冻死只能任务管理器强杀。
    /// </summary>
    private void OnClientShutdown(object? sender, EventArgs e)
    {
        // 会话级不可逆：首个 Shutdown 即把闸门置 dead，重复事件只走幂等分支。
        var first = _playbackCoreGate.MarkDead();
        if (first && logger.IsEnabled(LogLevel.Information))
        {
            var media = _snapshot is { } snapshot ? DescribeSnapshot(snapshot) : "unknown";
            logger.LogInformation("播放核心已退出（MpvClient.Shutdown），会话已标记 dead：{Media}", media);
        }

        // MpvClient 在 mpv 事件线程上派发；错误状态只写可观察属性，
        // CommunityToolkit 的生成代码会按所在线程派发 PropertyChanged，
        // 这里统一回 UI 线程，避免从后台线程写绑定状态。
        queue.TryEnqueue(() =>
        {
            if (!IsConnecting)
            {
                UpdateTaskbarPlayback();
            }

            IsConnecting = false;
            // 错误操作按钮走「重新加载」：与标题栏刷新共用 #228 的完整重建入口。
            _playbackUnavailableAction = PlaybackUnavailableAction.ReloadCore;
            ErrorActionText = ResourceToolkit.GetLocalizedString(StringNames.RefreshPlayback);
            HasErrorAction = true;
            ErrorMessage = ResourceToolkit.GetLocalizedString(StringNames.PlaybackCoreExited);
            RefreshPlaybackCommand.NotifyCanExecuteChanged();
            CheckBlackBackgroundVisible();
        });
    }

    private async void OnClientErrorOccurred(object? sender, MpvError e)
    {
        // 关闭或换集之后到达的错误只属于旧会话：既不重播，也不写旧会话的界面状态。
        var isCurrent = CapturePlaybackValidity();
        if (IsLive)
        {
            // 直播 Duration 恒小于 1：不能走"坏源重播一次"的分支，
            // 该分支会拿同一个失效地址重播并把 _isBroken 永久置位。
            if (_playbackRefresh.IsRefreshing)
            {
                return;
            }

            var playbackFailure = LiveNativePlaybackFailure.Classify(e);
            var attempt = _liveNativeAttempt;
            queue.TryEnqueue(() =>
            {
                if (attempt == _liveNativeAttempt)
                {
                    RunLivePlaybackRecovery(playbackFailure, isCurrent);
                }
            });
            return;
        }

        if (e == MpvError.TlsError)
        {
            if (!_isTlsFailed)
            {
                _isTlsFailed = true;
                return;
            }

            return;
        }

        if (isCurrent() && Player.Duration < 1 && !_isBroken && !IsPlaybackCommandBlocked())
        {
            // 自动换节点接管加载期错误（#263）：策略正在为打开结果负责时，
            // 错误只记为延迟呈现——换节点/重签成功则用户无感，放弃时才显示；
            // 同一地址的裸重播在中转模式下没有意义，不再触发。
            if (CanMonitorNetwork)
            {
                if (_failover.IsAwaitingLoad)
                {
                    _deferredLoadError ??= e;
                    return;
                }
            }

            _isBroken = true;
            await Player.ReplayAsync();
            return;
        }

        queue.TryEnqueue(() =>
        {
            if (!isCurrent())
            {
                return;
            }

            var errorContent = e switch
            {
                MpvError.Nomem => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorNoMemory),
                MpvError.Uninitialized => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorUninitialized),
                MpvError.LoadingFailed => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorLoadingFailed),
                MpvError.AoInitFailed => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorAudioFailed),
                MpvError.VoInitFailed => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorVideoFailed),
                MpvError.NothingToPlay => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorNotingToPlay),
                MpvError.UnknownFormat => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorUnknownFormat),
                MpvError.Unsupported => ResourceToolkit.GetLocalizedString(StringNames.MpvErrorUnsupported),
                _ => default,
            };

            if (!string.IsNullOrEmpty(errorContent) && !_playbackCoreGate.IsCoreDead
                && (Player.Duration < 1 || e == MpvError.PassthroughFormatUnsupported))
            {
                ErrorMessage = errorContent;
            }
            else
            {
                WarningOccurred?.Invoke(this, ResourceToolkit.GetLocalizedString(StringNames.MpvErrorGeneric));
            }

            CheckBlackBackgroundVisible();
        });
    }

    /// <summary>
    /// 直播错误恢复：先换候选，候选耗尽重新取址，仍失败才交给用户手动重试。
    /// 与手动刷新共用 <c>PlaybackRefreshController</c> 的单飞准入，不新建播放器。
    /// </summary>
    private void RunLivePlaybackRecovery(LivePlaybackFailureKind kind, Func<bool> isCurrent)
    {
        if (!isCurrent() || IsLiveRoomTerminal || _sourceResolver is not LiveMediaSourceResolver resolver || _playbackRefresh.IsRefreshing)
        {
            // 已下播/被切断：房间事件是权威状态，不再自动重连或自动刷新。
            return;
        }

        if (Player?.PlaybackState == MpvPlayerState.Paused || !_liveWatchdog.TryBeginRecovery(GetLiveRecoveryTime()))
        {
            return;
        }

        var action = resolver.NotifyPlaybackFailure(kind);
        if (action is LiveRecoveryAction.AdvanceCandidate or LiveRecoveryAction.ReRequestPlayUrl)
        {
            _ = ObserveLivePlaybackRecoveryAsync(resolver, isCurrent);
        }
        else if (action == LiveRecoveryAction.ManualRetry)
        {
            ShowLivePlaybackFailure(LivePlaybackFailureClassifier.ToLiveFailureKind(kind), canRetry: true);
        }
    }

    private async Task ObserveLivePlaybackRecoveryAsync(LiveMediaSourceResolver resolver, Func<bool> isCurrent)
    {
        try
        {
            await RefreshLivePlaybackAsync(resolver, automatic: true, isCurrent);
        }
        catch (Exception ex)
        {
            ReportPlaybackRefreshFailure(ex);
        }
    }

    private DispatcherQueueTimer? _liveRecoveryTimer;
    private long _liveRecoveryStarted;

    private TimeSpan GetLiveRecoveryTime() => TimeProvider.System.GetElapsedTime(_liveRecoveryStarted);

    private void StartLiveRecoveryMonitor()
    {
        StopLiveRecoveryMonitor();
        _liveRecoveryStarted = TimeProvider.System.GetTimestamp();
        _liveRecoveryTimer = queue.CreateTimer();
        _liveRecoveryTimer.Interval = TimeSpan.FromSeconds(1);
        _liveRecoveryTimer.Tick += OnLiveRecoveryTick;
        _liveRecoveryTimer.Start();
    }

    private void StopLiveRecoveryMonitor()
    {
        if (_liveRecoveryTimer is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnLiveRecoveryTick;
            _liveRecoveryTimer = null;
        }

        _liveWatchdog.Reset();
    }

    private void OnLiveRecoveryTick(DispatcherQueueTimer sender, object args)
    {
        if (!IsLive || !IsSessionCurrent() || Player is null)
        {
            StopLiveRecoveryMonitor();
            return;
        }

        if (_liveWatchdog.Observe(GetLiveRecoveryTime(), Player.Position, Player.CacheSpeed,
            Player.PlaybackState == MpvPlayerState.Paused,
            IsLiveRoomTerminal, _playbackRefresh.IsRefreshing || IsConnecting,
            Player.PlaybackState == MpvPlayerState.End))
        {
            RunLivePlaybackRecovery(LivePlaybackFailureKind.Transport, CapturePlaybackValidity());
        }
    }

    /// <summary>
    /// 按媒体类型应用播放器参数：直播加载 app 自有的 mpv 配置与缓冲档位，
    /// 回到视频/PGC 时加载基线还原。MpvClient 跨媒体复用，所以每次进入媒体都重跑。
    /// </summary>
    private async Task ApplyPlaybackProfileAsync(BiliMediaType type)
    {
        if (Client?.IsDisposed != false)
        {
            return;
        }

        if (type == BiliMediaType.Live)
        {
            var path = await AppToolkit.EnsureLiveMpvConfigExistAsync();
            var result = await Client.SetConfigFileAsync(path);
            if (!result.IsSuccess)
            {
                logger.LogWarning("加载直播 mpv 配置失败，继续使用默认参数");
            }

            _liveProfileApplied = true;
            await Client.SetDemuxerMaxBytesAsync(LiveMpvConfig.DemuxerMaxBytes);
            await Client.SetDemuxerMaxBackBytesAsync(LiveMpvConfig.DemuxerMaxBackBytes);
            await Client.SetCacheOnDiskAsync(LiveMpvConfig.CacheOnDisk);
            return;
        }

        if (!_liveProfileApplied)
        {
            return;
        }

        var baselinePath = await AppToolkit.EnsureLiveMpvConfigExistAsync(baseline: true);
        var baselineResult = await Client.SetConfigFileAsync(baselinePath);
        if (!baselineResult.IsSuccess)
        {
            logger.LogWarning("还原播放器基线 mpv 配置失败");
        }

        _liveProfileApplied = false;
        await ApplyDemuxerCacheProfileAsync(Client);
    }

    /// <summary>
    /// 应用用户设置的解复用缓存档位（视频/PGC 的基线）。
    /// </summary>
    /// <remarks>
    /// 首次创建客户端与从直播配置还原基线都调用这里，避免两处各写一遍缓存参数而漂移；
    /// 直播的固定档位由 <see cref="ApplyPlaybackProfileAsync"/> 单独设置，不经过本方法。
    /// </remarks>
    /// <param name="client">已创建的 mpv 客户端.</param>
    /// <returns><see cref="Task"/>.</returns>
    private async Task ApplyDemuxerCacheProfileAsync(MpvClient client)
    {
        var cacheSize = SettingsToolkit.ReadLocalSetting(SettingNames.MaxCacheSize, 300d);
        var cacheSeconds = SettingsToolkit.ReadLocalSetting(SettingNames.MaxCacheSeconds, 360d);
        var backCacheSize = SettingsToolkit.ReadLocalSetting(SettingNames.MaxBackCacheSize, PlaybackRouting.PlaybackNetworkPolicy.DefaultBackCacheMebibytes);
        await client.SetDemuxerMaxBytesAsync($"{Convert.ToInt32(cacheSize)}MiB");
        await client.SetDemuxerReadheadSecondsAsync(Convert.ToInt32(cacheSeconds));

        // 缓冲耗尽后多攒几秒再续播（#263）：mpv 默认 1 秒恢复太快，慢节点上会反复
        // 播一秒停一秒。直播走独立的 mpv 配置，不经过这里。
        await client.SetCachePauseWaitAsync(PlaybackRouting.PlaybackNetworkPolicy.CachePauseWaitSeconds);
        // 后向缓存默认 32MiB（#263）：不留后向缓存时，音频输出重建后的对齐 seek 会从网络重读并丢弃前向缓存。
        // 用户显式设置 0 表示不要后向缓存，遵从。
        await client.SetDemuxerMaxBackBytesAsync($"{Convert.ToInt32(backCacheSize)}MiB");

        var useCacheOnDisk = SettingsToolkit.ReadLocalSetting(SettingNames.CacheOnDisk, false);
        await client.SetCacheOnDiskAsync(useCacheOnDisk);
        if (!useCacheOnDisk)
        {
            return;
        }

        var cacheDir = SettingsToolkit.ReadLocalSetting(SettingNames.CacheDir, string.Empty);
        if (string.IsNullOrEmpty(cacheDir) || !Directory.Exists(cacheDir))
        {
            return;
        }

        try
        {
            await client.SetCacheDirAsync(cacheDir);
        }
        catch
        {
            // 缓存目录不可用不应阻止播放。
        }
    }

    private async Task ResetPlayerPresenterModeAsync()
    {
        if (Window is null || Window.GetWindow() == null || Window.IsClosed || IsPlaybackCommandBlocked())
        {
            return;
        }

        var currentWindowPresenter = Window!.GetWindow().Presenter.Kind;
        if (currentWindowPresenter == AppWindowPresenterKind.FullScreen)
        {
            await Client!.SetFullScreenStateAsync(true);
        }
        else if (currentWindowPresenter == AppWindowPresenterKind.CompactOverlay)
        {
            await Client!.SetCompactOverlayStateAsync(true);
        }
    }

    private void CheckFullScreen()
    {
        if (Window is null || Client is null || Window.IsClosed)
        {
            return;
        }

        if (Player.IsFullScreen && Window.GetWindow().Presenter.Kind != AppWindowPresenterKind.FullScreen)
        {
            _ = Window.EnterFullScreenAsync();
        }
        else if (!Player.IsFullScreen && Window.GetWindow().Presenter.Kind == AppWindowPresenterKind.FullScreen)
        {
            Window.ExitFullScreen();
        }
    }

    private void CheckCompactOverlay()
    {
        if (Window is null || Window.IsClosed)
        {
            return;
        }

        if (Player.IsCompactOverlay && Window.GetWindow().Presenter.Kind != AppWindowPresenterKind.CompactOverlay)
        {
            _ = Window.EnterCompactOverlayAsync();
        }
        else if (!Player.IsCompactOverlay && Window.GetWindow().Presenter.Kind == AppWindowPresenterKind.CompactOverlay)
        {
            Window.ExitCompactOverlay();
        }
    }

    private void ShowMainWindow()
    {
        var mainWnd = this.Get<Core.AppViewModel>().Windows.Find(p => p is MainWindow);
        if (!this.Get<Core.AppViewModel>().IsClosed && mainWnd is not null)
        {
            var isMax = PInvoke.IsZoomed(new(Window!.Handle));
            if (!isMax)
            {
                var currentPos = Window!.GetWindow().Position;
                var currentSize = Window.GetWindow().Size;
                if (Window.GetWindow().Presenter.Kind == AppWindowPresenterKind.Overlapped)
                {
                    mainWnd.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(currentPos.X, currentPos.Y, currentSize.Width, currentSize.Height));
                }
            }

            mainWnd.Activate();
        }
    }

    private void CheckBlackBackgroundVisible()
        => IsBlackBackgroundVisible = Player?.IsPlaybackInitialized != true || !string.IsNullOrEmpty(ErrorMessage);

    private void OnWindowSizeChanged(object? sender, Size e)
    {
        queue.TryEnqueue(() =>
        {
            var isVertical = e.Height > e.Width;
            if (isVertical != IsVerticalScreen)
            {
                IsVerticalScreen = isVertical;
                ResetSubtitlePositionCommand.Execute(default);
            }
        });
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        args.Cancel = true;
        // Start teardown after the native close notification returns.
        queue.TryEnqueue(CloseOrCollapse);
    }

    internal void CloseOrCollapse()
    {
        if (IsAudioOnly && IsSessionCurrent() && !this.Get<AppViewModel>().IsClosed)
        {
            if (!IsListeningCollapsed)
            {
                _ = BiliCopilot.UI.Controls.Core.ListeningSession.CollapseAsync(this);
            }

            return;
        }

        Close();
    }

    private async void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_isDanmakuClosed || !ReferenceEquals(sender, Player))
        {
            return;
        }

        if (e.PropertyName == nameof(Player.IsLoading))
        {
            OnPropertyChanged(nameof(IsPlaybackLoading));
        }

        if (e.PropertyName == nameof(Player.IsPlaybackInitialized))
        {
            UpdateTaskbarPlayback();
            OnPropertyChanged(nameof(CanListen));
            if (Player.IsPlaybackInitialized && !_playbackRefresh.IsRefreshing && !IsLive
                && IsAudioOnly && _sourceResolver is not DashMediaSourceResolver { IsAudioOnly: true })
            {
                IsAudioOnly = false;
                UpdateSystemMediaMetadata();
            }

            OnPropertyChanged(nameof(IsPlaybackRefreshAvailable));
            RefreshPlaybackCommand.NotifyCanExecuteChanged();
        }

        if (e.PropertyName == nameof(Player.Position))
        {
            if (!LiveCapabilities.SupportsTimeline)
            {
                return;
            }

            IsPreviewProgressChanging = false;
            PositionText = TimeSpan.FromSeconds(Player.Position).ToString(@"hh\:mm\:ss");
            ProgressChanged?.Invoke(this, Player.Position);
            if (IsVideoPreview)
            {
                UpdateVideoPreviewEnd();
                return;
            }

            CheckSponsorBlock(Player.Position);
            // 按“当前时间落在哪个章节区间”判定正在播放的章节.
            // 旧实现用 |Position - 章节起点| < 2，只在经过起点前后两秒内为真，
            // 因此播放推进到章节中段时高亮会消失.
            UpdateChapterPosition();

            if (Player.Duration > 5)
            {
                IsEnd = false;
                var isShowTip = !SettingsToolkit.ReadLocalSetting(SettingNames.PlayNextWithoutTip, false);
                var endSec = isShowTip ? 2 : 0.1;
                if (Math.Abs(Player.Position - Player.Duration) < endSec)
                {
                    if (IsHoldingSpeedChanging && !await EndSpeedHoldAsync())
                    {
                        return;
                    }

                    if (_isTlsFailed)
                    {
                        // 如果 TLS 失败了，可能会导致播放器无法正确获取位置，所以这里不处理跳过逻辑.
                        ErrorMessage = ResourceToolkit.GetLocalizedString(StringNames.SeekFailed);
                        CheckBlackBackgroundVisible();
                        return;
                    }

                    // 因为使用了 keep-open，所以视作播放结束.
                    var autoPlayNext = SettingsToolkit.ReadLocalSetting(SettingNames.AutoPlayNext, true);
                    if (autoPlayNext && IsNextButtonEnabled && !IsConnecting)
                    {
                        if (isShowTip)
                        {
                            if (!IsNextTipShown && !IsNextTipShownInThisMedia)
                            {
                                IsNextTipShownInThisMedia = true;
                                RequestShowNextTip?.Invoke(this, EventArgs.Empty);
                            }
                        }
                        else
                        {
                            PlayNextCommand.Execute(default);
                            _isTlsFailed = false;
                            return;
                        }
                    }
                    else
                    {
                        IsEnd = true;
                        IsControlsVisible = true;
                    }
                }
                else if (Math.Abs(Player.Position - Player.Duration) > 2 && IsNextTipShown)
                {
                    RequestHideNextTip?.Invoke(this, EventArgs.Empty);
                }

                if (Player.PlaybackState == MpvPlayerState.Playing && _isTlsFailed)
                {
                    _isTlsFailed = false;
                }
            }
            else if (Player.Duration < 5)
            {
                return;
            }
        }
        else if (e.PropertyName == nameof(Player.Duration))
        {
            if (!LiveCapabilities.SupportsTimeline)
            {
                return;
            }

            UpdateTaskbarPlayback();
            DurationText = TimeSpan.FromSeconds(Player.Duration).ToString(@"hh\:mm\:ss");
            ChapterInitialized?.Invoke(this, EventArgs.Empty);
        }
        else if (e.PropertyName == nameof(Player.IsFullScreen))
        {
            CheckFullScreen();
        }
        else if (e.PropertyName == nameof(Player.IsCompactOverlay))
        {
            CheckCompactOverlay();
        }
        else if (e.PropertyName == nameof(Player.Title))
        {
            Window!.GetWindow().Title = Player.Title;
        }
        else if (e.PropertyName == nameof(Player.Volume) && Player.IsPlaybackInitialized)
        {
            if (IsVolumeChanging && DateTimeOffset.Now - LastVolumeChangingTime >= TimeSpan.FromMilliseconds(500))
            {
                IsVolumeChanging = false;
            }

            // 指示器需要即时响应，但落盘只提交去抖后的最后一次变更.
            CurrentVolume = Player.Volume;
            ScheduleVolumeCommit(Player.Volume);
        }
        else if (e.PropertyName == nameof(Player.PlaybackRate) && Player.IsPlaybackInitialized)
        {
            if (SettingsToolkit.ReadLocalSetting(SettingNames.IsPlayerSpeedShare, true))
            {
                SettingsToolkit.WriteLocalSetting(SettingNames.PlayerSpeed, Player.PlaybackRate);
            }
        }
        else if (e.PropertyName == nameof(Player.IsPlaybackInitialized) && Player.IsPlaybackInitialized && !(Window?.IsClosed ?? true))
        {
            // 初始化事件可能被关闭或换集追上：每步 await 之后复查，失效即停止。
            var isCurrent = CapturePlaybackValidity();
            ErrorMessage = default;
            CheckBlackBackgroundVisible();
            CheckBottomProgressBarVisible();
            ResetSubtitlePositionCommand.Execute(default);
            await RunPlaybackInitializationAsync(isCurrent, new PlaybackInitializationSteps
            {
                ApplySubtitlesAsync = async () =>
                {
                    if (!LiveCapabilities.SupportsSubtitles)
                    {
                        // 直播没有字幕：不改字体，也不挂字幕轨。
                        return;
                    }

                    if (IsDownloadedPlayback)
                    {
                        await ApplyDownloadedSubtitleAsync();
                    }

                    await ChangeSubtitleFontFamilyCommand.ExecuteAsync(SettingsToolkit.ReadLocalSetting(SettingNames.SubtitleFontFamily, "Segoe UI"));
                    var subtitleFontSize = SettingsToolkit.ReadLocalSetting(SettingNames.SubtitleFontSize, 32d);
                    ChangeSubtitleFontSizeCommand.Execute(Math.Max(1, subtitleFontSize));
                },
                SeekToContinuePositionAsync = async () =>
                {
                    if (_continuePosition > 0)
                    {
                        await ChangePositionAsync(_continuePosition!.Value);
                        _continuePosition = null;
                    }
                },
                CloseStatsOverlayAsync = async () =>
                {
                    // 强制关闭可能开启的统计信息覆盖层.
                    if (IsPlaybackCommandBlocked())
                    {
                        return;
                    }

                    await Client!.SendKeyPressAsync("ESC");
                    IsStatsOverlayShown = false;
                },
                ResumeIfNeededAsync = async () =>
                {
                    // Make sure playing.
                    if (_isPlaybackRefreshReload || IsPlaybackCommandBlocked() || Player.PlaybackState == MpvPlayerState.Playing)
                    {
                        return;
                    }

                    // 长暂停断流后走 loadfile 回填断点，而不是对 Idle 死句柄 resume。
                    if (LongPauseResumeDecision.ShouldResumeViaLoadfile(
                        Player.PlaybackState, IsSeveredByLongPause, LongPausePendingResumePosition)
                        && await ResumeFromLongPauseAsync())
                    {
                        return;
                    }

                    if (Player.PlaybackState != MpvPlayerState.Idle)
                    {
                        await Client!.ResumeAsync();
                    }
                },
                VerifyChaptersAsync = VerifyChaptersAsync,
                InitializeDanmaku = () =>
                {
                    if (!_isDanmakuInitialized && !_isDanmakuClosed && !Window!.IsClosed)
                    {
                        InitializeDanmakuCommand.Execute(default);
                        _isDanmakuInitialized = true;
                    }
                },
            });
        }
        else if (e.PropertyName == nameof(Player.CacheSpeed))
        {
            CacheSpeedText = Player.CacheSpeed < 1 ? default : Player.CacheSpeed.Bytes().Humanize() + "/s";
        }
        else if (e.PropertyName == nameof(Player.PlaybackState))
        {
            this.Get<AppViewModel>().NotifyPlaybackActivityChanged();

            if (Player.PlaybackState is MpvPlayerState.Buffering or MpvPlayerState.Seeking && !string.IsNullOrEmpty(ErrorMessage))
            {
                ErrorMessage = default;
                CheckBlackBackgroundVisible();
            }

            UpdateVideoPreviewEnd();

            // 长暂停断流：进入 Paused 启动可取消计时，任何其他状态取消。
            HandleLongPauseStateChange();
            UpdateTaskbarPlayback();

            _smtc?.PlaybackStatus = Player.PlaybackState switch
            {
                MpvPlayerState.Playing => MediaPlaybackStatus.Playing,
                MpvPlayerState.Paused => MediaPlaybackStatus.Paused,
                MpvPlayerState.Buffering or MpvPlayerState.Buffering => MediaPlaybackStatus.Changing,
                _ => MediaPlaybackStatus.Stopped,
            };
        }
    }

    private async void OnConnectorNewMediaRequest(object? sender, MediaSnapshot e)
    {
        if (_snapshot == e || Session.IsClosing || Session.IsReleased || this.Get<AppViewModel>().IsClosed)
        {
            return;
        }

        ResetVideoTasks();
        _mediaDisplaySource?.Suspend();
        _danmakuPlaybackVersion++;
        _isDanmakuInitialized = true;
        _danmakuLoadSession?.Cancel();
        // 暂停/停止/初始化之间可能被关闭或再次换集打断，由 SwitchMediaAsync 逐步复查会话。
        await SwitchMediaAsync(
            () => IsPlaybackCommandBlocked() ? Task.CompletedTask : Client!.PauseAsync(),
            () => IsPlaybackCommandBlocked() ? Task.CompletedTask : Client!.StopAsync(),
            () => InitializeAsync(e));
    }

    private void OnConnectorPlaylistInitialized(object? sender, PlaylistInitializedEventArgs e)
    {
        if (!e.CanNext && IsNextTipShown)
        {
            RequestHideNextTip?.Invoke(this, EventArgs.Empty);
            IsNextTipShownInThisMedia = false;
        }

        IsPrevButtonEnabled = e.CanPrev;
        IsNextButtonEnabled = e.CanNext;
        PrevButtonToolTip = string.Format(ResourceToolkit.GetLocalizedString(StringNames.PrevVideoTemplate), e.PrevTitle);
        NextButtonToolTip = string.Format(ResourceToolkit.GetLocalizedString(StringNames.NextVideoTemplate), e.NextTitle);
        IsVideoNavigationAvailable = e.CanPrev || e.CanNext;
        UpdateTaskbarPlayback();
        if (_smtc != null)
        {
            _smtc.IsNextEnabled = IsNextButtonEnabled;
            _smtc.IsPreviousEnabled = IsPrevButtonEnabled;
        }
    }

    private void OnRequestOpenExtraPanel(object? sender, EventArgs e)
        => OpenExtraPanel();

    [RelayCommand]
    internal void OpenExtraPanel()
    {
        if (IsControlsVisible)
        {
            IsControlsVisible = false;
        }

        IsExtraPanelVisible = true;
    }

    private void OnWindowPointerReleased(InputPointerSource sender, PointerEventArgs args)
    {
        if ((args.CurrentPoint.Properties.PointerUpdateKind is PointerUpdateKind.XButton1Released or PointerUpdateKind.XButton2Released) && UseIntegrationOperation)
        {
            BackCommand.Execute(default);
            args.Handled = true;
        }
    }

    // 右方向键的实际键态是权威：事件到达时它已经松开，说明某次 KeyUp 被吞掉了，
    // 滞留的长按状态（以及倍速）必须在这里结清，而不是指望下一个未必到达的 KeyUp。
    // 当前事件本身就是右方向键时跳过：正常按下/抬起序列由既有路径处理，不能提前对账。
    private void ReconcileRightKeyState(Windows.System.VirtualKey currentKey)
    {
        if (!_isRightKeyDown || currentKey == Windows.System.VirtualKey.Right)
        {
            return;
        }

        var state = InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Right);
        if ((state & Windows.UI.Core.CoreVirtualKeyStates.Down) == Windows.UI.Core.CoreVirtualKeyStates.Down)
        {
            return;
        }

        ReleaseRightKey();
    }

    private void ReleaseRightKey()
    {
        _rightKeyLongPressTimer?.Stop();
        if (_isRightKeyTripleSpeed)
        {
            _isRightKeyTripleSpeed = false;
            RestoreSpeedCommand.Execute(default);
        }

        _isRightKeyDown = false;
    }

    private bool DeferWindowKey(InputKeyboardSource sender, KeyEventArgs args, bool keyDown)
    {
        if (IsAudioOnly && sender != _keyboardSource)
        {
            return true;
        }

        ReconcileRightKeyState(args.VirtualKey);
        if (!IsAudioOnly || Window?.DeferListeningKey(this, args, keyDown) == false)
        {
            return IsPopupVisible || IsExtraPanelVisible || Window?.IsTextInputFocused == true;
        }

        // 长按中切到滑块或抽屉时，只结束加速，不再触发快进。
        if (_isRightKeyDown && args.VirtualKey == Windows.System.VirtualKey.Right)
        {
            ReleaseRightKey();
        }

        return true;
    }

    private void OnWindowKeyDown(InputKeyboardSource sender, KeyEventArgs args)
    {
        if (DeferWindowKey(sender, args, keyDown: true) || IsControlsVisible)
        {
            return;
        }

        if (Player is null || Player.PlaybackState == MpvPlayerState.Idle || Player.PlaybackState == MpvPlayerState.End)
        {
            return;
        }

        if (!LiveCapabilities.SupportsSpeed)
        {
            // 直播没有倍速/长按加速。
            return;
        }

        if (args.VirtualKey == Windows.System.VirtualKey.Right && !_isRightKeyDown && AppToolkit.NotModifierKeyPressed())
        {
            _isRightKeyDown = true;
            _isRightKeyTripleSpeed = false;
            _rightKeyLongPressTimer?.Start();
        }
    }

    private async void OnWindowKeyUp(InputKeyboardSource sender, KeyEventArgs args)
    {
        if (DeferWindowKey(sender, args, keyDown: false))
        {
            return;
        }

        // Escape 只切回默认模式，不触碰 Player/Client；保持原来的“总能退出”行为。
        if (args.VirtualKey == Windows.System.VirtualKey.Escape)
        {
            BackToDefaultModeCommand.Execute(default);
            return;
        }

        // 其余分支会碰播放器：关闭/换集之后到达的按键只属于旧会话。
        var isCurrent = CapturePlaybackValidity();
        if (!isCurrent())
        {
            return;
        }

        if (!LiveCapabilities.SupportsTimeline && args.VirtualKey is Windows.System.VirtualKey.Left or Windows.System.VirtualKey.Right)
        {
            // 直播没有时间轴：左右键既不跳转也不倍速；音量/全屏/画中画仍然可用。
            return;
        }

        // End/Idle 不做整门阻断：停止态的正确语义都在命令层——空格重播（IsStopped→ReplayAsync）、
        // 左方向键回 seek 即恢复播放、长暂停断流走 loadfile 回填。键盘若在此一律吞掉，
        // 视频播完或断流之后用户没有任何键盘恢复路径，只能看着黑屏。
        if (Player is null)
        {
            return;
        }

        if (IsStatsOverlayShown)
        {
            if (args.VirtualKey is Windows.System.VirtualKey.Up or
                Windows.System.VirtualKey.Down or
                Windows.System.VirtualKey.Number1 or
                Windows.System.VirtualKey.Number2 or
                Windows.System.VirtualKey.Number3 or
                Windows.System.VirtualKey.Number4 or
                Windows.System.VirtualKey.Number5)
            {
                if (!isCurrent() || IsPlaybackCommandBlocked())
                {
                    return;
                }

                await Client!.SendKeyPressAsync(args.VirtualKey.ToString().Replace("Number", string.Empty, StringComparison.Ordinal).ToLowerInvariant());
                return;
            }
        }

        if (args.VirtualKey == Windows.System.VirtualKey.Space)
        {
            PlayPauseCommand.Execute(default);
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.Right)
        {
            _rightKeyLongPressTimer?.Stop();
            if (_isRightKeyTripleSpeed)
            {
                _isRightKeyTripleSpeed = false;
                if (!isCurrent() || !await ChangeSpeedAsync(_lastSpeed))
                {
                    return;
                }
                LastSpeedChangingTime = DateTimeOffset.Now;
                IsSpeedChanging = true;
            }
            else
            {
                if (AppToolkit.IsOnlyCtrlPressed())
                {
                    IncreaseSpeedCommand.Execute(default);
                }
                else if (AppToolkit.IsOnlyShiftPressed())
                {
                    if (IsNextButtonEnabled)
                    {
                        PlayNextCommand.Execute(default);
                    }
                }
                else if (!IsControlsVisible && AppToolkit.NotModifierKeyPressed())
                {
                    SkipForwardCommand.Execute(default);
                }
            }

            _isRightKeyDown = false;
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.Left)
        {
            if (AppToolkit.IsOnlyCtrlPressed())
            {
                DecreaseSpeedCommand.Execute(default);
            }
            else if (AppToolkit.IsOnlyShiftPressed())
            {
                if (IsPrevButtonEnabled)
                {
                    PlayPreviousCommand.Execute(default);
                }
            }
            else if (!IsControlsVisible && AppToolkit.NotModifierKeyPressed())
            {
                SkipBackwardCommand.Execute(default);
            }
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.Up)
        {
            if (AppToolkit.IsOnlyCtrlPressed())
            {
                IncreaseSpeedCommand.Execute(default);
            }
            else if (!IsControlsVisible && AppToolkit.NotModifierKeyPressed())
            {
                IncreaseVolumeCommand.Execute(default);
            }
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.Down)
        {
            if (AppToolkit.IsOnlyCtrlPressed())
            {
                DecreaseSpeedCommand.Execute(default);
            }
            else if (!IsControlsVisible && AppToolkit.NotModifierKeyPressed())
            {
                DecreaseVolumeCommand.Execute(default);
            }
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.F11)
        {
            ToggleFullScreenCommand.Execute(default);
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.M && AppToolkit.IsOnlyCtrlPressed())
        {
            ToggleCompactOverlayCommand.Execute(default);
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.PageUp)
        {
            SwitchToPreviousChapterCommand.Execute(default);
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.PageDown)
        {
            SwitchToNextChapterCommand.Execute(default);
        }
        else if (args.VirtualKey == Windows.System.VirtualKey.I)
        {
            ToggleStatsOverlayCommand.Execute(default);
        }
    }

    private async Task VerifyChaptersAsync()
    {
        if (Player is null || _isChapterInitialized || IsVideoPreview)
        {
            return;
        }

        if (_sourceResolver is not VideoMediaSourceResolver videoResolver)
        {
            return;
        }

        // 章节数据来自 B 站播放接口的 view_points 字段，
        // 而不是 mpv 的 chapter-list（B 站的 DASH 流不含内嵌章节，该属性恒为空）.
        var isCurrent = CapturePlaybackValidity();
        var chapters = await videoResolver.GetChaptersAsync();
        if (!isCurrent() || _isChapterInitialized)
        {
            return;
        }

        _isChapterInitialized = true;
        SetPlatformChapters(chapters.Select((chapter, index) =>
            new ChapterItemViewModel(index, chapter.Title, chapter.StartTime, chapter.EndTime, SelectChapterAsync)).ToArray());
    }

    /// <summary>
    /// 跳转到指定章节.
    /// </summary>
    /// <param name="chapter">章节条目.</param>
    /// <returns><see cref="Task"/>.</returns>
    private Task SelectChapterAsync(ChapterItemViewModel chapter)
    {
        // 第一个章节的 Position 就是 0，用 > 0 判断会把它当成“无效位置”而直接返回，
        // 表现为点击第一个章节无法跳转.
        return chapter.Position >= 0 && Chapters.Contains(chapter)
            ? ChangePositionAsync(chapter.Position)
            : Task.CompletedTask;
    }

    private async Task LoadSourcesAsync()
    {
        try
        {
            if (_sourceResolver is not DashMediaSourceResolver resolver)
            {
                return;
            }

            var sources = await resolver.GetSourcesAsync();
            IsSourceSelectable = sources?.Count > 1;
            Sources.Clear();
            if (sources is not null)
            {
                var currentSource = resolver.GetCurrentFormat();
                foreach (var source in sources)
                {
                    var item = new SourceItemViewModel(source, SelectSourceAsync);
                    if (currentSource is not null)
                    {
                        item.IsSelected = source.Quality == currentSource.Quality;
                    }

                    Sources.Add(item);
                }

                SelectedSource = Sources.FirstOrDefault(p => p.IsSelected);
            }

            if (resolver is VideoMediaSourceResolver)
            {
                var video = (VideoConnectorViewModel)Connector;
                DanmakuSend.ResetData(video._view.Information.Identifier.Id, video._part.Identifier.Id);
                video.InitializeDownloader(IsVideoPreview ? null : sources, IsVideoPreview ? null : resolver.PlaybackInfo);
            }
            else
            {
                var pgc = (PgcConnectorViewModel)Connector;
                var aid = pgc._episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Aid).ToString();
                var cid = pgc._episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Cid).ToString();
                DanmakuSend.ResetData(aid, cid);
                pgc.InitializeDownloader(sources ?? [], resolver.PlaybackInfo);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "加载清晰度列表失败");
        }
    }

    /// <summary>
    /// 应用字幕开关偏好：按需写盘，并静默更新开关状态，不触发挂载/卸载字幕轨的副作用。
    /// 用户切换、关闭态选轨与启动时恢复都走这里，因此偏好写盘只在这一处发生。
    /// </summary>
    /// <param name="isEnabled">是否启用字幕。</param>
    /// <param name="persist">是否把偏好写入本地设置。</param>
    private void ApplySubtitleEnabledPreference(bool isEnabled, bool persist)
    {
        if (persist)
        {
            SettingsToolkit.WriteLocalSetting(SettingNames.IsSubtitleEnabled, isEnabled);
        }

        if (IsSubtitleEnabled == isEnabled)
        {
            return;
        }

        _isApplyingSubtitlePreference = true;
        try
        {
            IsSubtitleEnabled = isEnabled;
        }
        finally
        {
            _isApplyingSubtitlePreference = false;
        }
    }

    private async Task ApplyDownloadedSubtitleAsync()
    {
        var client = Client!;
        var external = _snapshot.LocalSubtitlePath;
        var hasExternal = external is not null && File.Exists(external);
        var hasEmbedded = Mp4SubtitleTracks.ContainsSubtitles(_snapshot.LocalPath!);
        IsSubtitleEmpty = !hasExternal && !hasEmbedded;
        if (!IsSubtitleEnabled || IsSubtitleEmpty)
        {
            await client.SetSubtitleTrackAsync(null);
        }
        else if (hasExternal)
        {
            await client.SetExternalSubtitleTrackAsync(external!);
        }
        else
        {
            var tracks = await client.GetTracksAsync();
            var track = tracks.IsSuccess ? tracks.Value.FirstOrDefault(item => item.Type == MpvTrackType.Subtitle) : null;
            if (track is not null)
            {
                await client.SetSubtitleTrackAsync(track.Id);
            }
        }
    }

    internal string? ListeningSubtitleKey { get; private set; }

    private async Task LoadSubtitlesAsync()
    {
        try
        {
            // 字幕元数据与轨列表始终加载：开关只决定是否自动挂载，关闭时菜单仍能判断视频有无字幕。
            var service = this.Get<ISubtitleService>();
            if (Connector is VideoConnectorViewModel videoVM)
            {
                var aid = videoVM._view.Information.Identifier.Id;
                var cid = videoVM._part.Identifier.Id;
                var metas = await service.GetSubtitleMetasAsync(aid, cid);
                if (Connector != videoVM || videoVM.CurrentPartId != cid || videoVM.AvId != aid)
                {
                    return;
                }

                // 字幕轨集合按播放会话重建，上一会话记住的轨不再有意义。
                _rememberedSubtitleId = null;
                Subtitles.Clear();
                if (metas?.Count > 0)
                {
                    foreach (var item in metas)
                    {
                        var vm = new SubtitleItemViewModel(item, SelectSubtitleAsync, DeselectSubtitleAsync);
                        Subtitles.Add(vm);
                    }
                }

                ListeningSubtitleKey = $"video:{aid}:{cid}";
                OnPropertyChanged(nameof(ListeningSubtitleKey));
                SelectSubtitleByPreference();

                IsSubtitleEmpty = Subtitles.Count == 0;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "加载字幕列表失败");
        }
    }

    /// <summary>
    /// 按本次会话记住的字幕轨与语言偏好挂载一条字幕；开关关闭或没有可用字幕时不做处理。
    /// </summary>
    private void SelectSubtitleByPreference()
    {
        if (Subtitles.Count == 0)
        {
            return;
        }

        var index = SubtitlePreference.SelectRestoreIndex(Subtitles, IsSubtitleEnabled, _rememberedSubtitleId, p => p.Data.Id, p => p.Name, p => p.IsAI);
        if (index >= 0)
        {
            Subtitles[index].SelectCommand.Execute(default);
        }
    }

    private void ClearSubtitleSelection()
    {
        foreach (var item in Subtitles)
        {
            item.IsSelected = false;
        }
    }

    private async Task SelectSubtitleAsync(SubtitleItemViewModel vm)
    {
        if (!IsSubtitleEnabled)
        {
            // 关闭状态下选轨视为用户希望观看字幕：写盘并打开开关，随后只挂载这条被选中的轨。
            ApplySubtitleEnabledPreference(true, persist: true);
        }

        _rememberedSubtitleId = vm.Data.Id;
        foreach (var item in Subtitles)
        {
            item.IsSelected = item.Data.Equals(vm.Data);
        }

        if (string.IsNullOrEmpty(vm._srtFilePath) || IsPlaybackCommandBlocked())
        {
            return;
        }

        await Client.SetExternalSubtitleTrackAsync(vm._srtFilePath);
    }

    private async Task DeselectSubtitleAsync(SubtitleItemViewModel vm)
    {
        // 用户主动取消选择才清除记忆；关闭开关不属于这种情况。
        _rememberedSubtitleId = null;
        ClearSubtitleSelection();

        if (IsPlaybackCommandBlocked())
        {
            return;
        }

        await Client.SetSubtitleTrackAsync(default);
    }

    private static string[] FindAnime4KShaders(Anime4KMode mode)
    {
        if (mode == Anime4KMode.None)
        {
            return [];
        }

        var assetsFolder = Path.Combine(Package.Current.InstalledPath, "Assets", "Anime4K");
        if (mode == Anime4KMode.LowA)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_M.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_S.glsl")];
        }
        else if (mode == Anime4KMode.LowB)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_Soft_M.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_S.glsl")];
        }
        else if (mode == Anime4KMode.LowC)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Upscale_Denoise_CNN_x2_M.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_S.glsl")];
        }
        else if (mode == Anime4KMode.LowAA)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_M.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl"), GetShaderPath("Anime4K_Restore_CNN_S.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_S.glsl")];
        }
        else if (mode == Anime4KMode.LowBB)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_Soft_M.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Restore_CNN_Soft_S.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_S.glsl")];
        }
        else if (mode == Anime4KMode.LowCA)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Upscale_Denoise_CNN_x2_M.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Restore_CNN_S.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_S.glsl")];
        }
        else if (mode == Anime4KMode.HighA)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_VL.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_VL.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl")];
        }
        else if (mode == Anime4KMode.HighB)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_Soft_VL.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_VL.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl")];
        }
        else if (mode == Anime4KMode.HighC)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Upscale_Denoise_CNN_x2_VL.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl")];
        }
        else if (mode == Anime4KMode.HighAA)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_VL.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_VL.glsl"), GetShaderPath("Anime4K_Restore_CNN_M.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl")];
        }
        else if (mode == Anime4KMode.HighBB)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Restore_CNN_Soft_VL.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_VL.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Restore_CNN_Soft_M.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl")];
        }
        else if (mode == Anime4KMode.HighCA)
        {
            return [GetShaderPath("Anime4K_Clamp_Highlights.glsl"), GetShaderPath("Anime4K_Upscale_Denoise_CNN_x2_VL.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x2.glsl"), GetShaderPath("Anime4K_AutoDownscalePre_x4.glsl"), GetShaderPath("Anime4K_Restore_CNN_M.glsl"), GetShaderPath("Anime4K_Upscale_CNN_x2_M.glsl")];
        }

        return [];

        string GetShaderPath(string shaderName) => Path.Combine(assetsFolder, shaderName);
    }

    private static string[] FindArtCNNShaders(ArtCNNMode mode)
    {
        if (mode == ArtCNNMode.None)
        {
            return [];
        }

        var assetsFolder = Path.Combine(Package.Current.InstalledPath, "Assets", "ArtCNN");
        if (mode == ArtCNNMode.C4F16)
        {
            return [GetShaderPath("ArtCNN_C4F16.glsl")];
        }
        else if (mode == ArtCNNMode.C4F16DN)
        {
            return [GetShaderPath("ArtCNN_C4F16_DN.glsl")];
        }
        else if (mode == ArtCNNMode.C4F16DS)
        {
            return [GetShaderPath("ArtCNN_C4F16_DS.glsl")];
        }
        else if (mode == ArtCNNMode.C4F32)
        {
            return [GetShaderPath("ArtCNN_C4F32.glsl")];
        }
        else if (mode == ArtCNNMode.C4F32DN)
        {
            return [GetShaderPath("ArtCNN_C4F32_DN.glsl")];
        }
        else if (mode == ArtCNNMode.C4F32DS)
        {
            return [GetShaderPath("ArtCNN_C4F32_DS.glsl")];
        }
        else if (mode == ArtCNNMode.C4F32Ani4KI2)
        {
            return [GetShaderPath("Ani4Kv2_ArtCNN_C4F32_i2.glsl")];
        }
        else if (mode == ArtCNNMode.C4F32AniSDI4)
        {
            return [GetShaderPath("AniSD_ArtCNN_C4F32_i4.glsl")];
        }

        return [];
        string GetShaderPath(string shaderName) => Path.Combine(assetsFolder, shaderName);
    }

    private static string[] FindNnedi3Shaders(Nnedi3Mode mode)
    {
        if (mode == Nnedi3Mode.None)
        {
            return [];
        }

        var assetsFolder = Path.Combine(Package.Current.InstalledPath, "Assets", "nnedi3");
        var igvFolder = Path.Combine(Package.Current.InstalledPath, "Assets", "igv");

        if (mode == Nnedi3Mode.Basic)
        {
            return [GetShaderPath("nnedi3-nns32-win8x4.glsl"), GetIgvShaderPath("adaptive-sharpen_luma.glsl")];
        }
        else if (mode == Nnedi3Mode.Plus)
        {
            return [GetShaderPath("nnedi3-nns64-win8x4.glsl"), GetIgvShaderPath("adaptive-sharpen_luma.glsl")];
        }
        else if (mode == Nnedi3Mode.Pro)
        {
            return [GetShaderPath("nnedi3-nns128-win8x4.glsl"), GetIgvShaderPath("adaptive-sharpen_luma.glsl")];
        }
        else if (mode == Nnedi3Mode.ProMax)
        {
            return [GetShaderPath("nnedi3-nns256-win8x4.glsl"), GetIgvShaderPath("adaptive-sharpen_luma.glsl")];
        }

        return [];

        string GetShaderPath(string shaderName) => Path.Combine(assetsFolder, shaderName);
        string GetIgvShaderPath(string shaderName) => Path.Combine(igvFolder, shaderName);
    }

    private static string[] FindRavuShaders(RavuMode mode)
    {
        if (mode == RavuMode.None)
        {
            return [];
        }

        var assetsFolder = Path.Combine(Package.Current.InstalledPath, "Assets", "Ravu");

        if (mode == RavuMode.LiteArR2)
        {
            return [GetShaderPath("ravu-lite-ar-r2.hook")];
        }
        else if (mode == RavuMode.LiteArR3)
        {
            return [GetShaderPath("ravu-lite-ar-r2.hook")];
        }
        else if (mode == RavuMode.LiteArR4)
        {
            return [GetShaderPath("ravu-lite-ar-r4.hook")];
        }
        else if (mode == RavuMode.LiteR2)
        {
            return [GetShaderPath("ravu-lite-r2.hook")];
        }
        else if (mode == RavuMode.LiteR3)
        {
            return [GetShaderPath("ravu-lite-r3.hook")];
        }
        else if (mode == RavuMode.LiteR4)
        {
            return [GetShaderPath("ravu-lite-r4.hook")];
        }

        return [];

        string GetShaderPath(string shaderName) => Path.Combine(assetsFolder, shaderName);
    }

    private string[] GetCombinedShaders()
    {
        var shaders = new List<string>();
        shaders.AddRange(FindAnime4KShaders(Anime4KMode));
        shaders.AddRange(FindArtCNNShaders(ArtCNNMode));
        shaders.AddRange(FindRavuShaders(RavuMode));
        shaders.AddRange(FindNnedi3Shaders(Nnedi3Mode));
        return [.. shaders.Distinct()];
    }

    private void CheckClearShaderEnabled()
    {
        IsClearShaderEnabled = Anime4KMode != Anime4KMode.None ||
                                 ArtCNNMode != ArtCNNMode.None ||
                                 RavuMode != RavuMode.None ||
                                 Nnedi3Mode != Nnedi3Mode.None;
    }
}
