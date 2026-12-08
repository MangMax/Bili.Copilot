// Copyright (c) Richasy. All rights reserved.

using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Richasy.Danmaku.Models;
using System.Runtime.CompilerServices;

namespace Richasy.Danmaku;

/// <summary>Public facade. UI publishes; the resource owner performs all native work.</summary>
public sealed class DanmakuRenderer : IDisposable
{
    private sealed class Host
    {
        internal readonly CoreResourceHost Resources = new CoreResourceHost();

        internal Task Retirement = Task.CompletedTask;
    }

    public const uint DefaultDanmakuLayerCount = 6u;

    private static readonly ConditionalWeakTable<Grid, Host> Hosts = new ConditionalWeakTable<Grid, Host>();

    private readonly CoreResourceOwner _owner;

    private readonly CoreExecutionBridge _bridge;

    private readonly DanmakuScheduler _scheduler;

    private readonly Grid _root;

    private readonly SwapChainPanel _panel;

    private bool _isDisposed;

    private bool _debugMode;

    private long _dirty;

    private long _appliedDirty;

    private Task<CoreResourceOutcome> _lastOperation = Task.FromResult(CoreResourceOutcome.Superseded);

    private Task _frame = Task.CompletedTask;

    private CoreSurfaceSize _publishedSize;

    public bool DebugMode
    {
        get
        {
            return _debugMode;
        }
        set
        {
            _debugMode = value;
            Track(_bridge.SetDebugAsync(value));
        }
    }

    public DanmakuRenderer(Grid rootGrid, ILogger<DanmakuRenderer> logger = null, DanmakuConfiguration initialConfig = null)
    {
        ArgumentNullException.ThrowIfNull(rootGrid, "rootGrid");
        for (int num = rootGrid.Children.Count - 1; num >= 0; num--)
        {
            if (!(rootGrid.Children[num] is SwapChainPanel))
            {
                rootGrid.Children.RemoveAt(num);
            }
        }

        if (rootGrid.XamlRoot == null)
        {
            throw new InvalidOperationException("rootGrid.XamlRoot is null - make sure the Grid is attached to the visual tree");
        }

        _root = rootGrid;
        _panel = new SwapChainPanel
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        Logger.SetLogger(logger);
        Host value = Hosts.GetValue(rootGrid, (Grid _) => new Host());
        lock (value)
        {
            _owner = new CoreResourceOwner(value.Resources, new CorePanelBinding(_panel), () => new CoreRenderSurface(), value.Retirement);
            _bridge = new CoreExecutionBridge(_owner);
            _scheduler = _bridge.Scheduler;
            value.Retirement = Task.WhenAll([_owner.Retirement, _bridge.SchedulerCompletion]);
        }

        rootGrid.Children.Add(_panel);
        _panel.SizeChanged += SizeChanged;
        _panel.CompositionScaleChanged += ScaleChanged;
        CompositionTarget.Rendering += Rendering;
        Resize();
        Track(_bridge.ConfigureAsync(initialConfig));
    }

    private void SizeChanged(object sender, SizeChangedEventArgs args)
    {
        Resize();
    }

    private void ScaleChanged(SwapChainPanel sender, object args)
    {
        Resize();
    }

    private void Resize()
    {
        if (!_isDisposed)
        {
            float width = (float)_panel.ActualWidth;
            float height = (float)_panel.ActualHeight;
            XamlRoot xamlRoot = _panel.XamlRoot;
            CoreSurfaceSize coreSurfaceSize = new CoreSurfaceSize(width, height, (float)((xamlRoot != null) ? xamlRoot.RasterizationScale : 1.0));
            if (!(coreSurfaceSize == _publishedSize))
            {
                _publishedSize = coreSurfaceSize;
                _owner.Resize(coreSurfaceSize.Width, coreSurfaceSize.Height, coreSurfaceSize.Scale);
                Interlocked.Increment(ref _dirty);
            }
        }
    }

    private void Track(Task<CoreResourceOutcome> operation)
    {
        long version = Interlocked.Increment(ref _dirty);
        _lastOperation = operation;
        _ = ObserveAsync(operation, version);
    }

    private async Task ObserveAsync(Task<CoreResourceOutcome> operation, long version)
    {
        try
        {
            if (await operation.ConfigureAwait(continueOnCapturedContext: false) == CoreResourceOutcome.Applied && Interlocked.Read(in _dirty) == version)
            {
                Interlocked.Exchange(ref _appliedDirty, version);
            }
        }
        catch (Exception error)
        {
            _owner.ReportUnconfirmed(error);
        }
    }

    private void Rendering(object sender, object args)
    {
        if (!_isDisposed && _frame.IsCompleted && _owner.Error == null)
        {
            SchedulerCurrent schedulerCurrent = _scheduler.ReadCurrent();
            if (!schedulerCurrent.Closed && schedulerCurrent.Error == null && (schedulerCurrent.Playing || Interlocked.Read(in _appliedDirty) != Interlocked.Read(in _dirty)))
            {
                long version = Interlocked.Read(in _dirty);
                _frame = ObserveAsync(_bridge.FrameAsync(), version);
            }
        }
    }

    public void UpdateConfiguration(DanmakuConfiguration config)
    {
        Track(_bridge.ConfigureAsync(config));
    }

    public void SetDanmakuEnabledType(bool? isRollingEnabled, bool? isTopEnabled, bool? isBottomEnabled)
    {
        _scheduler.SetDanmakuEnabledType(isRollingEnabled, isTopEnabled, isBottomEnabled);
    }

    public void UpdateTime(uint currentMs)
    {
        Track(_bridge.UpdateTimeAsync(currentMs));
    }

    public void Pause()
    {
        Track(_bridge.PauseAsync());
    }

    public void Resume()
    {
        Track(_bridge.ResumeAsync());
    }

    public void Stop()
    {
        Track(_bridge.StopAsync());
    }

    public void Restart()
    {
        Resume();
        Seek(0u);
    }

    public void Seek(uint targetMs)
    {
        Track(_bridge.SeekAsync(targetMs));
    }

    public void SetLayerRenderState(uint layerId, bool render)
    {
        Track(_bridge.SetLayerAsync(layerId, render));
    }

    public void Clear()
    {
        Track(_bridge.ClearAsync());
    }

    public void AddRealtimeDanmaku(DanmakuItem item, bool insertToList, uint? layerId = null)
    {
        Track(_bridge.AddRealtimeAsync(item, insertToList));
    }

    public List<DanmakuItem> GetDanmakuList()
    {
        return _scheduler?.GetDanmakuList() ?? new List<DanmakuItem>();
    }

    public void SetDanmakuList(List<DanmakuItem> danmakuList)
    {
        List<DanmakuItem> listAsync = danmakuList.OrderBy((DanmakuItem item) => item.StartMs).ToList();
        Track(_bridge.SetListAsync(listAsync));
    }

    public void AddDanmakuList(List<DanmakuItem> danmakuList)
    {
        _scheduler?.AddDanmakuList(danmakuList);
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            _isDisposed = true;
            CompositionTarget.Rendering -= Rendering;
            _panel.SizeChanged -= SizeChanged;
            _panel.CompositionScaleChanged -= ScaleChanged;
            _bridge.Dispose();
            _root.Children.Remove(_panel);
        }
    }
}
