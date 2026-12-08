// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.Extensions.Logging;
using Microsoft.UI;
using Microsoft.UI.Xaml.Media;
using Richasy.BiliKernel.Models;
using Richasy.Danmaku;
using Richasy.Danmaku.Enums;
using Richasy.Danmaku.Legacy;
using Richasy.Danmaku.Models;
using System.ComponentModel;

namespace BiliCopilot.UI.Controls.Danmaku;

/// <summary>
/// 视频弹幕面板.
/// </summary>
public sealed partial class VideoDanmakuPanel : DanmakuControlBase
{
    private readonly DanmakuRedrawSession _redrawSession;
    private int _lastProgress;
    private DanmakuFrostMaster? _danmakuMaster;
    private DanmakuRenderer? _danmakuRenderer;
    private DanmakuRenderViewModel? _subscribedViewModel;
    private double _appliedRollingSpeed = double.NaN;
    private bool _isActive;
    private bool _rendererFailed;
    private bool _rendererCleanupFailed;
    private IMpvDanmakuRenderer? _mpvRenderer;
    private PlayerViewModel? _mpvHost;
    private long _mpvHostClientVersion = -1;
    private int _mpvRedrawVersion;
    private CancellationTokenSource? _mpvRedrawCancellation;

    // All renderer calls and retirement run on the panel's UI dispatcher.
    // Only the published Legacy terminal protocol is handled here; validation
    // and unrelated application exceptions retain their normal diagnostics.
    private void WithRenderer(Action operation)
    {
        if (!DispatcherQueue.HasThreadAccess)
        {
            var viewModel = _subscribedViewModel;
            var master = _danmakuMaster;
            var renderer = _danmakuRenderer;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (_isActive && ReferenceEquals(viewModel, _subscribedViewModel)
                    && ReferenceEquals(master, _danmakuMaster) && ReferenceEquals(renderer, _danmakuRenderer))
                {
                    WithRenderer(operation);
                }
            });
            return;
        }

        if (_rendererFailed)
        {
            return;
        }

        if (_danmakuMaster?.WorkerFailure is { } failure)
        {
            RetireFailedRenderer(failure);
            return;
        }

        try
        {
            operation();
        }
        catch (Exception error) when (_danmakuMaster?.WorkerFailure is { } cause
            && (ReferenceEquals(error, cause)
                || (error is InvalidOperationException && ReferenceEquals(error.InnerException, cause))))
        {
            RetireFailedRenderer(_danmakuMaster.WorkerFailure);
        }
    }

    private void RetireFailedRenderer(Exception failure)
    {
        _rendererFailed = true;
        _redrawSession.Invalidate();
        this.Get<ILogger<VideoDanmakuPanel>>().LogError(failure,
            "Danmaku renderer failed and was retired. Reopen playback to restore danmaku.");
        ReleaseRenderer();
    }

    public VideoDanmakuPanel()
    {
        _redrawSession = new(callback => DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => callback()));
        InitializeComponent();
        // The NuGet base unregisters its lifecycle handlers on the first unload.
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_isActive)
        {
            return;
        }

        _isActive = true;
        SizeChanged += OnPanelSizeChanged;
        SubscribeViewModel(ViewModel);
        AttachMpvHost();
        Redraw();
    }

    private void ReloadRenderer()
    {
        var type = ViewModel.Renderer;
        if ((type == DanmakuRendererType.DirectX && _danmakuMaster is not null)
            || (type == DanmakuRendererType.Win2D && _danmakuRenderer is not null)
            || (type == DanmakuRendererType.Mpv && (_danmakuMaster is not null || _danmakuRenderer is not null)))
        {
            ReleaseRenderer();
            if (_rendererFailed)
            {
                return;
            }
        }

        if (type == DanmakuRendererType.DirectX && _danmakuRenderer == null)
        {
            _danmakuRenderer = new DanmakuRenderer(RootGrid, this.Get<ILogger<DanmakuRenderer>>());
        }
        else if (type == DanmakuRendererType.Win2D && _danmakuMaster == null)
        {
            _danmakuMaster = new DanmakuFrostMaster(RootGrid);
        }
        else if (type == DanmakuRendererType.Mpv)
        {
            EnsureMpvRenderer();
        }

        if (type != DanmakuRendererType.Mpv && _mpvRenderer is not null)
        {
            CancelMpvRedraw();
            ReleaseMpvRenderer();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        _isActive = false;
        SizeChanged -= OnPanelSizeChanged;
        _redrawSession.Invalidate();
        CancelMpvRedraw();
        SubscribeViewModel(null);
        DetachMpvHost();
        ReleaseMpvRenderer();
        ReleaseRenderer();
    }

    private void ReleaseRenderer()
    {
        if (!_rendererFailed && _danmakuMaster?.WorkerFailure is { } failure)
        {
            RetireFailedRenderer(failure);
            return;
        }

        // Detach before cleanup: callbacks and a later unload must never reuse
        // or close the same failed instance again.
        var master = _danmakuMaster;
        var renderer = _danmakuRenderer;
        _danmakuMaster = null;
        _danmakuRenderer = null;
        try
        {
            master?.Close();
            renderer?.Dispose();
        }
        catch (Exception error) when (_rendererFailed || master?.WorkerFailure is not null)
        {
            if (!_rendererFailed)
            {
                _rendererFailed = true;
                _redrawSession.Invalidate();
                this.Get<ILogger<VideoDanmakuPanel>>().LogError(master!.WorkerFailure,
                    "Danmaku renderer failed during retirement. Reopen playback to restore danmaku.");
            }

            // A failed retirement is not permission to reuse this panel's resources.
            _rendererCleanupFailed = true;
            this.Get<ILogger<VideoDanmakuPanel>>().LogError(error, "Failed to retire the faulted danmaku renderer.");
        }
        finally
        {
            RootGrid.Children.Clear();
        }
    }

    /// <inheritdoc/>
    protected override void OnViewModelChanged(DanmakuRenderViewModel? oldValue, DanmakuRenderViewModel? newValue)
    {
        _redrawSession.Invalidate();
        CancelMpvRedraw();
        SubscribeViewModel(_isActive ? newValue : null);
        WithRenderer(() =>
        {
            _danmakuMaster?.Clear();
            _danmakuRenderer?.Clear();
        });
        _mpvRenderer?.Clear();
        // A different playback model is an explicit recovery boundary. Loaded,
        // visibility, style, list refresh and renderer settings are not retries.
        if (!ReferenceEquals(oldValue, newValue) && !_rendererCleanupFailed)
        {
            _rendererFailed = false;
        }

        Redraw();
    }

    private void SubscribeViewModel(DanmakuRenderViewModel? newValue)
    {
        var oldValue = _subscribedViewModel;
        if (oldValue is not null)
        {
            oldValue.RequestClearDanmaku -= OnRequestClearDanmaku;
            oldValue.ProgressChanged -= OnProgressChanged;
            oldValue.SeekRequested -= OnSeekRequested;
            oldValue.PauseDanmaku -= OnPauseDanmaku;
            oldValue.ResumeDanmaku -= OnResumeDanmaku;
            oldValue.RequestResetStyle -= OnRequestResetStyle;
            oldValue.ExtraSpeedChanged -= OnExtraSpeedChanged;
            oldValue.RequestRedrawDanmaku -= OnRedrawDanmaku;
            oldValue.RequestAddSingleDanmaku -= OnRequestAddSingleDanmaku;
            oldValue.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _subscribedViewModel = newValue;
        if (newValue is null)
        {
            return;
        }

        newValue.RequestClearDanmaku += OnRequestClearDanmaku;
        newValue.ProgressChanged += OnProgressChanged;
        newValue.SeekRequested += OnSeekRequested;
        newValue.PauseDanmaku += OnPauseDanmaku;
        newValue.ResumeDanmaku += OnResumeDanmaku;
        newValue.RequestResetStyle += OnRequestResetStyle;
        newValue.ExtraSpeedChanged += OnExtraSpeedChanged;
        newValue.RequestRedrawDanmaku += OnRedrawDanmaku;
        newValue.RequestAddSingleDanmaku += OnRequestAddSingleDanmaku;
        newValue.PropertyChanged += OnViewModelPropertyChanged;
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        => WithRenderer(() => OnViewModelPropertyChangedCore(sender, e));

    private void OnViewModelPropertyChangedCore(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ViewModel.IsShowDanmaku) && !ViewModel.IsShowDanmaku)
        {
            // Visibility is bound directly in XAML. Retire queued and active
            // rebuilds; showing again reconstructs only the latest target.
            _redrawSession.Invalidate();
            CancelMpvRedraw();
            _danmakuMaster?.Stop();
            _danmakuRenderer?.Stop();
        }

        if (e.PropertyName == nameof(ViewModel.Renderer))
        {
            // Renderer replacement and redraw share one dispatcher batch.
            Redraw();
        }

        if (_mpvRenderer is not null)
        {
            if (e.PropertyName == nameof(ViewModel.IsShowDanmaku))
            {
                UpdateMpvVisibility();
            }
            else if (e.PropertyName is nameof(DanmakuRenderViewModel.DanmakuOpacity)
                or nameof(DanmakuRenderViewModel.DanmakuFontSize) or nameof(DanmakuRenderViewModel.DanmakuArea)
                or nameof(DanmakuRenderViewModel.DanmakuSpeed) or nameof(DanmakuRenderViewModel.IsDanmakuBold)
                or nameof(DanmakuRenderViewModel.OutlineSize) or nameof(DanmakuRenderViewModel.IsRollingEnabled)
                or nameof(DanmakuRenderViewModel.IsTopEnabled) or nameof(DanmakuRenderViewModel.IsBottomEnabled)
                or nameof(DanmakuRenderViewModel.DanmakuFontFamily))
            {
                UpdateMpvStyle();
            }
        }
    }

    private void OnRequestAddSingleDanmaku(object? sender, (string Text, uint? ArgbColor) e)
        => WithRenderer(() => OnRequestAddSingleDanmakuCore(e.Text, e.ArgbColor));

    private void OnRequestAddSingleDanmakuCore(string text, uint? sentArgbColor)
    {
        if (!ViewModel.IsShowDanmaku)
        {
            return;
        }

        var location = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuLocation, DanmakuLocation.Scroll);
        Windows.UI.Color? sentColor = sentArgbColor is { } argb ? ArgbColorUtility.ToColor(argb) : null;
        var color = sentColor ?? AppToolkit.HexToColor(SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.DanmakuColor, "FFFFFF"));
        var isStandardSize = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.IsDanmakuStandardSize, true);
        var model = new DanmakuItem
        {
            StartMs = Convert.ToUInt32(_lastProgress * 1000),
            Mode = (DanmakuMode)((int)location),
            TextColor = color,
            BaseFontSize = isStandardSize ? 20 : 24,
            Text = text,
            HasOutline = true,
            HasBorder = true
        };

        _danmakuMaster?.AddRealtimeDanmaku(model, true);
        _danmakuRenderer?.AddRealtimeDanmaku(model, true);
        if (_mpvRenderer is not null)
        {
            // Place the new message slightly ahead of the playback clock; the debounced
            // rebuild lands after that lead, so the item never pops in mid-screen.
            var position = (_mpvHost?.MpvDanmakuPosition ?? _lastProgress) + 0.3;
            _mpvRenderer.AddRealtime(MpvAssDanmakuMapper.From(model) with { Start = Math.Max(0, position) });
        }
    }

    private void OnRequestClearDanmaku(object? sender, EventArgs e)
        => WithRenderer(() => OnRequestClearDanmakuCore(sender, e));

    private void OnRequestClearDanmakuCore(object? sender, EventArgs e)
    {
        _redrawSession.Invalidate();
        CancelMpvRedraw();
        if (ViewModel.IsShowDanmaku)
        {
            _lastProgress = 0;
        }

        _danmakuMaster?.Clear();
        _danmakuRenderer?.Clear();
        _mpvRenderer?.Clear();
    }

    private void OnRequestResetStyle(object? sender, EventArgs e)
        => ResetDanmakuStyle();

    private void OnExtraSpeedChanged(object? sender, EventArgs e)
        => ResetSpeed();

    private void OnProgressChanged(object? sender, int e)
    {
        _lastProgress = e;
        UpdateDanmakuTime(e);
    }

    private void OnSeekRequested(object? sender, int position)
        => WithRenderer(() => OnSeekRequestedCore(sender, position));

    private void OnSeekRequestedCore(object? sender, int position)
    {
        if (position < 0)
        {
            return;
        }

        _lastProgress = position;
        // Keep the latest target in the view model while hidden. Showing the
        // panel redraws from that target; hidden seeks must not rebuild history.
        if (!ViewModel.IsShowDanmaku)
        {
            return;
        }

        // Apply playback intent before reconstruction, including a newly mounted renderer.
        if (ViewModel.IsPaused)
        {
            _danmakuRenderer?.Pause();
            _danmakuMaster?.Pause();
        }

        var milliseconds = Convert.ToUInt32(position * 1000d);
        _danmakuRenderer?.Seek(milliseconds);
        // UpdateTime continues Legacy's cursor after the explicit seek request.
        _danmakuMaster?.Seek(milliseconds);
        _danmakuMaster?.UpdateTime(milliseconds);
    }

    private void OnResumeDanmaku(object? sender, EventArgs e)
        => WithRenderer(() => OnResumeDanmakuCore(sender, e));

    private void OnResumeDanmakuCore(object? sender, EventArgs e)
    {
        if (!ViewModel.IsShowDanmaku)
        {
            return;
        }

        _danmakuRenderer?.Resume();
        _danmakuMaster?.Resume();
    }

    private void OnPauseDanmaku(object? sender, EventArgs e)
        => WithRenderer(() => OnPauseDanmakuCore(sender, e));

    private void OnPauseDanmakuCore(object? sender, EventArgs e)
    {
        _danmakuRenderer?.Pause();
        _danmakuMaster?.Pause();
    }

    private void OnRedrawDanmaku(object? sender, EventArgs e)
        => Redraw();

    private void ResetDanmakuStyle()
        => WithRenderer(() => ResetDanmakuStyleCore());

    private void ResetDanmakuStyleCore()
    {
        if (ViewModel is null || !ViewModel.IsShowDanmaku)
        {
            return;
        }

        if (_danmakuMaster != null)
        {
            _danmakuMaster.SetRollingDensity(-1);
            _danmakuMaster.SetOpacity(ViewModel.DanmakuOpacity);
            _danmakuMaster.SetBorderColor(Colors.Gray);
            _danmakuMaster.SetRollingAreaRatio(Convert.ToInt32(ViewModel.DanmakuArea * 10));
            _danmakuMaster.SetDanmakuFontSizeOffset(ViewModel.DanmakuFontSize);
            _danmakuMaster.SetFontFamilyName(ViewModel.DanmakuFontFamily);
            _danmakuMaster.SetIsTextBold(ViewModel.IsDanmakuBold);
            _danmakuMaster.SetDanmakuEnabledType(ViewModel.IsRollingEnabled, ViewModel.IsTopEnabled, ViewModel.IsBottomEnabled);
            _danmakuMaster.SetOutlineSize(ViewModel.OutlineSize);
        }

        if (_danmakuRenderer != null)
        {
            var config = DanmakuConfiguration.CreateDefault();
            config.TextOpacity = ViewModel.DanmakuOpacity;
            config.FontSizeScale = ViewModel.DanmakuFontSize;
            config.RollingAreaRatio = (float)ViewModel.DanmakuArea;
            config.FontFamilyName = ViewModel.DanmakuFontFamily ?? "Segoe UI";
            config.IsTextBold = ViewModel.IsDanmakuBold;
            config.OutlineSize = ViewModel.OutlineSize;

            _danmakuRenderer.SetDanmakuEnabledType(ViewModel.IsRollingEnabled, ViewModel.IsTopEnabled, ViewModel.IsBottomEnabled);
            _danmakuRenderer.UpdateConfiguration(config);
        }

        ResetSpeed();
    }

    private void ResetSpeed()
        => WithRenderer(() => ResetSpeedCore());

    private void ResetSpeedCore()
    {
        if (ViewModel is null || !ViewModel.IsShowDanmaku)
        {
            return;
        }

        var finalSpeed = ViewModel.DanmakuSpeed * 5 * ViewModel.ExtraSpeed;
        if (Math.Abs(finalSpeed - _appliedRollingSpeed) < 0.01)
        {
            // 速度没变就不要重配渲染器：UpdateConfiguration 会重建 DirectX 配置。
            return;
        }

        _appliedRollingSpeed = finalSpeed;
        _danmakuMaster?.SetRollingSpeed(finalSpeed);
        _danmakuRenderer?.UpdateConfiguration(new DanmakuConfiguration { RollingSpeedBase = (float)finalSpeed });
    }

    private void Redraw()
    {
        if (!_isActive || !IsLoaded || ViewModel is null || !ViewModel.IsShowDanmaku)
        {
            return;
        }

        if (_rendererFailed)
        {
            return;
        }

        if (ViewModel.Renderer == DanmakuRendererType.Mpv)
        {
            // Engine switches converge here: any XAML renderer must be released
            // (including its RootGrid cleanup) or both engines draw stacked.
            // The ASS pipeline parses in the background and debounces its own
            // rebuild tiers; the queued XAML redraw session does not apply.
            ReloadRenderer();
            RedrawMpv();
            return;
        }

        _redrawSession.Request(() => WithRenderer(() =>
        {
            if (!_isActive || !IsLoaded || ViewModel is null || !ViewModel.IsShowDanmaku)
            {
                return;
            }

            ReloadRenderer();
            if (_rendererFailed)
            {
                return;
            }

            var danmakus = ViewModel.GetCachedDanmakus();
            if (danmakus.Count > 0)
            {
                var list = BilibiliDanmakuParser.GetDanmakuList(danmakus, true);
                _danmakuMaster?.SetDanmakuList(list);
                _danmakuRenderer?.SetDanmakuList(list);
            }
            else
            {
                _danmakuMaster?.Clear();
                _danmakuRenderer?.Clear();
            }

            ResetDanmakuStyle();
            OnSeekRequested(ViewModel, ViewModel.Position);

            if (!ViewModel.IsPaused && ViewModel.IsShowDanmaku)
            {
                _danmakuRenderer?.Resume();
                _danmakuMaster?.Resume();
            }
            else
            {
                _danmakuRenderer?.Pause();
                _danmakuMaster?.Pause();
            }
        }));
    }

    private void UpdateDanmakuTime(double pos)
        => WithRenderer(() => UpdateDanmakuTimeCore(pos));

    private void UpdateDanmakuTimeCore(double pos)
    {
        if (pos < 0 || double.IsNaN(pos) || !ViewModel.IsShowDanmaku)
        {
            return;
        }

        _danmakuRenderer?.UpdateTime(Convert.ToUInt32(pos * 1000));
        _danmakuMaster?.UpdateTime(Convert.ToUInt32(pos * 1000));
    }

    private void AttachMpvHost()
    {
        DetachMpvHost();
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is Core.PlayerOverlay overlay)
            {
                _mpvHost = overlay.ViewModel;
                break;
            }
        }

        if (_mpvHost is not null)
        {
            _mpvHostClientVersion = -1;
            _mpvHost.MpvDanmakuHostReady += OnMpvHostReady;
            _mpvHost.MpvDanmakuHostStateChanged += OnMpvHostStateChanged;
        }
    }

    private void DetachMpvHost()
    {
        if (_mpvHost is not null)
        {
            _mpvHost.MpvDanmakuHostReady -= OnMpvHostReady;
            _mpvHost.MpvDanmakuHostStateChanged -= OnMpvHostStateChanged;
            _mpvHost = null;
        }

        _mpvHostClientVersion = -1;
    }

    private void EnsureMpvRenderer()
    {
        if (_mpvRenderer is not null || ViewModel?.Renderer != DanmakuRendererType.Mpv || _mpvHost is null)
        {
            return;
        }

        var renderer = _mpvHost.CreateMpvDanmakuRenderer();
        if (renderer is null)
        {
            // No file is loaded or a transition drain is in progress; MpvDanmakuHostReady retries.
            return;
        }

        _mpvRenderer = renderer;
        _mpvHostClientVersion = _mpvHost.MpvDanmakuClientVersion;
        UpdateMpvStyle(0);
    }

    private void ReleaseMpvRenderer()
    {
        var renderer = _mpvRenderer;
        _mpvRenderer = null;
        if (renderer is not null)
        {
            _ = renderer.DisposeAsync().AsTask();
        }
    }

    private void OnMpvHostReady(object? sender, EventArgs e)
    {
        // The file-loaded drain is complete: a renderer deferred during the transition can be created now.
        if (!_isActive || ViewModel?.Renderer != DanmakuRendererType.Mpv)
        {
            return;
        }

        EnsureMpvRenderer();
        _mpvRenderer?.NotifyReady();
        Redraw();
    }

    private void OnMpvHostStateChanged(object? sender, EventArgs e)
    {
        if (!_isActive)
        {
            return;
        }

        // A rebuilt playback core invalidates the renderer's client; recreate on the new generation.
        if (_mpvHost is not null && _mpvRenderer is not null && _mpvHostClientVersion != _mpvHost.MpvDanmakuClientVersion)
        {
            ReleaseMpvRenderer();
        }

        if (ViewModel?.Renderer == DanmakuRendererType.Mpv && _mpvRenderer is null)
        {
            EnsureMpvRenderer();
        }

        UpdateMpvStyle(500);
        UpdateMpvVisibility();
    }

    private void OnPanelSizeChanged(object sender, SizeChangedEventArgs e)
        => UpdateMpvStyle(500);

    private void UpdateMpvStyle(int delay = 300)
    {
        if (_mpvRenderer is null || ViewModel is not { } vm)
        {
            return;
        }

        _mpvRenderer.SetStyle(new MpvAssDanmakuStyle(
            vm.DanmakuFontFamily ?? "Segoe UI",
            vm.DanmakuFontSize,
            vm.IsDanmakuBold,
            vm.DanmakuOpacity,
            vm.OutlineSize,
            vm.DanmakuArea,
            // The raw user speed: ASS event timestamps live in the video clock domain,
            // so libass scrolls faster with the video at playback rates above 1x and
            // the wall-clock rate automatically equals Win2D's userSpeed x rate x 100
            // DIPs/s. Win2D's 5x unit conversion and rate compensation cancel out here
            // and must not be applied again.
            vm.DanmakuSpeed,
            vm.IsRollingEnabled,
            vm.IsTopEnabled,
            vm.IsBottomEnabled,
            vm.IsDanmakuLimit,
            ActualWidth,
            ActualHeight,
            XamlRoot?.RasterizationScale ?? 1), delay);
    }

    private bool CanShowMpvDanmaku()
        => _isActive && IsLoaded && ViewModel is { IsShowDanmaku: true } && Visibility == Visibility.Visible
            && (_mpvHost is null || (_mpvHost.IsDanmakuEnabled && _mpvHost.MpvDanmakuWindowVisible))
            && XamlRoot?.IsHostVisible != false;

    private void UpdateMpvVisibility()
    {
        if (_mpvRenderer is not null)
        {
            _mpvRenderer.SetVisible(CanShowMpvDanmaku());
        }
    }

    private void CancelMpvRedraw()
    {
        _mpvRedrawVersion++;
        _mpvRedrawCancellation?.Cancel();
        _mpvRedrawCancellation = null;
    }

    private void RedrawMpv()
    {
        CancelMpvRedraw();
        _mpvRenderer?.Invalidate();
        if (!CanShowMpvDanmaku() || ViewModel is not { } viewModel)
        {
            return;
        }

        EnsureMpvRenderer();
        if (_mpvRenderer is null)
        {
            return;
        }

        UpdateMpvStyle(0);
        var version = _mpvRedrawVersion;
        var renderer = _mpvRenderer;
        var snapshot = viewModel.GetCachedDanmakus().ToArray();
        var cancellation = new CancellationTokenSource();
        _mpvRedrawCancellation = cancellation;
        var token = cancellation.Token;
        // Parsing, duplicate merging and the ASS conversion create only data objects;
        // keep them off the UI thread so heavy pools never stall input or video frames.
        _ = Task.Run(() =>
        {
            MpvAssDanmakuItem[] items;
            try
            {
                var parsed = BilibiliDanmakuParser.GetDanmakuList(snapshot, true);
                items = parsed.Select(MpvAssDanmakuMapper.From).ToArray();
            }
            catch (Exception ex)
            {
                this.Get<ILogger<VideoDanmakuPanel>>().LogError(ex, "Failed to parse danmaku for the mpv renderer.");
                return;
            }

            if (token.IsCancellationRequested || version != Volatile.Read(ref _mpvRedrawVersion))
            {
                return;
            }

            // The renderer serializes internally; feeding it off-thread keeps the UI
            // thread out of the build pipeline entirely.
            renderer.SetItems(items);
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (version != _mpvRedrawVersion || !_isActive || ViewModel != viewModel)
                {
                    return;
                }

                UpdateMpvVisibility();
                if (ReferenceEquals(_mpvRedrawCancellation, cancellation))
                {
                    _mpvRedrawCancellation = null;
                }
            });
        }, token);
    }
}
