// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Resolvers;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using System.Runtime.InteropServices;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 自适应清晰度（#264）的显示/设备封顶读取：窗口所在显示器的物理像素
/// 限制「自动」档不会起播或升级到屏幕装不下的清晰度（1080P 屏不起播 4K），
/// 设备解码记忆叠加硬解能力上限。窗口移动/换屏/最小化都会经防抖重读，
/// 封顶变化由策略状态机决定是否纠偏。
/// </summary>
public sealed partial class PlayerViewModel
{
    private readonly object _adaptiveCapsSync = new();
    private Microsoft.UI.Windowing.AppWindow? _adaptiveCapWindow;
    private DisplayAreaWatcher? _adaptiveDisplayWatcher;
    private DispatcherQueueTimer? _adaptiveDisplayDebounce;
    private (int Width, int Height) _adaptiveDisplayPixels;
    private AdaptiveQualityCap? _adaptiveLoggedCap;
    private volatile bool _adaptiveWindowMinimized;

    private void ConfigureAdaptiveCaps()
    {
        if (Window is not { IsClosed: false, IsDisposed: false } host || Session.IsClosing || Session.IsReleased)
        {
            return;
        }

        SuspendAdaptiveCaps();
        _adaptiveCapWindow = host.GetWindow();
        RefreshAdaptiveDisplayPixels();
        _adaptiveDisplayDebounce = queue.CreateTimer();
        _adaptiveDisplayDebounce.Interval = AdaptiveQualityThresholds.DisplayChangeDebounce;
        _adaptiveDisplayDebounce.IsRepeating = false;
        _adaptiveDisplayDebounce.Tick += OnAdaptiveDisplayDebounced;
        _adaptiveCapWindow.Changed += OnAdaptiveCapWindowChanged;
        _adaptiveDisplayWatcher = DisplayArea.CreateWatcher();
        _adaptiveDisplayWatcher.Added += OnAdaptiveDisplayChanged;
        _adaptiveDisplayWatcher.Updated += OnAdaptiveDisplayChanged;
        _adaptiveDisplayWatcher.Removed += OnAdaptiveDisplayChanged;
        _adaptiveDisplayWatcher.Start();
    }

    private void SuspendAdaptiveCaps()
    {
        if (_adaptiveDisplayDebounce is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnAdaptiveDisplayDebounced;
            _adaptiveDisplayDebounce = null;
        }

        if (_adaptiveDisplayWatcher is { } watcher)
        {
            watcher.Added -= OnAdaptiveDisplayChanged;
            watcher.Updated -= OnAdaptiveDisplayChanged;
            watcher.Removed -= OnAdaptiveDisplayChanged;
            watcher.Stop();
            _adaptiveDisplayWatcher = null;
        }

        if (_adaptiveCapWindow is { } window)
        {
            window.Changed -= OnAdaptiveCapWindowChanged;
        }

        _adaptiveCapWindow = null;
    }

    /// <summary>显示封顶 × 设备记忆封顶的合成读取；取源线程也可能调用，全部经锁内快照。</summary>
    private AdaptiveQualityCap ReadAutomaticCap(IReadOnlyList<AdaptiveQualityCandidate> candidates, double speed, bool loading)
    {
        lock (_adaptiveCapsSync)
        {
            var display = AdaptiveQualityDisplayCap.Calculate(_adaptiveDisplayPixels.Width, _adaptiveDisplayPixels.Height, candidates);
            var device = ReadAdaptiveDeviceCap(candidates, speed);
            var cap = new AdaptiveQualityCap(display, device);
            if (loading || _adaptiveLoggedCap != cap)
            {
                AdaptiveQualityDiagnostics.LogCap(logger, cap);
                _adaptiveLoggedCap = cap;
            }

            return cap;
        }
    }

    private void OnAdaptiveCapWindowChanged(Microsoft.UI.Windowing.AppWindow sender, AppWindowChangedEventArgs args)
    {
        _adaptiveWindowMinimized = sender.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        if (args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
        {
            ScheduleAdaptiveDisplayRefresh();
        }
    }

    private void OnAdaptiveDisplayChanged(DisplayAreaWatcher sender, DisplayArea args) => ScheduleAdaptiveDisplayRefresh();

    private void ScheduleAdaptiveDisplayRefresh()
    {
        if (Session.IsClosing || Session.IsReleased || _adaptiveDisplayDebounce is not { } timer)
        {
            return;
        }

        timer.Stop();
        timer.Start();
    }

    private void OnAdaptiveDisplayDebounced(DispatcherQueueTimer sender, object args)
    {
        if (!Session.IsClosing && !Session.IsReleased)
        {
            RefreshAdaptiveDisplayPixels();
        }
    }

    private void RefreshAdaptiveDisplayPixels()
    {
        _adaptiveWindowMinimized = _adaptiveCapWindow?.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized };
        var pixels = (Width: 0, Height: 0);
        try
        {
            if (_adaptiveCapWindow is { } window && DisplayArea.GetFromWindowId(window.Id, DisplayAreaFallback.Nearest) is { } display)
            {
                pixels = (display.OuterBounds.Width, display.OuterBounds.Height);
            }
        }
        catch (COMException)
        {
            // 显示器被拔掉或窗口句柄失效时没有显示限制。
        }

        lock (_adaptiveCapsSync)
        {
            _adaptiveDisplayPixels = pixels;
        }
    }
}
