// Copyright (c) Richasy. All rights reserved.

using Microsoft.Extensions.Logging;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Richasy.Danmaku.Enums;
using Richasy.Danmaku.Models;
using Windows.Foundation;
using Windows.System.Threading;
using Windows.UI;

namespace Richasy.Danmaku.Legacy;

/// <summary>
/// 弹幕主机（Win2D）.
/// </summary>
public class DanmakuFrostMaster
{
    /// <summary>
    /// 默认弹幕图层数.
    /// </summary>
    public const uint DefaultDanmakuLayerCount = DanmakuDefaultLayerDef.DefaultLayerCount;

    private readonly DanmakuRender _render;
    private readonly object _playbackGate = new();
    private bool _pauseRequested;
    private readonly Queue<uint> _updateTimeQueue = new();
    private readonly AutoResetEvent _updateEvent = new(false);
    private List<DanmakuItem> _danmakuList = new();
    private volatile bool _pendingSeek;
    private long _seekVersion;
    private volatile bool _isClosing;
    private Exception _workerFailure;
    private volatile int _lastIndex;
    private volatile uint _lastTimeMs;
    private volatile bool _isTopEnabled;
    private volatile bool _isBottomEnabled;
    private volatile bool _isRollingEnabled;

    /// <summary>
    /// Must be called in UI thread.
    /// </summary>
    public DanmakuFrostMaster(Grid rootGrid, int refreshRate = 60, bool useSoftwareRender = false, ILogger<DanmakuFrostMaster> logger = default)
    {
        rootGrid?.Children.Clear();
        if (rootGrid.XamlRoot is null)
        {
            return;
        }

        var canvas = new CanvasAnimatedControl();
        canvas.UseSharedDevice = true;
        canvas.DpiScale = (float)rootGrid.XamlRoot.RasterizationScale;
        canvas.ClearColor = Colors.Transparent;
        canvas.Background = new SolidColorBrush(Colors.Transparent);
        rootGrid.Children.Add(canvas);
        Logger.SetLogger(logger);

        _render = new DanmakuRender(canvas, rootGrid);
        _render.ResourcesCreated += OnResourcesCreated;

        Windows.System.Threading.ThreadPool.RunAsync(Updater_DoWork).AsTask();

        Logger.Log("DanmakuFrostMaster is created");
    }

    /// <summary>
    /// Terminal worker failure. Create a new master after closing this instance.
    /// </summary>
    public Exception WorkerFailure => Volatile.Read(in _workerFailure);

    /// <summary>
    /// 调试模式.
    /// </summary>
    public bool DebugMode
    {
        get => _render.DebugMode;
        set => _render.DebugMode = value;
    }

    private void ThrowIfFailed()
    {
        var failure = WorkerFailure;
        if (failure is not null)
        {
            throw new InvalidOperationException("The danmaku worker has failed; close this instance before replacing it.", failure);
        }
    }

    private void FailWorker(Exception failure)
    {
        lock (_updateTimeQueue)
        {
            Interlocked.CompareExchange(ref _workerFailure, failure, null);
            Interlocked.Increment(ref _seekVersion);
            _pendingSeek = false;
            _updateTimeQueue.Clear();
        }

        _updateEvent.Set();
    }

    private void RenderSafely(Action operation)
    {
        ThrowIfFailed();
        try
        {
            operation();
        }
        catch (Exception failure)
        {
            FailWorker(failure);
            throw;
        }
    }

    /// <summary>
    /// 设置弹幕开关类型.
    /// </summary>
    public void SetDanmakuEnabledType(bool? isRollingEnabled, bool? isTopEnabled, bool? isBottomEnabled)
    {
        if (isRollingEnabled.HasValue)
        {
            _isRollingEnabled = isRollingEnabled.Value;
        }

        if (isTopEnabled.HasValue)
        {
            _isTopEnabled = isTopEnabled.Value;
        }

        if (isBottomEnabled.HasValue)
        {
            _isBottomEnabled = isBottomEnabled.Value;
        }
    }

    /// <summary>
    /// 设置自动密度控制.
    /// </summary>
    public void SetAutoControlDensity(bool value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetAutoControlDensity(value));
        }
    }

    /// <summary>
    /// Default: -1
    /// 1->10 2->20 3->30 4-50 -1->unlimited.
    /// </summary>
    public void SetRollingDensity(int value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetRollingDensity(value));
        }
    }

    /// <summary>
    /// Default: 9.
    /// </summary>
    /// <param name="value">in (0,10].</param>
    public void SetRollingAreaRatio(int value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetRollingAreaRatio(value));
        }
    }

    /// <summary>
    /// Default: 5
    /// speed = value * 0.02.
    /// </summary>
    /// <param name="value">in [1,10].</param>
    public void SetRollingSpeed(double value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetRollingSpeed(value));
        }
    }

    /// <summary>
    /// 设置描边大小.
    /// </summary>
    public void SetOutlineSize(double value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetOutlineSize(value));
        }
    }

    /// <param name="value">in [0,1].</param>
    public void SetOpacity(double value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetOpacity(value));
        }
    }

    /// <summary>
    /// 设置是否加粗.
    /// </summary>
    public void SetIsTextBold(bool value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetIsTextBold(value));
        }
    }

    /// <summary>
    /// 设置字号偏移.
    /// </summary>
    public void SetDanmakuFontSizeOffset(double value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetDanmakuFontSizeOffset(value));
        }
    }

    /// <summary>
    /// Null or empty to use system default.
    /// </summary>
    public void SetFontFamilyName(string value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetDefaultFontFamilyName(value));
        }
    }

    /// <summary>
    /// 设置边框颜色.
    /// </summary>
    public void SetBorderColor(Color borderColor)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetBorderColor(borderColor));
        }
    }

    /// <summary>
    /// 设置字幕不重叠.
    /// </summary>
    public void SetNoOverlapSubtitle(bool value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetNoOverlapSubtitle(value));
        }
    }

    /// <summary>
    /// 设置刷新率.
    /// </summary>
    public void SetRefreshRate(int refreshRate)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetRefreshRate(refreshRate));
        }
    }

    /// <summary>
    /// 强制使用软件渲染器.
    /// </summary>
    public void ForceSoftwareRenderer(bool value)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetForceSoftwareRenderer(value));
        }
    }

    private void OnResourcesCreated()
    {
        _updateEvent.Set();
    }

    /// <summary>
    /// 更新时间.
    /// </summary>
    public void UpdateTime(uint currentMs)
    {
        if (_render is null || _isClosing)
        {
            return;
        }

        lock (_updateTimeQueue)
        {
            ThrowIfFailed();
            if (_isClosing || (_updateTimeQueue.Count > 0 && _updateTimeQueue.Last() == currentMs))
            {
                return;
            }

            if (!_render.ResourcesReady)
            {
                // Drop the backlog while resources are unavailable; only the latest
                // target time matters once rendering can resume.
                _updateTimeQueue.Clear();
            }

            _updateTimeQueue.Enqueue(currentMs);
        }

        _updateEvent.Set();
    }

    /// <summary>
    /// 暂停.
    /// </summary>
    public void Pause()
    {
        lock (_playbackGate)
        {
            if (!_isClosing)
            {
                _pauseRequested = true;
                RenderSafely(() => _render?.Pause());
            }
        }
    }

    /// <summary>
    /// 恢复.
    /// </summary>
    public void Resume()
    {
        lock (_playbackGate)
        {
            if (!_isClosing)
            {
                _pauseRequested = false;
                RenderSafely(() => _render?.Start());
            }
        }
    }

    /// <summary>
    /// 停止.
    /// </summary>
    public void Stop()
    {
        lock (_updateTimeQueue)
        {
            ThrowIfFailed();
            if (_isClosing)
            {
                return;
            }

            Interlocked.Increment(ref _seekVersion);
            _pendingSeek = false;
            _updateTimeQueue.Clear();
        }

        lock (_playbackGate)
        {
            if (_isClosing)
            {
                return;
            }

            _pauseRequested = true;
            RenderSafely(() => _render?.Pause());
            RenderSafely(() => _render?.Stop(log: false));
        }

        Logger.Log("DanmakuRender is stopped");
    }

    /// <summary>
    /// 重新开始.
    /// </summary>
    public void Restart()
    {
        Seek(0);
    }

    /// <summary>
    /// 设置图层渲染状态.
    /// </summary>
    public void SetLayerRenderState(uint layerId, bool render)
    {
        lock (_playbackGate)
        {
            RenderSafely(() => _render?.SetLayerRenderState(layerId, render));
        }
    }

    /// <summary>
    /// 跳转：清屏并在工作线程重建目标时刻的场景.
    /// </summary>
    public void Seek(uint targetMs)
    {
        lock (_updateTimeQueue)
        {
            ThrowIfFailed();
            if (_isClosing)
            {
                return;
            }

            Interlocked.Increment(ref _seekVersion);
            _pendingSeek = true;
            _updateTimeQueue.Clear();
            _updateTimeQueue.Enqueue(targetMs);
        }

        _updateEvent.Set();
    }

    private void Reconstruct(uint targetMs, List<DanmakuItem> list, long version)
    {
        lock (_playbackGate)
        {
            if (_isClosing || version != Interlocked.Read(in _seekVersion))
            {
                return;
            }

            RenderSafely(() => _render.Pause());
            RenderSafely(() => _render.Stop(log: false));
        }

        _lastIndex = 0;
        while (_lastIndex < list.Count && list[_lastIndex].StartMs <= targetMs)
        {
            if (_isClosing || version != Interlocked.Read(in _seekVersion))
            {
                return;
            }

            var item = list[_lastIndex];
            var shouldShow = item.Mode switch
            {
                DanmakuMode.Top => _isTopEnabled,
                DanmakuMode.Bottom => _isBottomEnabled,
                DanmakuMode.Rolling or DanmakuMode.ReverseRolling => _isRollingEnabled,
                _ => false,
            };

            if (shouldShow)
            {
                var layer = item.Mode switch
                {
                    DanmakuMode.Bottom => DanmakuDefaultLayerDef.BottomLayerId,
                    DanmakuMode.Top => DanmakuDefaultLayerDef.TopLayerId,
                    DanmakuMode.ReverseRolling => DanmakuDefaultLayerDef.ReverseRollingLayerId,
                    _ => DanmakuDefaultLayerDef.RollingLayerId,
                };

                lock (_playbackGate)
                {
                    if (_isClosing || version != Interlocked.Read(in _seekVersion))
                    {
                        return;
                    }

                    RenderSafely(() => _render.RenderDanmakuItem(layer, item, reconstructing: true, (uint)_lastIndex, targetMs - item.StartMs));
                }
            }

            _lastIndex++;
        }

        lock (_playbackGate)
        {
            if (!_isClosing && version == Interlocked.Read(in _seekVersion))
            {
                RenderSafely(() => _render.Start(_pauseRequested));
                _lastTimeMs = targetMs;
            }
        }
    }

    /// <summary>
    /// 清空.
    /// </summary>
    public void Clear()
    {
        SetDanmakuList(null);
    }

    /// <summary>
    /// 关闭.
    /// </summary>
    public void Close()
    {
        lock (_updateTimeQueue)
        {
            if (_isClosing)
            {
                return;
            }

            _isClosing = true;
            Interlocked.Increment(ref _seekVersion);
            _updateTimeQueue.Clear();
        }

        _updateEvent.Set();
        lock (_playbackGate)
        {
            _render?.Close(log: false);
        }

        Logger.Log("DanmakuFrostMaster is closed");
    }

    /// <summary>
    /// 添加实时弹幕.
    /// </summary>
    public void AddRealtimeDanmaku(DanmakuItem item, bool insertToList, uint layerId = DanmakuDefaultLayerDef.DefaultLayerId)
    {
        if (_render is null)
        {
            return;
        }

        if (item is null)
        {
            throw new ArgumentNullException(nameof(item));
        }

        if (layerId >= DanmakuDefaultLayerDef.DefaultLayerCount)
        {
            throw new ArgumentOutOfRangeException(nameof(layerId));
        }

        item.AllowDensityControl = false;
        item.IsRealtime = true;
        lock (_playbackGate)
        {
            ThrowIfFailed();
            if (_isClosing)
            {
                return;
            }

            RenderSafely(() => _render.RenderDanmakuItem(layerId, item));
        }

        if (!insertToList)
        {
            return;
        }

        List<DanmakuItem> danmakuList;
        lock (_updateTimeQueue)
        {
            ThrowIfFailed();
            danmakuList = _danmakuList;
        }

        lock (danmakuList)
        {
            var added = false;
            for (var i = 0; i < danmakuList.Count; i++)
            {
                if (danmakuList[i].StartMs > item.StartMs)
                {
                    danmakuList.Insert(i, item);
                    added = true;
                    break;
                }
            }

            if (!added)
            {
                danmakuList.Add(item);
            }
        }
    }

    /// <summary>
    /// 获取弹幕列表.
    /// </summary>
    public List<DanmakuItem> GetDanmakuList()
    {
        lock (_updateTimeQueue)
        {
            return _danmakuList;
        }
    }

    /// <param name="danmakuList">Must be pre-ordered by StartMs.</param>
    public void SetDanmakuList(List<DanmakuItem> danmakuList)
    {
        lock (_playbackGate)
        {
            ThrowIfFailed();
            if (!_isClosing)
            {
                lock (_updateTimeQueue)
                {
                    Interlocked.Increment(ref _seekVersion);
                    _danmakuList = danmakuList ?? new List<DanmakuItem>();
                    _pendingSeek = true;
                    _updateTimeQueue.Clear();
                }

                RenderSafely(() => _render?.Stop(log: false));
            }
        }
    }

    /// <summary>
    /// 追加弹幕列表（按 Id 去重后替换整个列表；调用方必须传完整累计列表）.
    /// </summary>
    public void AddDanmakuList(List<DanmakuItem> danmakuList)
    {
        List<DanmakuItem> current;
        lock (_updateTimeQueue)
        {
            ThrowIfFailed();
            current = _danmakuList;
        }

        SetDanmakuList(danmakuList.Where(p => !current.Any(v => v.Id == p.Id)).ToList());
    }

    private void Updater_DoWork(IAsyncAction action)
    {
        if (_render is null)
        {
            return;
        }

        try
        {
            while (!_isClosing)
            {
                _updateEvent.WaitOne();

                List<DanmakuItem> list;
                uint currentTimeMs;
                long version;
                bool pendingSeek;
                lock (_updateTimeQueue)
                {
                    if (_isClosing || WorkerFailure is not null)
                    {
                        break;
                    }

                    if (!_render.ResourcesReady || _updateTimeQueue.Count == 0)
                    {
                        continue;
                    }

                    list = _danmakuList;
                    currentTimeMs = _updateTimeQueue.Dequeue();
                    version = Interlocked.Read(in _seekVersion);
                    pendingSeek = _pendingSeek;
                    _pendingSeek = false;
                    if (_updateTimeQueue.Count > 0)
                    {
                        _updateEvent.Set();
                    }
                }

                lock (list)
                {
                    if (_isClosing)
                    {
                        break;
                    }

                    if (version != Interlocked.Read(in _seekVersion))
                    {
                        continue;
                    }

                    if (pendingSeek || currentTimeMs < _lastTimeMs || currentTimeMs - _lastTimeMs > 5000)
                    {
                        Logger.Log("Reseek after a long time suspension");
                        Reconstruct(currentTimeMs, list, version);
                        continue;
                    }

                    lock (_playbackGate)
                    {
                        if (_isClosing)
                        {
                            break;
                        }

                        if (version != Interlocked.Read(in _seekVersion))
                        {
                            continue;
                        }

                        _lastTimeMs = currentTimeMs;
                    }

                    while (currentTimeMs != 0 && _lastIndex < list.Count && list[_lastIndex].StartMs <= currentTimeMs)
                    {
                        if (_isClosing)
                        {
                            return;
                        }

                        if (version != Interlocked.Read(in _seekVersion))
                        {
                            break;
                        }

                        var skip = false;
                        if (list[_lastIndex].IsRealtime)
                        {
                            list[_lastIndex].IsRealtime = false;
                            skip = true;
                        }

                        if (!skip && !_isClosing)
                        {
                            var shouldShow = list[_lastIndex].Mode switch
                            {
                                DanmakuMode.Bottom => _isBottomEnabled,
                                DanmakuMode.Top => _isTopEnabled,
                                _ => _isRollingEnabled,
                            };

                            if (shouldShow)
                            {
                                var layerId = list[_lastIndex].Mode switch
                                {
                                    DanmakuMode.Bottom => DanmakuDefaultLayerDef.BottomLayerId,
                                    DanmakuMode.Top => DanmakuDefaultLayerDef.TopLayerId,
                                    DanmakuMode.ReverseRolling => DanmakuDefaultLayerDef.ReverseRollingLayerId,
                                    DanmakuMode.Advanced => DanmakuDefaultLayerDef.AdvancedLayerId,
                                    _ => DanmakuDefaultLayerDef.RollingLayerId,
                                };

                                lock (_playbackGate)
                                {
                                    if (_isClosing)
                                    {
                                        return;
                                    }

                                    if (version != Interlocked.Read(in _seekVersion))
                                    {
                                        break;
                                    }

                                    RenderSafely(() => _render.RenderDanmakuItem(layerId, list[_lastIndex]));
                                }
                            }
                        }

                        _lastIndex++;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            FailWorker(ex);
            Logger.Log(ex.ToString());
        }
        finally
        {
            Logger.Log("Exited");
        }
    }
}
