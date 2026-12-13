// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.Controls.Core;
using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Live;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Player;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.ViewModels;
using System.Diagnostics.CodeAnalysis;
using WinUIEx;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 播放器视图模型.
/// </summary>
[SuppressMessage("Microsoft.Usage", "CA2213:DisposableFieldsShouldBeDisposed", Justification = "原生资源由 ReleaseSessionAsync 通过播放会话的释放闸门只释放一次。")]
public sealed partial class PlayerViewModel(DispatcherQueue queue, ILogger<PlayerViewModel> logger, DanmakuSendViewModel danmakuSend) : ViewModelBase, IAsyncDisposable
{
    private PlaybackSession<PlayerViewModel>? _session;
    private InputPointerSource? _pointerSource;
    private InputKeyboardSource? _keyboardSource;
    private BiliCopilot.UI.Services.MpvMediaDisplaySource? _mediaDisplaySource;
    private bool _isApplyingSubtitlePreference;
    private string? _rememberedSubtitleId;

    /// <summary>
    /// Gets 由播放会话工厂创建并登记的生命周期归属；关闭、初始化与释放都经过它。
    /// </summary>
    private PlaybackSession<PlayerViewModel> Session
        => _session ?? throw new InvalidOperationException("播放会话尚未创建");

    /// <summary>
    /// 绑定由工厂创建的播放会话；一个视图模型只属于一个会话。
    /// </summary>
    /// <param name="session">播放会话。</param>
    internal void AttachSession(PlaybackSession<PlayerViewModel> session)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        AccountSession.Find(this)?.Bind(DanmakuSend);
    }

    /// <summary>
    /// 原生关闭、返回和应用退出共享同一个任务，完成后才从播放器集合移除。
    /// </summary>
    public Task CloseAsync() => Session.CloseAsync(PrepareCloseAsync);

    internal bool IsSessionEnding => Session.IsClosing || Session.IsReleased;

    // Replacement and account changes must not restore or close the main window.
    internal Task CloseSilentlyAsync() => Session.CloseAsync(async () =>
    {
        InvalidateForRelease();
        if (Window?.IsClosed == false)
        {
            Window.GetWindow().Hide();
        }

        await DisposeAsync();
    });

    private async Task PrepareCloseAsync()
    {
        // Reject and cancel old danmaku work before native destruction or async cleanup.
        InvalidateForRelease();
        await CompleteCloseAsync();
    }

    private async Task CompleteCloseAsync()
    {
        var appVM = this.Get<AppViewModel>();
        await ((App)Application.Current).TrayLifecycle!.ClosePlayerAsync(
            SettingsToolkit.ReadLocalSetting(SettingNames.HideMainWindowOnPlay, true),
            UseIntegrationOperation,
            appVM.Players.Count,
            appVM.IsMainWindowVisible(),
            ShowMainWindow,
            async () =>
            {
                if (Window?.IsClosed == false)
                {
                    Window.GetWindow().Hide();
                }

                await DisposeAsync();
            },
            () => appVM.Windows.OfType<MainWindow>().FirstOrDefault()?.Close());
    }

    private async Task TryCleanupAsync(Func<Task> cleanup)
    {
        try
        {
            await cleanup();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "清理播放器时失败");
        }
    }

    /// <inheritdoc/>
    public ValueTask DisposeAsync()
    {
        // 立即失效（幂等），再走会话的释放闸门：重复调用加入同一个任务，原生资源只释放一次。
        InvalidateForRelease();
        return new ValueTask(Session.ReleaseAsync());
    }

    /// <summary>
    /// 释放会话已创建的原生资源；只由会话的释放闸门调用一次。
    /// </summary>
    /// <returns><see cref="Task"/>.</returns>
    internal Task ReleaseSessionAsync() => ReleaseSessionCoreAsync(DisposeResourcesAsync);

    private async Task DisposeResourcesAsync()
    {
        _mediaDisplaySource?.Dispose();
        _mediaDisplaySource = null;
        SuspendAdaptiveCaps();
        // 采样器是对 mpv 原生句柄的最后接触：客户端销毁前必须等它退出。
        StopNetworkMonitor();
        await JoinNetworkSamplerAsync();
        await TryCleanupAsync(DisposeMpvDanmakuAsync);
        try
        {
            await ReleasePlaybackEventsAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "释放播放器事件时失败");
        }

        if (Player is not null)
        {
            Player.PropertyChanged -= OnPlayerPropertyChanged;
            Player.PropertyChanged -= OnDanmakuPlayerPropertyChanged;
            // MpvPlayer.DisposeAsync saves history and then disposes its client.
            // Do not destroy that client before the history save has completed.
            await TryCleanupAsync(() => Player.DisposeAsync().AsTask());
        }

        if (Client?.IsDisposed == false)
        {
            await TryCleanupAsync(() => Client.DisposeAsync().AsTask());
        }

        if (Window?.IsDisposed == false)
        {
            Window.SizeChanged -= OnWindowSizeChanged;
            Window.GetWindow().Closing -= OnWindowClosing;
            await TryCleanupAsync(() => Window.DisposeAsync().AsTask());
        }
    }

    private async Task ReleasePlaybackEventsAsync()
    {
        // 关闭前把仍在去抖中的音量落盘，避免最后一次调整丢失.
        FlushPendingVolume();
        Danmaku.ClearAll();
        if (_sponsorBlockLoadSource is not null)
        {
            await _sponsorBlockLoadSource.CancelAsync();
            _sponsorBlockLoadSource.Dispose();
            _sponsorBlockLoadSource = null;
        }

        if (_rightKeyLongPressTimer != null)
        {
            _rightKeyLongPressTimer.Tick -= OnRightKeyLongPressTimerTick;
            _rightKeyLongPressTimer.Stop();
            _rightKeyLongPressTimer = null;
        }

        if (_tripleTimer != null)
        {
            _tripleTimer.Tick -= OnTripleTimerTick;
            _tripleTimer.Stop();
            _tripleTimer = null;
        }

        if (_smtc != null)
        {
            _smtc.ButtonPressed -= OnSmtcButtonPressed;
            _smtc = null;
        }

        _nativeMp?.Dispose();
        _nativeMp = null;

        if (_pointerSource is not null)
        {
            _pointerSource.PointerReleased -= OnWindowPointerReleased;
            _pointerSource = null;
        }

        if (_keyboardSource is not null)
        {
            _keyboardSource.KeyDown -= OnWindowKeyDown;
            _keyboardSource.KeyUp -= OnWindowKeyUp;
            _keyboardSource = null;
        }

        if (Connector != null)
        {
            Connector.PlaylistInitialized -= OnConnectorPlaylistInitialized;
            Connector.NewMediaRequest -= OnConnectorNewMediaRequest;
            Connector.RequestOpenExtraPanel -= OnRequestOpenExtraPanel;
            Connector.PropertiesUpdated -= OnConnectorPropertiesUpdated;
        }

        if (Client is not null)
        {
            Client.ErrorOccurred -= OnClientErrorOccurred;
            Client.CacheStateChanged -= OnClientCacheStateChanged;
            Client.Shutdown -= OnClientShutdown;
        }
    }

    [RelayCommand]
    internal Task InitializeAsync(MediaSnapshot snapshot)
        => InitializePlaybackAsync(snapshot, keepMinimized: false);

    private Task InitializePlaybackAsync(MediaSnapshot snapshot, bool keepMinimized)
    {
        if (this.Get<AppViewModel>().IsClosed)
        {
            return Task.CompletedTask;
        }

        return ObserveInitializationAsync(Session.InitializeAsync(() => InitializeCoreAsync(snapshot, keepMinimized)));

        async Task ObserveInitializationAsync(Task initialization)
        {
            try
            {
#pragma warning disable VSTHRD003 // 初始化任务由本会话创建，等待它不会阻塞 UI 线程。
                await initialization;
#pragma warning restore VSTHRD003
            }
            catch (OperationCanceledException)
            {
                // 关闭或换集打断初始化属于正常路径，不提示也不上抛。
                if (logger.IsEnabled(LogLevel.Information))
                {
                    logger.LogInformation("播放器初始化已取消（{Media}）", DescribeSnapshot(snapshot));
                }
            }
            catch (Exception ex)
            {
                // 初始化失败由会话回滚，异常必须在这里被消化：它若继续向上抛，
                // AsyncRelayCommand 会把它重新抛回 UI 线程，WinUI 只能转成
                // 0xc000027b（stowed exception）直接结束进程，用户看到的就是闪退。
                logger.LogError(ex, "初始化播放器失败（{Media}）", DescribeSnapshot(snapshot));
                RecoverFromInitializationFailure();
            }
        }
    }

    /// <summary>
    /// 初始化失败后把界面恢复成可操作状态，而不是让异常越过 WinUI 的异步边界。
    /// </summary>
    private void RecoverFromInitializationFailure()
    {
        if (!queue.HasThreadAccess)
        {
            queue.TryEnqueue(RecoverFromInitializationFailure);
            return;
        }

        try
        {
            IsConnecting = false;
            var message = ResourceToolkit.GetLocalizedString(StringNames.PlayerInitializationFailed);
            var playerWindowVisible = Window?.IsDisposed == false && Window.GetWindow().IsVisible;

            // 会话回滚后窗口可能已被销毁；窗口还在说明是播放中切换媒体失败，直接把原因显示在播放器里。
            if (playerWindowVisible && _uiElementSetted)
            {
                ErrorMessage = message;
                CheckBlackBackgroundVisible();
                Window!.ShowTip(message, InfoType.Error);
            }

            var app = this.Get<AppViewModel>();
            if (app.IsClosed)
            {
                return;
            }

            if (!playerWindowVisible)
            {
                app.ShowTipCommand.Execute((message, InfoType.Error));

                // 首次初始化失败会回滚并关掉播放器窗口；主窗口可能在播放开始时被隐藏，需要还原。
                var trayLifecycle = ((App)Application.Current).TrayLifecycle;
                if (!app.IsMainWindowVisible()
                    && trayLifecycle is not { IsResident: true }
                    && app.Windows.Find(p => p is MainWindow) is MainWindow mainWindow)
                {
                    mainWindow.Show();
                    mainWindow.Activate();
                }
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "恢复播放器初始化失败状态时出错");
        }
    }

    private static string DescribeSnapshot(MediaSnapshot snapshot)
        => snapshot.Type switch
        {
            BiliMediaType.Video => $"video:{snapshot.Video?.Identifier.Id ?? "unknown"}",
            BiliMediaType.Pgc => $"pgc:{snapshot.Episode?.Identifier.Id ?? snapshot.Season?.Identifier.Id ?? "unknown"}",
            BiliMediaType.Live => $"live:{snapshot.Live?.Identifier.Id ?? "unknown"}",
            _ => "unknown",
        };

    private async Task InitializeCoreAsync(MediaSnapshot snapshot, bool keepMinimized)
    {
        ResetVideoTasks();
        _mediaDisplaySource?.Suspend();
        // 媒体切换排空 mpv 弹幕渲染器：旧文件的次字幕轨必须在 loadfile 前移除，
        // 新文件加载完成后由 MpvDanmakuHostReady 重新放行重建.
        await TryCleanupAsync(SuspendMpvDanmakuAsync);
        StopLiveRecoveryMonitor();
        StopNetworkMonitor();
        ResetLongPauseSever();
        _resumeAfterLiveTerminal = false;
        ClearLiveRoomTerminal();
        CancelPlaybackRefresh();
        _isPlaybackRefreshReload = false;
        _danmakuPlaybackVersion++;
        _danmakuLoadSession?.Cancel();
        _snapshot = snapshot;
        if (snapshot.StartListening)
        {
            IsAudioOnly = true;
        }
        else if (snapshot.Type is not (BiliMediaType.Video or BiliMediaType.Pgc))
        {
            IsAudioOnly = false;
            IsListeningCollapsed = false;
        }

        if (snapshot.Type == BiliMediaType.Downloaded)
        {
            _continuePosition = snapshot.StartPosition;
        }

        NotifyLiveModeChanged();
        ErrorMessage = default;
        ErrorActionText = default;
        HasErrorAction = false;
        IsPreviewPlayback = false;
        IsVideoPreview = false;
        IsVideoPreviewEnded = false;
        CacheSpeedText = default;
        await ShowPlayerWindowAsync(keepMinimized);
        IsConnecting = true;
        IsSourceSelectable = false;
        IsDanmakuEnabled = false;
        IsDanmakuControlVisible = false;
        IsDanmakuLoading = false;
        IsStatsOverlayShown = false;
        IsEnd = false;
        _isTlsFailed = false;
        ResetSponsorBlock();
        IsSubtitleEmpty = true;
        ApplySubtitleEnabledPreference(SettingsToolkit.ReadLocalSetting(SettingNames.IsSubtitleEnabled, true), persist: false);
        _isDanmakuInitialized = false;
        _isChapterInitialized = false;
        IsChapterListAvailable = false;
        IsNextTipShownInThisMedia = false;
        Danmaku.ClearAll();
        Chapters.Clear();
        IsChapterVisible = SettingsToolkit.ReadLocalSetting(SettingNames.IsChapterVisible, true);
        UseIntegrationOperation = SettingsToolkit.ReadLocalSetting(SettingNames.HideMainWindowOnPlay, true)
            && SettingsToolkit.ReadLocalSetting(SettingNames.UseIntegrationWhenSinglePlayWindow, true);
        BackwardTip = string.Format(ResourceToolkit.GetLocalizedString(StringNames.BackwardTemplate), SettingsToolkit.ReadLocalSetting(SettingNames.StepBackwardSecond, 10d));
        ForwardTip = string.Format(ResourceToolkit.GetLocalizedString(StringNames.ForwardTemplate), SettingsToolkit.ReadLocalSetting(SettingNames.StepForwardSecond, 10d));
        RequestHideNextTip?.Invoke(this, EventArgs.Empty);
        if (!IsPlaybackCommandBlocked())
        {
            // Finish old-media speed writes before loading another media on this client.
            await WaitForSpeedChangesAsync();
            await WaitForPositionChangesAsync();
            try
            {
                await Client.PauseAsync();
                await Client.StopAsync();
            }
            catch
            {
            }
        }

        await InitializeInternalAsync();
        if (Session.IsClosing || Session.IsReleased)
        {
            return;
        }

        if (Connector != null)
        {
            System.Diagnostics.Debug.WriteLine($"Player initialized with connector: {Connector.GetType().Name}");
            await Connector.InitializeAsync(_snapshot, default);
            if (Window.IsClosed)
            {
                return;
            }
        }

        if (Window.IsClosed)
            return;

        LoadPlaylist(snapshot);
        Title = Connector switch
        {
            VideoConnectorViewModel videoVM => videoVM.Title,
            PgcConnectorViewModel pgcVM => pgcVM.Title,
            LiveConnectorViewModel liveVM => liveVM.Title,
            _ => snapshot.LocalTitle ?? string.Empty,
        };

        if ((IsLive || snapshot.Type == BiliMediaType.Downloaded) && Window?.GetWindow() is { } liveWindow)
        {
            // 直播标题同时驱动自绘标题栏与系统窗口标题。
            liveWindow.Title = Title ?? string.Empty;
        }

        switch (_snapshot.Type)
        {
            case BiliMediaType.Downloaded:
                _sourceResolver = new DownloadedMediaSourceResolver(snapshot.LocalPath!, Title);
                break;
            case BiliMediaType.Video:
                {
                    var resolver = this.Get<VideoMediaSourceResolver>();
                    var connector = Connector as VideoConnectorViewModel;
                    resolver.Initialize(_snapshot, connector._part);
                    resolver.IsAudioOnly = IsAudioOnly;
                    _sourceResolver = resolver;
                    await resolver.LoadMediaInfoAsync();
                    if (Window.IsClosed || Session.IsClosing || Session.IsReleased)
                    {
                        return;
                    }

                    IsVideoPreview = resolver.IsPreviewPlayback;
                    if (IsVideoPreview && !resolver.HasPreviewSource)
                    {
                        IsConnecting = false;
                        ErrorMessage = ResourceToolkit.GetLocalizedString(StringNames.VideoPreviewUnavailable);
                        CheckBlackBackgroundVisible();
                        return;
                    }
                }
                break;
            case BiliMediaType.Pgc:
                {
                    var resolver = this.Get<PgcMediaSourceResolver>();
                    var connector = Connector as PgcConnectorViewModel;
                    resolver.Initialize(_snapshot, connector._episode);
                    resolver.IsAudioOnly = IsAudioOnly;
                    _sourceResolver = resolver;

                    // 先在界面上拿到判定结果：播放器内核会把取源异常吞成一条日志，
                    // 只有在这里拦住才能把"需要大会员/仅可试看"的原因交给用户。
                    if (!await resolver.TryPrepareAsync())
                    {
                        ShowPlaybackUnavailable(resolver.UnavailableReason);
                        IsConnecting = false;
                        RefreshPlaybackCommand.NotifyCanExecuteChanged();
                        CheckBlackBackgroundVisible();
                        return;
                    }

                    IsPreviewPlayback = resolver.IsPreviewPlayback;
                }
                break;
            case BiliMediaType.Live:
                {
                    var resolver = this.Get<LiveMediaSourceResolver>();
                    resolver.Initialize(_snapshot);
                    if (Connector is LiveConnectorViewModel { Session.Page: { } page })
                    {
                        resolver.SetPageDetail(page);
                    }

                    _sourceResolver = resolver;
                    _sourceResolver.WindowHandle = Window!.Handle;

                    // 播放器内核会把取源异常吞成日志：先预取地址，才能把可读原因交给用户。
                    if (!await resolver.TryPrepareAsync())
                    {
                        if (Window.IsClosed)
                        {
                            return;
                        }

                        ShowLivePlaybackFailure(resolver.FailureKind);
                        IsConnecting = false;
                        OnPropertyChanged(nameof(IsPlaybackRefreshAvailable));
                        RefreshPlaybackCommand.NotifyCanExecuteChanged();
                        CheckBlackBackgroundVisible();
                        return;
                    }

                    if (Connector is LiveConnectorViewModel liveConnector)
                    {
                        liveConnector.ApplyPlaybackInfo(resolver);
                    }

                    if (Window.IsClosed)
                    {
                        return;
                    }
                }

                break;
            default:
                break;
        }

        OnPropertyChanged(nameof(CanListen));
        if (IsAudioOnly && !CanListen)
        {
            IsAudioOnly = false;
            if (IsListeningCollapsed)
            {
                await BiliCopilot.UI.Controls.Core.ListeningSession.ShowPlayerAsync(this);
            }

            Window.ShowTip(ResourceToolkit.GetLocalizedString(StringNames.ListeningAudioUnavailable), InfoType.Warning);
            UpdateSystemMediaMetadata();
        }

        if (LiveCapabilities.RunsSponsorBlock && !IsVideoPreview)
        {
            StartSponsorBlockLoading();
        }

        OnPropertyChanged(nameof(IsPlaybackRefreshAvailable));
        RefreshPlaybackCommand.NotifyCanExecuteChanged();
        _sourceResolver.WindowHandle = !IsLive
            ? Window!.VideoHandle
            : Window!.Handle;
        _sourceResolver.PublishDisplayDimensionsAsync = _mediaDisplaySource?.CreateMetadataPublisher();

        if (_historyResolver != null && Player != null)
        {
            await _historyResolver.SaveHistoryAsync(Player.Position, Player.Duration, Richasy.MpvKernel.Core.Enums.MpvPlayerState.End, true);
        }

        // TODO: 创建历史记录处理器
        switch (_snapshot.Type)
        {
            case BiliMediaType.Video:
                {
                    var resolver = this.Get<VideoMediaHistoryResolver>();
                    var connector = Connector as VideoConnectorViewModel;
                    resolver.Initialize(connector._view, connector._part, _snapshot, IsVideoPreview);
                    _historyResolver = resolver;
                }
                break;
            case BiliMediaType.Pgc:
                {
                    var resolver = this.Get<PgcMediaHistoryResolver>();
                    var connector = Connector as PgcConnectorViewModel;
                    resolver.Initialize(connector._view, connector._episode, _snapshot);
                    _historyResolver = resolver;
                }
                break;
            case BiliMediaType.Downloaded:
            case BiliMediaType.Live:
                _historyResolver = this.Get<LiveMediaHistoryResolver>();
                break;
            default:
                break;
        }

        if (Window.IsClosed)
        {
            return;
        }

        if (Player is null)
        {
            Player = new Richasy.MpvKernel.Player.MpvPlayer(Client!, _sourceResolver, _historyResolver, logger: logger);
            // 内核回环中转（#263）：点播源携带候选地址表时经中转播放，
            // 故障切换可原地换节点不打断播放；隐藏设置项可整体关闭（故障回退阀），无界面入口。
            if (SettingsToolkit.ReadLocalSetting(SettingNames.NetworkRelayPlayback, true))
            {
                Player.RelayOptions = new Richasy.MpvKernel.Relay.LoopbackMediaRelayOptions();
            }

            Player.PropertyChanged += OnPlayerPropertyChanged;
            Player.PropertyChanged += OnDanmakuPlayerPropertyChanged;
        }
        else
        {
            Player.UpdateResolvers(_sourceResolver, _historyResolver);
        }

        // 自适应清晰度（#264）：每媒体重置状态机与预算，自动模式下挂接四维决策，
        // 必须在 Player.InitializeAsync 触发首次取源之前完成。
        PrepareAdaptivePlayback();

        await ApplyPlaybackProfileAsync(_snapshot.Type);
        if (Window.IsClosed)
        {
            return;
        }

        if (IsLive)
        {
            StartLiveRecoveryMonitor();
        }
        else
        {
            // 点播：播放中自动换节点的采样与事件订阅必须先于 loadfile 就位，
            // 否则起播失败/超时信号无处消费。
            StartNetworkMonitor();
        }

        try
        {
            _mediaDisplaySource?.Resume();
            await Player.InitializeAsync();
        }
        catch (Exception ex)
        {
            if (IsLive)
            {
                ShowLivePlaybackFailure(LiveFailureClassifier.Classify(ex));
            }
            else
            {
                ErrorMessage = ex.Message;
            }

            return;
        }

        if (Window.IsClosed)
        {
            return;
        }

        await ResetPlayerPresenterModeAsync();
        if (Window.IsClosed)
        {
            return;
        }

        CheckFullScreen();
        CheckCompactOverlay();
        if (LiveCapabilities.ReportsProgress)
        {
            // 直播不上报进度（LiveModePolicy.ReportsProgress = false）。
            ProgressChanged?.Invoke(this, 0);
        }

        if (snapshot.Type == BiliMediaType.Downloaded)
        {
            LoadDownloadedSources(snapshot);
        }
        else
        {
            await LoadSourcesAsync();
            await LoadSubtitlesAsync();
        }

        if (Window.IsClosed)
        {
            return;
        }

        IsConnecting = false;
        UpdateVideoPreviewEnd();
        RefreshPlaybackCommand.NotifyCanExecuteChanged();
    }

    public void UpdateTheme(ElementTheme theme)
        => Window?.SetTheme(theme);

    /// <summary>
    /// 关闭播放器.
    /// </summary>
    public void Close() => _ = ObserveCloseAsync();

    private async Task ObserveCloseAsync()
    {
        try
        {
            await CloseAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "关闭播放器时失败");
        }
    }

    private async Task ShowPlayerWindowAsync(bool keepMinimized)
    {
        if (Window?.IsDisposed != false)
        {
            Window = new PlayerWindow();
            Window.InitializeTaskbarPlayback(OnTaskbarPlaybackRequested);
            Window.SetActiveAction(isActive => queue.TryEnqueue(DispatcherQueuePriority.Low, () => IsWindowDeactivated = !isActive));
            Window.GetWindow().Closing += OnWindowClosing;
            Window.SizeChanged += OnWindowSizeChanged;
            _pointerSource = InputPointerSource.GetForIsland(Window.XamlRoot?.ContentIsland);
            _pointerSource.PointerReleased += OnWindowPointerReleased;
            _keyboardSource = InputKeyboardSource.GetForIsland(Window.XamlRoot?.ContentIsland);
            _keyboardSource.KeyDown += OnWindowKeyDown;
            _keyboardSource.KeyUp += OnWindowKeyUp;
        }

        var hideMainWindowOnPlay = SettingsToolkit.ReadLocalSetting(SettingNames.HideMainWindowOnPlay, true);
        var isFirstLoad = !_uiElementSetted;
        MainWindow? mainWindowToHide = null;

        // Prepare content and the initial presenter while the window is still hidden, so
        // the first visible frame is already the requested mode and geometry.
        if (!_uiElementSetted)
        {
            PlayerOverlay overlay;
            try
            {
                overlay = new PlayerOverlay { ViewModel = this };
            }
            catch (Exception ex)
            {
                // 单独记录界面创建失败：XAML 解析/资源错误与播放失败要能区分开，
                // 窗口由初始化回滚统一释放。
                logger.LogError(ex, "创建播放器界面失败（PlayerOverlay），窗口将随初始化失败一起回滚");
                throw;
            }

            Window!.SetUIElement(overlay);
            _uiElementSetted = true;

            var currentTheme = SettingsToolkit.ReadLocalSetting(SettingNames.AppTheme, ElementTheme.Default);
            Window.SetTheme(currentTheme);
        }

        if (hideMainWindowOnPlay && isFirstLoad)
        {
            var mainWnd = this.Get<Core.AppViewModel>().Windows.OfType<MainWindow>().First();
            if (mainWnd.AppWindow.IsVisible)
            {
                var scaleFactor = HwndExtensions.GetDpiForWindow(mainWnd.GetWindowHandle()) / 96d;
                var windowLeft = SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowPositionLeft, 0);
                var windowTop = SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowPositionTop, 0);
                var windowWidth = SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowWidth, 1120d);
                var windowHeight = SettingsToolkit.ReadLocalSetting(SettingNames.MainWindowHeight, 740d);
                Window.GetWindow().MoveAndResize(new Windows.Graphics.RectInt32(windowLeft, windowTop, Convert.ToInt32(windowWidth * scaleFactor), Convert.ToInt32(windowHeight * scaleFactor)));
                if (SettingsToolkit.ReadLocalSetting(SettingNames.IsMainWindowMaximized, false))
                {
                    (Window.GetWindow().Presenter as OverlappedPresenter)?.Maximize();
                }

                mainWindowToHide = mainWnd;
            }
        }

        var window = Window!;
        if (isFirstLoad)
        {
            // 启动播放模式：按用户偏好（记忆上次/总是普通/总是全屏/总是小窗）决定初始呈现方式.
            var presenterPreference = SettingsToolkit.ReadLocalSetting(SettingNames.PlayerPresenterModePreference, PlayerPresenterModePreference.Remember);
            var lastPresenter = SettingsToolkit.ReadLocalSetting(SettingNames.LastPlayerPresenterMode, PlayerPresenterMode.Default);
            var startupPresenter = PlayerWindowPreferenceResolver.ResolveStartupPresenter(presenterPreference, lastPresenter);
            if (startupPresenter == PlayerPresenterMode.FullScreen)
            {
                await window.EnterFullScreenAsync();
            }
            else if (startupPresenter == PlayerPresenterMode.CompactOverlay)
            {
                await window.EnterCompactOverlayAsync();
            }
        }

        if (window.IsClosed || window.IsDisposed)
        {
            throw new OperationCanceledException();
        }

        var playerWindow = window.GetWindow();
        var isMinimized = playerWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (!IsListeningCollapsed && !((keepMinimized || IsAudioOnly) && isMinimized) && (!playerWindow.IsVisible || isFirstLoad || isMinimized)
            && window.Show(Player == null && !hideMainWindowOnPlay))
        {
            mainWindowToHide?.Hide();
        }

        IsVerticalScreen = playerWindow.Presenter.Kind is AppWindowPresenterKind.FullScreen or AppWindowPresenterKind.CompactOverlay
            ? playerWindow.Size.Height > playerWindow.Size.Width
            : playerWindow.Size.Height >= playerWindow.Size.Width;
        CheckBlackBackgroundVisible();
    }

    private void LoadDownloadedSources(MediaSnapshot snapshot)
    {
        Sources.Clear();
        SelectedSource = null;
        var versions = snapshot.LocalVersions
            ?? new[] { new DownloadedPlaybackVersion(snapshot.LocalPath!, snapshot.LocalTitle!, snapshot.LocalTitle!,
                snapshot.LocalDanmakuPath, snapshot.LocalSubtitlePath) };
        foreach (var version in versions.Where(version => File.Exists(version.Path)))
        {
            var item = new SourceItemViewModel(
                new PlayerFormatInformation(Sources.Count, version.Label, false, false),
                _ => SelectDownloadedSourceAsync(snapshot, version))
            {
                IsSelected = string.Equals(version.Path, snapshot.LocalPath, StringComparison.OrdinalIgnoreCase),
            };
            Sources.Add(item);
        }

        SelectedSource = Sources.FirstOrDefault(item => item.IsSelected);
        IsSourceSelectable = SelectedSource is not null;
    }

    private Task SelectDownloadedSourceAsync(MediaSnapshot snapshot, DownloadedPlaybackVersion version)
    {
        if (!ReferenceEquals(_snapshot, snapshot) || string.Equals(snapshot.LocalPath, version.Path, StringComparison.OrdinalIgnoreCase))
        {
            return Task.CompletedTask;
        }

        if (!File.Exists(version.Path))
        {
            LoadDownloadedSources(snapshot);
            Window?.ShowTip(ResourceToolkit.GetLocalizedString(StringNames.DownloadFileMissing), InfoType.Warning);
            return Task.CompletedTask;
        }

        return InitializeAsync(new MediaSnapshot(version.Path, version.Title)
        {
            LocalDanmakuPath = version.DanmakuPath,
            LocalSubtitlePath = version.SubtitlePath,
            LocalVersions = snapshot.LocalVersions,
            LocalCover = snapshot.LocalCover,
            Playlist = snapshot.Playlist,
            StartPosition = Player?.Position,
        });
    }

    private async Task SelectSourceAsync(SourceItemViewModel source)
    {
        if (source is null || !await PreparePlaybackIntentAsync())
        {
            return;
        }

        foreach (var item in Sources)
        {
            item.IsSelected = item.Equals(source);
        }

        var selected = Sources.FirstOrDefault(s => s.IsSelected);
        SelectedSource = selected;
        // 选择可能被关闭或换集追上：先捕获会话，重播前复查。
        var isCurrent = CapturePlaybackValidity();
        _continuePosition = Player?.Position;
        // 手动选择清晰度即退出本媒体的自动调档（#264）：钉档清空、状态机挂起。
        ExitAdaptiveAutomatic();
        if (_sourceResolver is DashMediaSourceResolver resolver)
        {
            _snapshot.PreferQuality = selected.Data.Quality;
            resolver.ResetSnapshot(_snapshot);
            await ReplayCurrentPositionAsync(isCurrent);
        }
    }

    private void CheckBottomProgressBarVisible()
        => IsBottomProgressBarVisible = LiveCapabilities.ReportsProgress && !IsControlsVisible && SettingsToolkit.ReadLocalSetting(SettingNames.IsBottomProgressBarVisible, true);

    /// <summary>
    /// 媒体类型确定后刷新所有由 <see cref="LiveModePolicy"/> 推导的只读属性。
    /// </summary>
    private void NotifyLiveModeChanged()
    {
        OnPropertyChanged(nameof(IsLive));
        OnPropertyChanged(nameof(IsDownloadedPlayback));
        OnPropertyChanged(nameof(LiveCapabilities));
        OnPropertyChanged(nameof(IsProgressBarVisible));
        OnPropertyChanged(nameof(IsTimelineProgressVisible));
        OnPropertyChanged(nameof(IsProgressPanelVisible));
        OnPropertyChanged(nameof(IsSeekAvailable));
        UpdateTaskbarPlayback();
        CheckBottomProgressBarVisible();
    }

    partial void OnIsControlsVisibleChanged(bool value)
        => Window?.SetCaptionButtonVisibility(value || IsAudioOnly);

    partial void OnIsAudioOnlyChanged(bool value)
    {
        Window?.SetCaptionButtonVisibility(value || IsControlsVisible);
        if (Connector is VideoConnectorViewModel { Sections.Count: > 0, HasMultipleParts: true })
            UpdatePlaylistNavigation();
    }

    partial void OnIsControlsVisibleChanged(bool oldValue, bool newValue)
    {
        IsTopMost = Window?.IsTopMost() ?? false;
        CheckBottomProgressBarVisible();
    }

    partial void OnIsSubtitleEnabledChanged(bool value)
    {
        if (_isApplyingSubtitlePreference)
        {
            // 恢复设置、关闭态选轨等内部修改只更新状态，副作用由调用方负责。
            return;
        }

        // 用户手动切换：先写盘，保证播放器窗口被直接关闭也不会丢失偏好；再作用于播放器。
        ApplySubtitleEnabledPreference(value, persist: true);
        ToggleSubtitleEnabledCommand.Execute(value);
    }
}
