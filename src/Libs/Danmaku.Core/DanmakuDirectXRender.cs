// Copyright (c) Richasy. All rights reserved.

using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Richasy.Danmaku.Enums;
using Richasy.Danmaku.Models;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using Vortice.Direct2D1;
using Vortice.DirectWrite;
using SharpGen.Runtime;
using Vortice.Mathematics;
using Windows.Foundation.Diagnostics;
using Windows.UI;

namespace Richasy.Danmaku;

/// <summary>
/// DirectX 弹幕渲染器（仅能在 owner 线程访问）.
/// </summary>
internal sealed class DanmakuDirectXRender : IDisposable, IGameLoopClient
{
    /// <summary>
    /// 底部和顶部弹幕默认持续时间（毫秒）.
    /// </summary>
    private const float DefaultBottomAndTopDurationMs = 3000f;

    /// <summary>
    /// SwapChainPanel 控件引用.
    /// </summary>
    private SwapChainPanel _swapChainPanel;

    /// <summary>
    /// DirectX 资源管理器，负责管理所有 DirectX 资源.
    /// </summary>
    private readonly DirectXResourceManager _resourceManager;

    /// <summary>
    /// 调试信息渲染器.
    /// </summary>
    private DebugRenderer _debugRenderer;

    /// <summary>
    /// 渲染层列表，每层独立管理弹幕.
    /// </summary>
    private readonly RenderLayer[] _renderLayerList;

    /// <summary>
    /// 标记渲染是否已停止.
    /// </summary>
    private volatile bool _isStopped;

    /// <summary>
    /// 标记渲染是否已暂停.
    /// </summary>
    private volatile bool _isPaused;

    /// <summary>
    /// 重入保护标志：防止在处理一帧时再次进入渲染.
    /// 关键修复：避免 OnRendering 与 UI 事件（Loading/Measure）冲突导致闪退.
    /// </summary>
    private volatile bool _isRendering;

    /// <summary>
    /// DPI 值（每英寸点数）.
    /// </summary>
    private float _dpi;

    /// <summary>
    /// 缩放比例（用于高 DPI 显示）.
    /// </summary>
    private float _scale = 1f;

    /// <summary>
    /// 弹幕配置状态，统一管理所有配置参数.
    /// </summary>
    private readonly DanmakuConfigurationState _configState;

    /// <summary>
    /// 最大弹幕数量限制.
    /// </summary>
    private readonly int _maxDanmakuSize = 16384;

    /// <summary>
    /// 是否启用纹理缓存（用于调试和性能对比）.
    /// </summary>
    private readonly bool _enableTextureCache = true;

    /// <summary>
    /// 游戏循环线程，用于管理渲染循环.
    /// </summary>
    private GameLoopThread _gameLoopThread;

    /// <summary>
    /// 标记当前是否在 NoGC 区域中.
    /// </summary>
    private volatile bool _isInNoGCRegion;

    /// <summary>
    /// 帧计时秒表.
    /// </summary>
    private readonly Stopwatch _frameStopwatch = new Stopwatch();

    /// <summary>
    /// 累计运行时间.
    /// </summary>
    private TimeSpan _totalTime = TimeSpan.Zero;

    /// <summary>
    /// 上一帧的时间戳.
    /// </summary>
    private TimeSpan _lastFrameTime = TimeSpan.Zero;

    /// <summary>
    /// 当前帧率（使用指数移动平均平滑处理）.
    /// </summary>
    private double _currentFrameRate = 60.0;

    /// <summary>
    /// 缓存的描边画刷.
    /// </summary>
    private ID2D1SolidColorBrush _cachedOutlineBrush;

    /// <summary>
    /// 可重用的 Vector2 实例（减少 GC 分配）.
    /// </summary>
    private Vector2 _reusableVector2;

    /// <summary>
    /// 可重用的 Matrix3x2 实例（减少 GC 分配）.
    /// </summary>
    private Matrix3x2 _reusableMatrix;

    /// <summary>
    /// 预计算的 8 方向描边偏移量（上下左右 + 四个对角线）.
    /// 确保笔画转折点也有描边覆盖，避免马赛克感.
    /// </summary>
    private static readonly Vector2[] _outlineOffsets;

    /// <summary>
    /// 透明背景色（用于清屏）.
    /// </summary>
    private static readonly Color4 _clearColor;

    /// <summary>
    /// 🚀 GC 优化：预分配快照数组，避免每帧 ToArray() 分配.
    /// 每层一个数组，容量动态调整.
    /// </summary>
    private readonly DanmakuDirectXRenderItem[][] _renderSnapshots;

    private readonly int _ownerThread;

    private bool _ownedDisposed;

    private bool _rebuilding;

    private uint _rebuildOrdinal;

    private uint _rebuildTargetMs;

    private TimeSpan _rebuildTotal;

    /// <summary>
    /// 画布宽度（物理像素）.
    /// </summary>
    public float CanvasWidth { get; private set; }

    /// <summary>
    /// 画布高度（物理像素）.
    /// </summary>
    public float CanvasHeight { get; private set; }

    /// <summary>
    /// 是否启用调试模式.
    /// </summary>
    public bool DebugMode { get; set; }

    internal DanmakuDirectXRender(SwapChainPanel swapChainPanel, FrameworkElement container, DanmakuConfiguration initialConfig = null)
    {
        throw new InvalidOperationException("Native resources require CoreResourceOwner");
    }

    internal DanmakuDirectXRender(DirectXResourceManager resources, CoreSurfaceSize size)
    {
        _ownerThread = Environment.CurrentManagedThreadId;
        _resourceManager = resources;
        _configState = DanmakuConfigurationState.FromConfiguration(DanmakuConfiguration.CreateDefault());
        _renderLayerList = new RenderLayer[6];
        _renderSnapshots = new DanmakuDirectXRenderItem[_renderLayerList.Length][];
        for (uint num = 0u; num < _renderLayerList.Length; num++)
        {
            _renderLayerList[num] = new RenderLayer(num, num == 4 || num == 5);
            _renderSnapshots[num] = new DanmakuDirectXRenderItem[128];
        }

        ResizeOwned(size);
    }

    /// <summary>
    /// 静态构造函数，初始化静态字段.
    /// </summary>
    static DanmakuDirectXRender()
    {
        _outlineOffsets = new Vector2[8];
        _clearColor = new Color4(0f, 0f, 0f, 0f);
        _outlineOffsets[0] = new Vector2(-1f, 0f);
        _outlineOffsets[1] = new Vector2(1f, 0f);
        _outlineOffsets[2] = new Vector2(0f, -1f);
        _outlineOffsets[3] = new Vector2(0f, 1f);
        _outlineOffsets[4] = new Vector2(-1f, -1f);
        _outlineOffsets[5] = new Vector2(1f, -1f);
        _outlineOffsets[6] = new Vector2(-1f, 1f);
        _outlineOffsets[7] = new Vector2(1f, 1f);
    }

    /// <summary>
    /// 更新弹幕配置.
    /// </summary>
    /// <param name="config">新的配置（只有非空值会被应用）.</param>
    public void UpdateConfiguration(DanmakuConfiguration config)
    {
        VerifyRenderOwner();
        if (config == null)
        {
            return;
        }

        _configState.ApplyConfiguration(config, _scale, (float rollingAreaRatio) =>
        {
            if (_renderLayerList != null)
            {
                for (int i = 0; i < _renderLayerList.Length; i++)
                {
                    _renderLayerList[i].UpdateYSlotManagerLength((uint)CanvasHeight, rollingAreaRatio);
                }
            }
        });
        Logger.Log("Configuration updated");
    }

    /// <summary>
    /// CompositionTarget.Rendering 事件处理器（仅作为时机信号，不执行渲染）.
    /// 这个方法在 UI 线程上调用，非常快速，立即将渲染任务委托给 GameLoopThread.
    /// </summary>
    private void OnRenderingSignal(object sender, object e)
    {
        if (!_isPaused && !_isStopped && !_isRendering)
        {
            _gameLoopThread?.RunAsync(RenderFrame);
        }
    }

    private void OnResourceManagerScaleChanged(object sender, float scale)
    {
        _scale = scale;
        _dpi = 96f * _scale;
        CanvasWidth = _resourceManager.CanvasWidth;
        CanvasHeight = _resourceManager.CanvasHeight;
        Logger.Log($"Scale changed: {_scale}, DPI={_dpi}, Canvas={CanvasWidth}x{CanvasHeight}");
    }

    private void OnResourceManagerSizeChanged(object sender, (double Width, double Height) size)
    {
        if (_renderLayerList != null)
        {
            CanvasWidth = _resourceManager.CanvasWidth;
            CanvasHeight = _resourceManager.CanvasHeight;
            for (int i = 0; i < _renderLayerList.Length; i++)
            {
                _renderLayerList[i].UpdateYSlotManagerLength((uint)CanvasHeight, _configState.RollingAreaRatio);
            }

            Logger.Log($"Size changed: Canvas={CanvasWidth}x{CanvasHeight}");
        }
    }

    public void RenderDanmakuItem(uint layerId, DanmakuItem danmakuItem)
    {
        PrepareDanmakuItem(layerId, danmakuItem, danmakuItem);
    }

    internal void PrepareDanmakuItem(uint layerId, DanmakuItem preparation, DanmakuItem live, float? capturedFontSize = null)
    {
        VerifyRenderOwner();
        if (_resourceManager.D2DContext == null || _isStopped || CanvasWidth <= 0f)
        {
            return;
        }

        if (layerId >= _renderLayerList.Length)
        {
            throw new ArgumentOutOfRangeException("layerId", $"Max layer count: {_renderLayerList.Length}");
        }

        if (string.IsNullOrEmpty(preparation.Text))
        {
            return;
        }

        DanmakuYSlotManager ySlotManager = _renderLayerList[layerId].YSlotManager;
        uint? deterministicOrdinal = (_rebuilding ? new uint?(_rebuildOrdinal++) : ((uint?)null));
        uint ageMs = (_rebuilding ? (_rebuildTargetMs - preparation.StartMs) : 0u);
        if (_rebuilding && (preparation.Mode == DanmakuMode.Top || preparation.Mode == DanmakuMode.Bottom) && (float)ageMs > ((preparation.DurationMs != 0) ? ((float)preparation.DurationMs) : DefaultBottomAndTopDurationMs))
        {
            return;
        }

        DanmakuDirectXRenderItem renderItem = null;
        IDWriteTextLayout textLayout = null;
        bool addedToRenderList = false;
        try
        {
            renderItem = _resourceManager.ObjectPool.RentRenderItem(preparation);
            if (capturedFontSize.HasValue)
            {
                renderItem.FontSize = capturedFontSize.Value;
            }

            if (renderItem.Item.Mode == DanmakuMode.Unknown)
            {
                Logger.Log($"Ignore unknown danmaku type ({renderItem.Item.Mode}): {renderItem.Item.Text}");
                return;
            }

            if (!_configState.AutoControlDensity && _configState.RollingDensity > 0 && renderItem.Item.Mode == DanmakuMode.Rolling && _renderLayerList[layerId].RenderList.Count >= _configState.RollingDensity)
            {
                return;
            }

            bool isBold = renderItem.Item.IsBold ?? _configState.IsTextBold;
            float fontSize = (float)((double)(renderItem.FontSize * _scale) * _configState.FontSizeScale);
            string fontFamily = (string.IsNullOrWhiteSpace(renderItem.Item.FontFamilyName) ? _configState.FontFamilyName : renderItem.Item.FontFamilyName);
            IDWriteTextFormat textFormat = GetOrCreateTextFormat(fontFamily, fontSize, isBold);
            textLayout = _resourceManager.DWriteFactory.CreateTextLayout(renderItem.Item.Text, textFormat, CanvasWidth - 24f, CanvasHeight);
            TextMetrics metrics = textLayout.Metrics;
            renderItem.Width = metrics.Width + 8f;
            renderItem.Height = metrics.Height;
            if (renderItem.Item.HasOutline)
            {
                renderItem.Height += renderItem.Item.OutlineSize;
            }

            if (renderItem.Width <= 0f || renderItem.Height <= 0f || (_maxDanmakuSize > 0 && (renderItem.Width >= (float)_maxDanmakuSize || renderItem.Height >= (float)_maxDanmakuSize)))
            {
                return;
            }

            float ageOffset = (float)ageMs * AdjustRollingSpeedByWidth(_configState.RollingSpeed, renderItem.Width);
            if (_rebuilding && ((preparation.Mode == DanmakuMode.Rolling && (double)ageOffset > (double)CanvasWidth + (double)renderItem.Width * 1.2) || (preparation.Mode == DanmakuMode.ReverseRolling && ageOffset >= CanvasWidth + renderItem.Width)))
            {
                return;
            }

            renderItem.TextLayout = textLayout;
            renderItem.TextFormat = textFormat;
            textLayout = null;
            switch (renderItem.Item.Mode)
            {
                case DanmakuMode.Rolling:
                    renderItem.NeedToReleaseYSlot = ySlotManager.GetY(renderItem.Id, (uint)renderItem.Height, out var yRolling, deterministicOrdinal);
                    renderItem.StartX = CanvasWidth;
                    renderItem.StartY = yRolling;
                    break;
                case DanmakuMode.Bottom:
                    renderItem.NeedToReleaseYSlot = ySlotManager.GetY(renderItem.Id, (uint)renderItem.Height, out var yBottom, deterministicOrdinal);
                    renderItem.StartY = yBottom;
                    break;
                case DanmakuMode.Top:
                    renderItem.NeedToReleaseYSlot = ySlotManager.GetY(renderItem.Id, (uint)renderItem.Height, out var yTop, deterministicOrdinal);
                    renderItem.StartY = yTop;
                    break;
                case DanmakuMode.ReverseRolling:
                    renderItem.NeedToReleaseYSlot = ySlotManager.GetY(renderItem.Id, (uint)renderItem.Height, out var yReverse, deterministicOrdinal);
                    renderItem.StartX = 0f - renderItem.Width;
                    renderItem.StartY = yReverse;
                    break;
                case DanmakuMode.Advanced:
                    CalculateAdvancedPosition(renderItem);
                    break;
            }

            if (_configState.AutoControlDensity && renderItem.Item.AllowDensityControl && !renderItem.NeedToReleaseYSlot)
            {
                return;
            }

            renderItem.X = renderItem.StartX;
            if (_rebuilding)
            {
                renderItem.FirstRenderTime = _rebuildTotal - TimeSpan.FromMilliseconds(ageMs, 0L);
                renderItem.IsFirstRenderTimeSet = true;
                if (preparation.Mode == DanmakuMode.Rolling)
                {
                    renderItem.X -= ageOffset;
                }

                if (preparation.Mode == DanmakuMode.ReverseRolling)
                {
                    renderItem.X += ageOffset;
                }

                bool pastReleaseThreshold;
                if (preparation.Mode == DanmakuMode.Rolling)
                {
                    pastReleaseThreshold = renderItem.X < CanvasWidth - renderItem.Width - 48f;
                }
                else if (preparation.Mode == DanmakuMode.ReverseRolling)
                {
                    pastReleaseThreshold = renderItem.X > 48f;
                }
                else
                {
                    pastReleaseThreshold = false;
                }

                if (pastReleaseThreshold && renderItem.NeedToReleaseYSlot)
                {
                    ySlotManager.ReleaseYSlot(renderItem.Id, (uint)renderItem.StartY);
                    renderItem.NeedToReleaseYSlot = false;
                }
            }

            lock (_renderLayerList[layerId].RenderList)
            {
                renderItem.Item = live;
                _renderLayerList[layerId].RenderList.Add(renderItem);
                addedToRenderList = true;
            }
        }
        catch (Exception ex)
        {
            if (_ownerThread != 0)
            {
                throw;
            }

            Logger.Log("Error rendering danmaku: " + ex.Message);
        }
        finally
        {
            if (textLayout != null)
            {
                textLayout.Dispose();
            }

            if (renderItem != null && !addedToRenderList)
            {
                _resourceManager.ObjectPool.ReturnRenderItem(renderItem);
            }
        }
    }

    private void CalculateAdvancedPosition(DanmakuDirectXRenderItem renderItem)
    {
        if (renderItem.Item.AlignmentMode == DanmakuAlignmentMode.Default)
        {
            renderItem.StartX = ((renderItem.Item.StartX > 1f) ? renderItem.Item.StartX : (renderItem.Item.StartX * CanvasWidth));
            renderItem.StartY = ((renderItem.Item.StartY > 1f) ? renderItem.Item.StartY : (renderItem.Item.StartY * CanvasHeight));
            renderItem.EndX = ((renderItem.Item.EndX > 1f) ? renderItem.Item.EndX : (renderItem.Item.EndX * CanvasWidth));
            renderItem.EndY = ((renderItem.Item.EndY > 1f) ? renderItem.Item.EndY : (renderItem.Item.EndY * CanvasHeight));
            switch (renderItem.Item.AnchorMode)
            {
                case DanmakuAlignmentMode.LowerCenter:
                case DanmakuAlignmentMode.MiddleCenter:
                case DanmakuAlignmentMode.UpperCenter:
                    renderItem.StartX -= renderItem.Width / 2f;
                    renderItem.EndX -= renderItem.Width / 2f;
                    break;
                case DanmakuAlignmentMode.LowerRight:
                case DanmakuAlignmentMode.MiddleRight:
                case DanmakuAlignmentMode.UpperRight:
                    renderItem.StartX -= renderItem.Width;
                    renderItem.EndX -= renderItem.Width;
                    break;
            }

            switch (renderItem.Item.AnchorMode)
            {
                case DanmakuAlignmentMode.LowerLeft:
                case DanmakuAlignmentMode.LowerCenter:
                case DanmakuAlignmentMode.LowerRight:
                    renderItem.StartY -= renderItem.Height;
                    renderItem.EndY -= renderItem.Height;
                    break;
                case DanmakuAlignmentMode.MiddleLeft:
                case DanmakuAlignmentMode.MiddleCenter:
                case DanmakuAlignmentMode.MiddleRight:
                    renderItem.StartY -= renderItem.Height / 2f;
                    renderItem.EndY -= renderItem.Height / 2f;
                    break;
            }
        }
        else
        {
            if (renderItem.Item.AlignmentMode == DanmakuAlignmentMode.LowerLeft || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.MiddleLeft || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.UpperLeft)
            {
                renderItem.StartX = renderItem.Item.MarginLeft;
            }
            else if (renderItem.Item.AlignmentMode == DanmakuAlignmentMode.LowerCenter || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.MiddleCenter || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.UpperCenter)
            {
                renderItem.StartX = (CanvasWidth - renderItem.Width) / 2f;
            }
            else if (renderItem.Item.AlignmentMode == DanmakuAlignmentMode.LowerRight || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.MiddleRight || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.UpperRight)
            {
                renderItem.StartX = CanvasWidth - renderItem.Width - (float)renderItem.Item.MarginRight;
            }

            if (renderItem.Item.AlignmentMode == DanmakuAlignmentMode.LowerLeft || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.LowerCenter || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.LowerRight)
            {
                renderItem.StartY = CanvasHeight - renderItem.Height - (float)renderItem.Item.MarginBottom;
            }
            else if (renderItem.Item.AlignmentMode == DanmakuAlignmentMode.MiddleLeft || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.MiddleCenter || renderItem.Item.AlignmentMode == DanmakuAlignmentMode.MiddleRight)
            {
                renderItem.StartY = (CanvasHeight - renderItem.Height) / 2f;
            }
            else
            {
                renderItem.StartY = 0f;
            }

            renderItem.EndX = renderItem.StartX;
            renderItem.EndY = renderItem.StartY;
        }

        renderItem.TranslationSpeedX = ((renderItem.Item.TranslationDurationMs != 0) ? ((renderItem.EndX - renderItem.StartX) / (float)renderItem.Item.TranslationDurationMs) : 0f);
        renderItem.TranslationSpeedY = ((renderItem.Item.TranslationDurationMs != 0) ? ((renderItem.EndY - renderItem.StartY) / (float)renderItem.Item.TranslationDurationMs) : 0f);
    }

    private void UpdateDanmaku(TimeSpan elapsedTime, TimeSpan totalTime)
    {
        float elapsedMs = (float)elapsedTime.TotalMilliseconds;
        UpdatePerformanceStats(elapsedTime);
        for (uint num = 0u; num < _renderLayerList.Length; num++)
        {
            UpdateLayerDanmaku(num, elapsedMs, totalTime);
        }
    }

    /// <summary>
    /// 更新单个层的弹幕（线程安全）
    /// </summary>
    private void UpdateLayerDanmaku(uint layerId, float elapsedMs, TimeSpan totalTime)
    {
        if (_isStopped)
        {
            return;
        }

        DanmakuYSlotManager ySlotManager = _renderLayerList[layerId].YSlotManager;
        List<DanmakuDirectXRenderItem> renderList = _renderLayerList[layerId].RenderList;
        lock (renderList)
        {
            int num = renderList.Count - 1;
            while (num >= 0 && !_isStopped)
            {
                DanmakuDirectXRenderItem renderItem = renderList[num];
                if (!renderItem.IsFirstRenderTimeSet)
                {
                    renderItem.FirstRenderTime = totalTime;
                    renderItem.IsFirstRenderTimeSet = true;
                }

                float ageMs = (float)(totalTime - renderItem.FirstRenderTime).TotalMilliseconds;
                bool shouldRemove = false;
                switch (renderItem.Item.Mode)
                {
                    case DanmakuMode.Rolling:
                        if (!_isPaused || _rebuilding)
                        {
                            renderItem.X -= elapsedMs * AdjustRollingSpeedByWidth(_configState.RollingSpeed, renderItem.Width);
                        }

                        if (renderItem.NeedToReleaseYSlot && renderItem.X < CanvasWidth - renderItem.Width - 48f)
                        {
                            ySlotManager.ReleaseYSlot(renderItem.Id, (uint)renderItem.StartY);
                            renderItem.NeedToReleaseYSlot = false;
                        }

                        if ((double)renderItem.X < (double)(0f - renderItem.Width) * 1.2)
                        {
                            shouldRemove = true;
                        }

                        break;
                    case DanmakuMode.Bottom:
                    case DanmakuMode.Top:
                    {
                        renderItem.X = (CanvasWidth - renderItem.Width) / 2f;
                        float durationMs = ((renderItem.Item.DurationMs != 0) ? ((float)renderItem.Item.DurationMs) : DefaultBottomAndTopDurationMs);
                        if (ageMs > durationMs)
                        {
                            shouldRemove = true;
                            if (renderItem.NeedToReleaseYSlot)
                            {
                                ySlotManager.ReleaseYSlot(renderItem.Id, (uint)renderItem.StartY);
                            }
                        }

                        break;
                    }

                    case DanmakuMode.ReverseRolling:
                        if (!_isPaused || _rebuilding)
                        {
                            renderItem.X += elapsedMs * AdjustRollingSpeedByWidth(_configState.RollingSpeed, renderItem.Width);
                        }

                        if (renderItem.NeedToReleaseYSlot && renderItem.X > 48f)
                        {
                            ySlotManager.ReleaseYSlot(renderItem.Id, (uint)renderItem.StartY);
                            renderItem.NeedToReleaseYSlot = false;
                        }

                        if (renderItem.X >= CanvasWidth)
                        {
                            shouldRemove = true;
                        }

                        break;
                }

                if (shouldRemove)
                {
                    TextureCacheKey textureCacheKey = GetTextureCacheKey(renderItem);
                    _resourceManager.ObjectPool.MarkTextureUnused(textureCacheKey);
                    _resourceManager.ObjectPool.ReturnRenderItem(renderItem);
                    renderList.RemoveAt(num);
                }

                num--;
            }
        }
    }

    private void RenderDanmaku(bool sessionAlreadyOpen = false)
    {
        VerifyRenderOwner();
        using (_resourceManager.ObjectPool.Borrow())
        {
            if (_resourceManager.D2DContext == null || CanvasWidth <= 0f || CanvasHeight <= 0f || _isStopped)
            {
                return;
            }

            try
            {
                if (!sessionAlreadyOpen)
                {
                    _resourceManager.D2DContext.BeginDraw();
                }

                _resourceManager.D2DContext.Clear(_clearColor);
                int totalCount = DrawVisibleItems(DrawDanmakuText);
                if (DebugMode)
                {
                    RenderDebugInfo(totalCount);
                }

                Result endDrawResult = (sessionAlreadyOpen ? Result.Ok : _resourceManager.D2DContext.EndDraw(out _, out _));
                if (!endDrawResult.Failure)
                {
                    return;
                }

                if (_ownerThread != 0)
                {
                    endDrawResult.CheckError();
                }

                Logger.Log($"EndDraw failed: {endDrawResult}");
                if (_resourceManager.D3DDevice != null)
                {
                    Result deviceRemovedReason = _resourceManager.D3DDevice.DeviceRemovedReason;
                    if (deviceRemovedReason.Failure)
                    {
                        Logger.Log($"Device lost: {_resourceManager.D3DDevice.DeviceRemovedReason}");
                    }
                }
            }
            catch (Exception ex)
            {
                if (_ownerThread != 0)
                {
                    throw;
                }

                Logger.Log("RenderDanmaku error: " + ex.Message);
            }
        }
    }

    internal int DrawVisibleItems(Action<DanmakuDirectXRenderItem, float, float> draw)
    {
        VerifyRenderOwner();
        using (_resourceManager.ObjectPool.Borrow())
        {
            int totalCount = 0;
            for (uint layerId = 0u; layerId < _renderLayerList.Length; layerId++)
            {
                if (!_renderLayerList[layerId].IsEnabled)
                {
                    continue;
                }

                List<DanmakuDirectXRenderItem> renderList = _renderLayerList[layerId].RenderList;
                if (renderList.Count == 0)
                {
                    continue;
                }

                int count;
                lock (renderList)
                {
                    count = renderList.Count;
                    if (_renderSnapshots[layerId].Length < count)
                    {
                        _renderSnapshots[layerId] = new DanmakuDirectXRenderItem[count * 2];
                    }

                    renderList.CopyTo(_renderSnapshots[layerId], 0);
                }

                for (int i = 0; i < count; i++)
                {
                    DanmakuDirectXRenderItem renderItem = _renderSnapshots[layerId][i];
                    if (!_isStopped && renderItem.IsFirstRenderTimeSet)
                    {
                        totalCount++;
                        float x = renderItem.X;
                        float y;
                        switch (renderItem.Item.Mode)
                        {
                            case DanmakuMode.Rolling:
                            case DanmakuMode.ReverseRolling:
                                y = renderItem.StartY;
                                break;
                            case DanmakuMode.Bottom:
                                y = Math.Max((_configState.NoOverlapSubtitle ? Math.Max(CanvasHeight - 100f, CanvasHeight * 0.8f) : CanvasHeight) - renderItem.Height - renderItem.StartY, 0f);
                                y -= (float)renderItem.Item.MarginBottom;
                                break;
                            case DanmakuMode.Top:
                                y = renderItem.StartY;
                                break;
                            default:
                                y = 0f;
                                break;
                        }

                        draw(renderItem, x, y);
                    }
                }
            }

            return totalCount;
        }
    }

    public void SetLayerRenderState(uint layerId, bool render)
    {
        VerifyRenderOwner();
        if (_renderLayerList != null && layerId < _renderLayerList.Length)
        {
            _renderLayerList[layerId].IsEnabled = render;
        }
    }

    public void ClearLayer(uint layerId)
    {
        VerifyRenderOwner();
        if (_renderLayerList != null && layerId < _renderLayerList.Length)
        {
            _renderLayerList[layerId].Clear(_resourceManager.ObjectPool);
        }
    }

    public void Clear()
    {
        VerifyRenderOwner();
        if (_renderLayerList != null)
        {
            for (int i = 0; i < _renderLayerList.Length; i++)
            {
                _renderLayerList[i].Clear(_resourceManager.ObjectPool);
            }

            _resourceManager.ObjectPool.ClearTextures();
        }
    }

    public void Start()
    {
        _isStopped = false;
        _isPaused = false;
        _frameStopwatch.Start();
        _gameLoopThread?.StartDispatcher();
    }

    public void Pause()
    {
        _isPaused = true;
        _frameStopwatch.Stop();
    }

    public void Stop()
    {
        _isStopped = true;
        _gameLoopThread?.StopDispatcher();
        Clear();
        Logger.Log("DanmakuDirectXRender is stopped");
    }

    public void Dispose()
    {
        if (_ownerThread != 0)
        {
            DisposeOwned();
            return;
        }

        _isStopped = true;
        _isPaused = true;
        Microsoft.UI.Xaml.Media.CompositionTarget.Rendering -= OnRenderingSignal;
        _gameLoopThread?.Dispose();
        _gameLoopThread = null;
        Clear();
        if (_resourceManager != null)
        {
            _resourceManager.ScaleChanged -= OnResourceManagerScaleChanged;
            _resourceManager.SizeChanged -= OnResourceManagerSizeChanged;
        }

        if (_swapChainPanel != null)
        {
            _swapChainPanel = null;
        }

        ID2D1SolidColorBrush cachedOutlineBrush = _cachedOutlineBrush;
        if (cachedOutlineBrush != null)
        {
            cachedOutlineBrush.Dispose();
        }

        _cachedOutlineBrush = null;
        _debugRenderer?.Dispose();
        _debugRenderer = null;
        _resourceManager?.Dispose();
        Logger.Log("DanmakuDirectXRender is disposed");
    }

    private void RenderDebugInfo(int totalCount)
    {
        if (CanvasWidth != 0f && _resourceManager != null)
        {
            if (_debugRenderer == null)
            {
                _debugRenderer = new DebugRenderer(_resourceManager.D2DContext, _resourceManager.DWriteFactory);
            }

            DebugInfo debugInfo = new DebugInfo
            {
                BufferWidth = (int)CanvasWidth,
                BufferHeight = (int)CanvasHeight,
                LogicalWidth = _resourceManager.LogicalWidth,
                LogicalHeight = _resourceManager.LogicalHeight,
                ScaleX = _scale,
                ScaleY = _scale,
                DanmakuCount = totalCount,
                RunningTime = _lastFrameTime,
                FrameRate = _currentFrameRate,
            };
            _debugRenderer.RenderDebugInfo(debugInfo, _scale);
        }
    }

    /// <summary>
    /// 更新性能统计
    /// </summary>
    private void UpdatePerformanceStats(TimeSpan elapsedTime)
    {
        if (elapsedTime.TotalSeconds > 0.0)
        {
            double frameRate = 1.0 / elapsedTime.TotalSeconds;
            _currentFrameRate = _currentFrameRate * 0.9 + frameRate * 0.1;
        }
    }

    /// <summary>
    /// 游戏循环启动时调用.
    /// </summary>
    void IGameLoopClient.OnGameLoopStarting()
    {
        Logger.Log("Game loop thread started");
    }

    /// <summary>
    /// 游戏循环停止时调用.
    /// </summary>
    void IGameLoopClient.OnGameLoopStopped()
    {
        Logger.Log("Game loop thread stopped");
    }

    /// <summary>
    /// 渲染帧的主方法（在游戏循环线程上调用）.
    /// </summary>
    private void RenderFrame()
    {
        if (_isRendering || _isPaused || _isStopped || _resourceManager.D2DContext == null)
        {
            return;
        }

        _isRendering = true;
        try
        {
            TimeSpan elapsed = _frameStopwatch.Elapsed;
            TimeSpan frameTime = elapsed - _lastFrameTime;
            _lastFrameTime = elapsed;
            _totalTime += frameTime;
            UpdatePerformanceStats(frameTime);
            bool startedNoGCRegion = false;
            if (!_isInNoGCRegion)
            {
                try
                {
                    if (GC.TryStartNoGCRegion(30000000L, disallowFullBlockingGC: true))
                    {
                        _isInNoGCRegion = true;
                        startedNoGCRegion = true;
                    }
                }
                catch
                {
                }
            }

            try
            {
                UpdateDanmaku(frameTime, _totalTime);
                RenderDanmaku();
                Vortice.DXGI.IDXGISwapChain1 swapChain = _resourceManager.SwapChain;
                Result? presentResult = ((swapChain != null) ? new Result?(swapChain.Present(1u, Vortice.DXGI.PresentFlags.None)) : ((Result?)null));
                if (presentResult.HasValue)
                {
                    Result value = presentResult.Value;
                    if (value.Failure)
                    {
                        Logger.Log($"Present failed: {presentResult.Value}");
                    }
                }
            }
            finally
            {
                if (startedNoGCRegion && _isInNoGCRegion)
                {
                    try
                    {
                        GC.EndNoGCRegion();
                        _isInNoGCRegion = false;
                    }
                    catch
                    {
                        _isInNoGCRegion = false;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Log("Render error: " + ex.Message);
            if (_isInNoGCRegion)
            {
                try
                {
                    GC.EndNoGCRegion();
                }
                catch
                {
                }

                _isInNoGCRegion = false;
            }
        }
        finally
        {
            _isRendering = false;
        }
    }

    /// <summary>
    /// 获取或创建文本格式（使用缓存提升性能）.
    /// </summary>
    /// <param name="fontFamily">字体名称.</param>
    /// <param name="fontSize">字体大小.</param>
    /// <param name="isBold">是否粗体.</param>
    /// <returns>DirectWrite 文本格式.</returns>
    private IDWriteTextFormat GetOrCreateTextFormat(string fontFamily, float fontSize, bool isBold)
    {
        string key = $"{fontFamily}_{fontSize:F1}_{isBold}";
        lock (_resourceManager.CacheLock)
        {
            if (!_resourceManager.TextFormatCache.TryGetValue(key, out IDWriteTextFormat value))
            {
                value = _resourceManager.DWriteFactory.CreateTextFormat(fontFamily, isBold ? FontWeight.Bold : FontWeight.Normal, FontStyle.Normal, FontStretch.Normal, fontSize);
                value.WordWrapping = WordWrapping.NoWrap;
                _resourceManager.TextFormatCache[key] = value;
            }

            return value;
        }
    }

    /// <summary>
    /// 获取或创建画刷（使用缓存提升性能）.
    /// </summary>
    /// <param name="color">颜色.</param>
    /// <returns>D2D1 纯色画刷.</returns>
    private ID2D1SolidColorBrush GetOrCreateBrush(Windows.UI.Color color)
    {
        uint key = (uint)((color.A << 24) | (color.R << 16) | (color.G << 8) | color.B);
        lock (_resourceManager.CacheLock)
        {
            if (!_resourceManager.BrushCache.TryGetValue(key, out ID2D1SolidColorBrush value))
            {
                Vortice.Mathematics.Color brushColor = new Vortice.Mathematics.Color(color.R, color.G, color.B, color.A);
                value = _resourceManager.D2DContext.CreateSolidColorBrush(brushColor, null);
                _resourceManager.BrushCache[key] = value;
            }

            return value;
        }
    }

    /// <summary>
    /// 创建颜色画刷（不使用缓存）.
    /// </summary>
    /// <param name="color">颜色.</param>
    /// <returns>D2D1 纯色画刷.</returns>
    private ID2D1SolidColorBrush CreateColorBrush(Windows.UI.Color color)
    {
        Vortice.Mathematics.Color brushColor = new Vortice.Mathematics.Color(color.R, color.G, color.B, color.A);
        return _resourceManager.D2DContext.CreateSolidColorBrush(brushColor, null);
    }

    /// <summary>
    /// 创建文本的位图纹理（离屏渲染）.
    /// </summary>
    /// <param name="renderItem">要渲染的弹幕项.</param>
    /// <returns>创建的位图，如果失败则返回 null.</returns>
    private ID2D1Bitmap1 CreateTextBitmap(DanmakuDirectXRenderItem renderItem)
    {
        try
        {
            float outlinePadding = (renderItem.Item.HasOutline ? ((float)_configState.OutlineSize * 2f) : 0f);
            int width = (int)Math.Ceiling(renderItem.Width + outlinePadding);
            int height = (int)Math.Ceiling(renderItem.Height + outlinePadding);
            if (width <= 0 || height <= 0 || width > 4096 || height > 4096)
            {
                return null;
            }

            using (ID2D1BitmapRenderTarget compatibleTarget = _resourceManager.D2DContext.CreateCompatibleRenderTarget(new SizeI(width, height)))
            {
                compatibleTarget.BeginDraw();
                compatibleTarget.Clear(_clearColor);
                float offset = (renderItem.Item.HasOutline ? ((float)_configState.OutlineSize) : 0f);
                if (renderItem.Item.HasOutline && _configState.OutlineSize > 0.0)
                {
                    Windows.UI.Color outlineColor = ((renderItem.Item.TextColor.R + renderItem.Item.TextColor.G + renderItem.Item.TextColor.B < 32) ? Microsoft.UI.Colors.White : renderItem.Item.OutlineColor);
                    outlineColor.A = byte.MaxValue;
                    using (ID2D1SolidColorBrush outlineBrush = compatibleTarget.CreateSolidColorBrush(new Color4((float)(int)outlineColor.R / 255f, (float)(int)outlineColor.G / 255f, (float)(int)outlineColor.B / 255f, 1f), null))
                    {
                        float strokeWidth = (float)_configState.OutlineSize;
                        for (int i = 0; i < _outlineOffsets.Length; i++)
                        {
                            Vector2 vector = _outlineOffsets[i] * strokeWidth;
                            _reusableVector2.X = offset + vector.X;
                            _reusableVector2.Y = offset + vector.Y;
                            compatibleTarget.DrawTextLayout(_reusableVector2, renderItem.TextLayout, outlineBrush, DrawTextOptions.EnableColorFont);
                        }
                    }
                }

                using (ID2D1SolidColorBrush textBrush = compatibleTarget.CreateSolidColorBrush(new Color4((float)(int)renderItem.Item.TextColor.R / 255f, (float)(int)renderItem.Item.TextColor.G / 255f, (float)(int)renderItem.Item.TextColor.B / 255f, 1f), null))
                {
                    _reusableVector2.X = offset;
                    _reusableVector2.Y = offset;
                    compatibleTarget.DrawTextLayout(_reusableVector2, renderItem.TextLayout, textBrush, DrawTextOptions.EnableColorFont);
                    Result endDrawResult = compatibleTarget.EndDraw(out _, out _);
                    if (endDrawResult.Failure)
                    {
                        if (_ownerThread != 0)
                        {
                            endDrawResult.CheckError();
                        }

                        Logger.Log($"CreateTextBitmap EndDraw failed: {endDrawResult}");
                        return null;
                    }

                    using (ID2D1Bitmap bitmap = compatibleTarget.Bitmap)
                    {
                        return bitmap.QueryInterface<ID2D1Bitmap1>();
                    }
                }
            }
        }
        catch (Exception ex)
        {
            if (_ownerThread != 0)
            {
                throw;
            }

            Logger.Log("CreateTextBitmap failed: " + ex.Message);
            return null;
        }
    }

    /// <summary>
    /// 🚀 GC 优化：生成纹理缓存的键（零分配，使用结构体）.
    /// </summary>
    /// <param name="renderItem">渲染项.</param>
    /// <returns>缓存键结构体.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static TextureCacheKey GetTextureCacheKey(DanmakuDirectXRenderItem renderItem)
    {
        return new TextureCacheKey(renderItem.Item.Text, renderItem.Item.TextColor, renderItem.Item.OutlineColor, renderItem.FontSize, renderItem.Item.HasOutline);
    }

    /// <summary>
    /// 绘制弹幕文本（主入口，优先使用纹理缓存）.
    /// </summary>
    /// <param name="renderItem">要绘制的渲染项.</param>
    /// <param name="x">X 坐标.</param>
    /// <param name="y">Y 坐标.</param>
    private void DrawDanmakuText(DanmakuDirectXRenderItem renderItem, float x, float y)
    {
        if (renderItem.TextLayout == null)
        {
            Logger.Log("TextLayout is null for: " + renderItem.Item.Text);
            return;
        }

        try
        {
            if (!_enableTextureCache)
            {
                DrawDanmakuTextDirect(renderItem, x, y);
            }
            else if (!TryDrawCachedTexture(renderItem, x, y))
            {
                DrawAndCacheTexture(renderItem, x, y);
            }
        }
        catch (Exception ex)
        {
            if (_ownerThread != 0)
            {
                throw;
            }

            Logger.Log($"DrawDanmakuText error for '{renderItem.Item.Text}' at ({x},{y}): {ex.Message}");
            try
            {
                DrawDanmakuTextDirect(renderItem, x, y);
            }
            catch (Exception ex2)
            {
                Logger.Log("Fallback drawing failed: " + ex2.Message);
            }
        }
    }

    /// <summary>
    /// 直接绘制弹幕文本（回退方法，仅用于错误恢复）.
    /// </summary>
    /// <param name="renderItem">要渲染的渲染项.</param>
    /// <param name="x">X 坐标.</param>
    /// <param name="y">Y 坐标.</param>
    private void DrawDanmakuTextDirect(DanmakuDirectXRenderItem renderItem, float x, float y)
    {
        Rect rect = new Rect(x, y, renderItem.Width, renderItem.Height);
        if (renderItem.Item.HasBorder || DebugMode)
        {
            ID2D1SolidColorBrush borderBrush = GetOrCreateBrush(_configState.BorderColor);
            if (borderBrush != null)
            {
                _resourceManager.D2DContext.DrawRectangle(rect, borderBrush, 2f);
            }
        }

        if (renderItem.Item.HasOutline && _configState.OutlineSize > 0.0)
        {
            Windows.UI.Color color = ((renderItem.Item.TextColor.R + renderItem.Item.TextColor.G + renderItem.Item.TextColor.B < 32) ? Microsoft.UI.Colors.White : renderItem.Item.OutlineColor);
            ID2D1SolidColorBrush outlineBrush = GetOrCreateBrush(color);
            float strokeWidth = (float)_configState.OutlineSize;
            for (int i = 0; i < _outlineOffsets.Length; i++)
            {
                Vector2 vector = _outlineOffsets[i] * strokeWidth;
                _reusableVector2.X = x + vector.X;
                _reusableVector2.Y = y + vector.Y;
                _resourceManager.D2DContext.DrawTextLayout(_reusableVector2, renderItem.TextLayout, outlineBrush, DrawTextOptions.EnableColorFont);
            }
        }

        ID2D1SolidColorBrush textBrush = GetOrCreateBrush(renderItem.Item.TextColor);
        _reusableVector2.X = x;
        _reusableVector2.Y = y;
        _resourceManager.D2DContext.DrawTextLayout(_reusableVector2, renderItem.TextLayout, textBrush, DrawTextOptions.EnableColorFont);
    }

    /// <summary>
    /// 尝试使用对象池中的纹理绘制（快速路径）.
    /// </summary>
    /// <param name="renderItem">要绘制的渲染项.</param>
    /// <param name="x">X 坐标.</param>
    /// <param name="y">Y 坐标.</param>
    /// <returns>如果成功使用缓存绘制返回 true，否则返回 false.</returns>
    private bool TryDrawCachedTexture(DanmakuDirectXRenderItem renderItem, float x, float y)
    {
        TextureCacheKey textureCacheKey = GetTextureCacheKey(renderItem);
        if (_resourceManager.ObjectPool.TryGetTexture(textureCacheKey, out ID2D1Bitmap1 bitmap, out float _, out float _))
        {
            if (bitmap == null)
            {
                return false;
            }

            Matrix3x2 transform = _resourceManager.D2DContext.Transform;
            float outlineSize = (renderItem.Item.HasOutline ? ((float)_configState.OutlineSize) : 0f);
            _reusableMatrix.M11 = 1f;
            _reusableMatrix.M12 = 0f;
            _reusableMatrix.M21 = 0f;
            _reusableMatrix.M22 = 1f;
            _reusableMatrix.M31 = x - outlineSize;
            _reusableMatrix.M32 = y - outlineSize;
            _resourceManager.D2DContext.Transform = _reusableMatrix * transform;
            float opacity = ((renderItem.Item.Mode == DanmakuMode.Advanced || renderItem.Item.Mode == DanmakuMode.Subtitle) ? 1f : ((float)_configState.TextOpacity));
            _resourceManager.D2DContext.DrawBitmap(bitmap, opacity, InterpolationMode.Linear);
            _resourceManager.D2DContext.Transform = transform;
            return true;
        }

        return false;
    }

    /// <summary>
    /// 绘制文本（从对象池获取或创建并缓存）.
    /// </summary>
    /// <param name="renderItem">要绘制的渲染项.</param>
    /// <param name="x">X 坐标.</param>
    /// <param name="y">Y 坐标.</param>
    private void DrawAndCacheTexture(DanmakuDirectXRenderItem renderItem, float x, float y)
    {
        TextureCacheKey textureCacheKey = GetTextureCacheKey(renderItem);
        if (_resourceManager.ObjectPool.TryGetTexture(textureCacheKey, out ID2D1Bitmap1 bitmap, out float _, out float _) && bitmap != null)
        {
            DrawBitmapAtPosition(bitmap, renderItem, x, y);
            return;
        }

        ID2D1Bitmap1 newBitmap = CreateTextBitmap(renderItem);
        if (newBitmap != null)
        {
            _resourceManager.ObjectPool.PreRenderTexture(textureCacheKey, newBitmap, renderItem.Width, renderItem.Height, renderItem.TextLayout);
            DrawBitmapAtPosition(newBitmap, renderItem, x, y);
        }
    }

    /// <summary>
    /// 在指定位置绘制位图（提取的公共方法）.
    /// </summary>
    private void DrawBitmapAtPosition(ID2D1Bitmap1 bitmap, DanmakuDirectXRenderItem renderItem, float x, float y)
    {
        Matrix3x2 transform = _resourceManager.D2DContext.Transform;
        float outlineSize = (renderItem.Item.HasOutline ? ((float)_configState.OutlineSize) : 0f);
        _reusableMatrix.M11 = 1f;
        _reusableMatrix.M12 = 0f;
        _reusableMatrix.M21 = 0f;
        _reusableMatrix.M22 = 1f;
        _reusableMatrix.M31 = x - outlineSize;
        _reusableMatrix.M32 = y - outlineSize;
        _resourceManager.D2DContext.Transform = _reusableMatrix * transform;
        float opacity = ((renderItem.Item.Mode == DanmakuMode.Advanced || renderItem.Item.Mode == DanmakuMode.Subtitle) ? 1f : ((float)_configState.TextOpacity));
        _resourceManager.D2DContext.DrawBitmap(bitmap, opacity, InterpolationMode.Linear);
        _resourceManager.D2DContext.Transform = transform;
    }

    /// <summary>
    /// 根据弹幕宽度调整滚动速度.
    /// </summary>
    /// <param name="rollingSpeed">基础滚动速度.</param>
    /// <param name="width">弹幕宽度.</param>
    /// <returns>调整后的滚动速度.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float AdjustRollingSpeedByWidth(float rollingSpeed, float width)
    {
        return rollingSpeed * (Math.Min(width * 0.0015f, 0.2f) + 1f);
    }

    internal void BeginRebuildOwned(uint target, TimeSpan total)
    {
        VerifyRenderOwner();
        Clear();
        _rebuilding = true;
        _rebuildOrdinal = 0u;
        _rebuildTargetMs = target;
        _rebuildTotal = total;
    }

    internal void AdvanceRebuildOwned(TimeSpan step, TimeSpan total)
    {
        VerifyRenderOwner();
        for (uint num = 0u; num < _renderLayerList.Length; num++)
        {
            UpdateLayerDanmaku(num, (float)step.TotalMilliseconds, total);
        }
    }

    internal void EndRebuildOwned()
    {
        VerifyRenderOwner();
        _rebuilding = false;
    }

    private void VerifyRenderOwner()
    {
        if (_ownerThread != 0)
        {
            if (_ownerThread != Environment.CurrentManagedThreadId)
            {
                throw new InvalidOperationException("Render resource accessed outside OX owner");
            }

            ObjectDisposedException.ThrowIf(_ownedDisposed, this);
        }
    }

    internal void ResizeOwned(CoreSurfaceSize size)
    {
        VerifyRenderOwner();
        Clear();
        _resourceManager.SetOwnedSize(size);
        _scale = size.Scale;
        _dpi = 96f * size.Scale;
        CanvasWidth = size.Width * size.Scale;
        CanvasHeight = size.Height * size.Scale;
        RenderLayer[] renderLayerList = _renderLayerList;
        for (int i = 0; i < renderLayerList.Length; i++)
        {
            renderLayerList[i].UpdateYSlotManagerLength((uint)CanvasHeight, _configState.RollingAreaRatio);
        }
    }

    internal void SetPlaybackOwned(bool playing)
    {
        VerifyRenderOwner();
        _isPaused = !playing;
    }

    internal void DrawOwned(TimeSpan elapsed, TimeSpan total)
    {
        VerifyRenderOwner();
        UpdateDanmaku(elapsed, total);
        RenderDanmaku(sessionAlreadyOpen: true);
    }

    private void DisposeOwned()
    {
        if (!_ownedDisposed)
        {
            VerifyRenderOwner();
            Clear();
            ID2D1SolidColorBrush cachedOutlineBrush = _cachedOutlineBrush;
            if (cachedOutlineBrush != null)
            {
                cachedOutlineBrush.Dispose();
            }

            _cachedOutlineBrush = null;
            _debugRenderer?.Dispose();
            _debugRenderer = null;
            _resourceManager.DisposeOwned();
            _ownedDisposed = true;
        }
    }
}
