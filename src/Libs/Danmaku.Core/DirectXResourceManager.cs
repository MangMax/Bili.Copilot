// Copyright (c) Richasy. All rights reserved.

using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using SharpGen.Runtime;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DirectWrite;
using Vortice.DXGI;
using WinRT;
using AlphaMode = Vortice.DXGI.AlphaMode;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace Richasy.Danmaku;

/// <summary>
/// DirectX 资源管理器，负责创建和管理所有 DirectX 资源.
/// </summary>
internal sealed class DirectXResourceManager : IDisposable
{
    private readonly SwapChainPanel _swapChainPanel;
    private float _scale;
    private float _dpi;
    private float _canvasWidth;
    private float _canvasHeight;
    private double _logicalWidth;
    private double _logicalHeight;
    private bool _isDisposed;
    private bool _borrowedContext;

    /// <summary>
    /// D3D11 设备.
    /// </summary>
    public ID3D11Device D3DDevice { get; private set; }

    /// <summary>
    /// D3D11 设备上下文.
    /// </summary>
    public ID3D11DeviceContext D3DContext { get; private set; }

    /// <summary>
    /// DXGI 交换链.
    /// </summary>
    public IDXGISwapChain1 SwapChain { get; private set; }

    /// <summary>
    /// D3D11 渲染目标视图.
    /// </summary>
    public ID3D11RenderTargetView RenderTargetView { get; private set; }

    /// <summary>
    /// D2D1 工厂.
    /// </summary>
    public ID2D1Factory1 D2DFactory { get; private set; }

    /// <summary>
    /// D2D1 设备.
    /// </summary>
    public ID2D1Device D2DDevice { get; private set; }

    /// <summary>
    /// D2D1 设备上下文.
    /// </summary>
    public ID2D1DeviceContext D2DContext { get; private set; }

    /// <summary>
    /// D2D1 目标位图.
    /// </summary>
    public ID2D1Bitmap1 D2DTargetBitmap { get; private set; }

    /// <summary>
    /// DirectWrite 工厂.
    /// </summary>
    public IDWriteFactory DWriteFactory { get; private set; }

    /// <summary>
    /// DPI 值.
    /// </summary>
    public float Dpi => _dpi;

    /// <summary>
    /// 缩放比例.
    /// </summary>
    public float Scale => _scale;

    /// <summary>
    /// 画布宽度（物理像素）.
    /// </summary>
    public float CanvasWidth => _canvasWidth;

    /// <summary>
    /// 画布高度（物理像素）.
    /// </summary>
    public float CanvasHeight => _canvasHeight;

    /// <summary>
    /// 逻辑宽度（线程安全的缓存值）.
    /// </summary>
    public double LogicalWidth => _logicalWidth;

    /// <summary>
    /// 逻辑高度（线程安全的缓存值）.
    /// </summary>
    public double LogicalHeight => _logicalHeight;

    /// <summary>
    /// 文本格式缓存.
    /// </summary>
    public Dictionary<string, IDWriteTextFormat> TextFormatCache { get; private set; }

    /// <summary>
    /// 画刷缓存.
    /// </summary>
    public Dictionary<uint, ID2D1SolidColorBrush> BrushCache { get; private set; }

    /// <summary>
    /// 对象池管理器（替代 LRU 缓存）.
    /// </summary>
    public ObjectPoolManager ObjectPool { get; private set; }

    /// <summary>
    /// 缓存锁.
    /// </summary>
    public object CacheLock { get; } = new object();

    /// <summary>
    /// 缩放变化事件.
    /// </summary>
    public event EventHandler<float> ScaleChanged;

    /// <summary>
    /// 尺寸变化事件.
    /// </summary>
    public event EventHandler<(double Width, double Height)> SizeChanged;

    internal DirectXResourceManager(ID2D1DeviceContext context, CoreSurfaceSize size)
    {
        _borrowedContext = true;
        D2DContext = context;
        SetOwnedSize(size);
        CreateCaches();
        ObjectPool.BindOwner();
        CreateDWriteFactory();
    }

    internal void SetOwnedSize(CoreSurfaceSize size)
    {
        _scale = size.Scale;
        _dpi = 96f * size.Scale;
        _logicalWidth = size.Width;
        _logicalHeight = size.Height;
        _canvasWidth = size.Width * size.Scale;
        _canvasHeight = size.Height * size.Scale;
    }

    internal void DisposeOwned()
    {
        if (_isDisposed)
        {
            return;
        }

        ObjectPool.Dispose();
        foreach (var format in TextFormatCache.Values)
        {
            format.Dispose();
        }

        TextFormatCache.Clear();
        foreach (var brush in BrushCache.Values)
        {
            brush.Dispose();
        }

        BrushCache.Clear();
        DWriteFactory?.Dispose();
        DWriteFactory = null;
        D2DContext = null;
        _isDisposed = true;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DirectXResourceManager"/> class.
    /// </summary>
    /// <param name="swapChainPanel">SwapChainPanel 控件.</param>
    /// <param name="scale">缩放比例.</param>
    public DirectXResourceManager(SwapChainPanel swapChainPanel, float scale)
    {
        throw new InvalidOperationException("Native resources require CoreResourceOwner");
    }

    /// <summary>
    /// 初始化 DirectX 资源.
    /// </summary>
    private void InitializeDirectX()
    {
        CreateD3DDevice();
        CreateSwapChain();
        CreateRenderTargetView();
        CreateD2DResources();
        CreateDWriteFactory();
        Logger.Log("DirectX resources initialized with color font support");
    }

    /// <summary>
    /// 创建 D3D11 设备.
    /// </summary>
    private void CreateD3DDevice()
    {
        var creationFlags = DeviceCreationFlags.BgraSupport;
        var featureLevels = new[]
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
        };

        D3D11.D3D11CreateDevice(
            null,
            DriverType.Hardware,
            creationFlags,
            featureLevels,
            out ID3D11Device device,
            out ID3D11DeviceContext context);

        D3DDevice = device;
        D3DContext = context;
    }

    /// <summary>
    /// 创建交换链.
    /// </summary>
    private void CreateSwapChain()
    {
        using var dxgiDevice = D3DDevice.QueryInterface<IDXGIDevice>();
        using var dxgiAdapter = dxgiDevice.GetAdapter();
        using var dxgiFactory = dxgiAdapter.GetParent<IDXGIFactory2>();

        var bufferWidth = (uint)Math.Max(1, (int)_canvasWidth);
        var bufferHeight = (uint)Math.Max(1, (int)_canvasHeight);

        var swapChainDesc = new SwapChainDescription1
        {
            Width = bufferWidth,
            Height = bufferHeight,
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1, 0),
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
        };

        Logger.Log($"Creating SwapChain: Physical={bufferWidth}x{bufferHeight}, Scale={_scale}");

        SwapChain = dxgiFactory.CreateSwapChainForComposition(D3DDevice, swapChainDesc, null);

        SetSwapChainOnPanel();

        Logger.Log($"SwapChain set successfully, physical size: {swapChainDesc.Width}x{swapChainDesc.Height}");
    }

    /// <summary>
    /// 将交换链关联到 SwapChainPanel.
    /// </summary>
    private void SetSwapChainOnPanel()
    {
        Result setSwapChainResult;
        unsafe
        {
            var panelPtr = WinRT.CastExtensions.As<IWinRTObject>(_swapChainPanel).NativeObject.ThisPtr;

            var guid = typeof(ISwapChainPanelNative).GUID;
            void* nativePanelPtr;
            var hr = ((delegate* unmanaged[Stdcall]<nint, Guid*, void**, int>)(*(void***)panelPtr)[0])(panelPtr, &guid, &nativePanelPtr);
            if (hr < 0)
            {
                Logger.Log($"QueryInterface for ISwapChainPanelNative failed: 0x{hr:X8}");
                throw new COMException("Failed to query ISwapChainPanelNative interface", hr);
            }

            try
            {
                hr = ((delegate* unmanaged[Stdcall]<void*, nint, int>)(*(void***)nativePanelPtr)[3])(nativePanelPtr, SwapChain.NativePointer);
                setSwapChainResult = new Result(hr);
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<void*, uint>)(*(void***)nativePanelPtr)[2])(nativePanelPtr);
            }
        }

        if (setSwapChainResult.Failure)
        {
            Logger.Log($"SetSwapChain failed: {setSwapChainResult}");
            throw new Exception($"Failed to set swap chain: {setSwapChainResult}");
        }

        SetTransformMatrix();
    }

    /// <summary>
    /// 设置变换矩阵：将物理像素坐标映射到逻辑像素空间.
    /// 在超采样模式下，SwapChain 使用物理像素大小，需要通过矩阵变换映射回 SwapChainPanel 的逻辑像素坐标系.
    /// </summary>
    private void SetTransformMatrix()
    {
        if (SwapChain != null)
        {
            var matrixTransform = new Matrix3x2
            {
                M11 = (float)(1.0 / _scale),
                M22 = (float)(1.0 / _scale),
            };

            using var swapChain2 = SwapChain.QueryInterface<IDXGISwapChain2>();
            swapChain2.MatrixTransform = matrixTransform;
            Logger.Log($"SetTransformMatrix: scale={_scale}, matrix=({matrixTransform.M11},{matrixTransform.M22})");
        }
    }

    /// <summary>
    /// 创建渲染目标视图.
    /// </summary>
    private void CreateRenderTargetView()
    {
        using var backBuffer = SwapChain.GetBuffer<ID3D11Texture2D>(0u);
        RenderTargetView = D3DDevice.CreateRenderTargetView(backBuffer, null);
    }

    /// <summary>
    /// 创建 D2D 资源.
    /// </summary>
    private void CreateD2DResources()
    {
        D2DFactory = D2D1.D2D1CreateFactory<ID2D1Factory1>();
        using var dxgiDevice = D3DDevice.QueryInterface<IDXGIDevice>();
        D2DDevice = D2DFactory.CreateDevice(dxgiDevice);
        D2DContext = D2DDevice.CreateDeviceContext(DeviceContextOptions.EnableMultithreadedOptimizations);
        D2DContext.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Grayscale;
        CreateD2DRenderTarget();
    }

    /// <summary>
    /// 创建 D2D 渲染目标.
    /// </summary>
    private void CreateD2DRenderTarget()
    {
        using var dxgiBackBuffer = SwapChain.GetBuffer<IDXGISurface>(0u);
        // 关键修复：使用标准 96 DPI，因为 CanvasWidth/Height 已经是物理像素
        // 这样 D2D 的逻辑坐标就直接对应物理像素，避免"双重缩放"问题
        var bitmapProperties = new BitmapProperties1(
            new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied),
            96f,
            96f,
            BitmapOptions.Target | BitmapOptions.CannotDraw);
        D2DTargetBitmap = D2DContext.CreateBitmapFromDxgiSurface(dxgiBackBuffer, bitmapProperties);
        D2DContext.Target = D2DTargetBitmap;
        D2DContext.AntialiasMode = AntialiasMode.PerPrimitive;
        D2DContext.TextAntialiasMode = Vortice.Direct2D1.TextAntialiasMode.Cleartype;
        Logger.Log($"D2D Render Target created: Bitmap DPI=96 (physical pixels), Display DPI={_dpi}, Scale={_scale}");
    }

    /// <summary>
    /// 创建 DirectWrite 工厂.
    /// </summary>
    private void CreateDWriteFactory()
    {
        DWriteFactory = DWrite.DWriteCreateFactory<IDWriteFactory>();
    }

    /// <summary>
    /// 创建缓存字典.
    /// </summary>
    private void CreateCaches()
    {
        TextFormatCache = new Dictionary<string, IDWriteTextFormat>();
        BrushCache = new Dictionary<uint, ID2D1SolidColorBrush>();
        ObjectPool = new ObjectPoolManager();
    }

    /// <summary>
    /// 重新创建渲染目标视图（当窗口大小改变时调用）.
    /// </summary>
    public void RecreateRenderTargetView()
    {
        RenderTargetView?.Dispose();
        CreateRenderTargetView();
    }

    /// <summary>
    /// 重新创建 D2D 渲染目标（当窗口大小改变时调用）.
    /// </summary>
    public void RecreateD2DRenderTarget()
    {
        D2DTargetBitmap?.Dispose();
        CreateD2DRenderTarget();
    }

    /// <summary>
    /// 更新缩放比例和 DPI.
    /// </summary>
    /// <param name="scale">新的缩放比例.</param>
    public void UpdateScale(float scale)
    {
        _scale = scale;
        _dpi = 96f * _scale;
        SetTransformMatrix();
        Logger.Log($"Scale updated: {_scale}, DPI={_dpi}");
    }

    /// <summary>
    /// 调整交换链大小.
    /// </summary>
    /// <param name="width">新宽度（逻辑像素）.</param>
    /// <param name="height">新高度（逻辑像素）.</param>
    public void ResizeSwapChain(float width, float height)
    {
        if (SwapChain == null)
        {
            return;
        }

        _canvasWidth = width * _scale;
        _canvasHeight = height * _scale;
        D2DContext.Target = null;
        D2DTargetBitmap?.Dispose();
        D2DTargetBitmap = null;
        RenderTargetView?.Dispose();
        RenderTargetView = null;

        var physicalWidth = (uint)Math.Max(1, (int)_canvasWidth);
        var physicalHeight = (uint)Math.Max(1, (int)_canvasHeight);
        SwapChain.ResizeBuffers(3u, physicalWidth, physicalHeight, Format.B8G8R8A8_UNorm, SwapChainFlags.None);
        SetTransformMatrix();
        CreateRenderTargetView();
        CreateD2DRenderTarget();
        Logger.Log($"SwapChain resized: Logical={width}x{height}, Physical={physicalWidth}x{physicalHeight}, Scale={_scale}");
    }

    /// <summary>
    /// 处理 CompositionScaleChanged 事件.
    /// </summary>
    private void OnCompositionScaleChanged(SwapChainPanel sender, object args)
    {
        var newScale = (sender.CompositionScaleX + sender.CompositionScaleY) / 2f;
        if (Math.Abs(newScale - _scale) < 0.001f)
        {
            return;
        }

        _scale = newScale;
        _dpi = 96f * _scale;
        _canvasWidth = (float)_swapChainPanel.ActualWidth * _scale;
        _canvasHeight = (float)_swapChainPanel.ActualHeight * _scale;
        _logicalWidth = _swapChainPanel.ActualWidth;
        _logicalHeight = _swapChainPanel.ActualHeight;
        SetTransformMatrix();
        Logger.Log($"CompositionScale changed: {_scale}, DPI={_dpi}, Canvas={_canvasWidth}x{_canvasHeight}");
        ScaleChanged?.Invoke(this, _scale);
    }

    /// <summary>
    /// 处理 SizeChanged 事件.
    /// </summary>
    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var newWidth = (float)e.NewSize.Width * _scale;
        var newHeight = (float)e.NewSize.Height * _scale;
        if (Math.Abs(newWidth - _canvasWidth) < 0.1f && Math.Abs(newHeight - _canvasHeight) < 0.1f)
        {
            return;
        }

        _canvasWidth = newWidth;
        _canvasHeight = newHeight;
        _logicalWidth = e.NewSize.Width;
        _logicalHeight = e.NewSize.Height;
        _swapChainPanel.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            ResizeSwapChain((float)_logicalWidth, (float)_logicalHeight);
            Logger.Log($"Size changed: Logical={_logicalWidth}x{_logicalHeight}, Canvas={_canvasWidth}x{_canvasHeight}");
            SizeChanged?.Invoke(this, (_logicalWidth, _logicalHeight));
        });
    }

    /// <summary>
    /// 清空所有缓存.
    /// </summary>
    public void ClearAllCaches()
    {
        lock (CacheLock)
        {
            foreach (var format in TextFormatCache.Values)
            {
                if (format != null)
                {
                    format.Dispose();
                }
            }

            TextFormatCache.Clear();
            foreach (var brush in BrushCache.Values)
            {
                if (brush != null)
                {
                    brush.Dispose();
                }
            }

            BrushCache.Clear();
            ObjectPool?.Dispose();
            ObjectPool = new ObjectPoolManager();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_borrowedContext)
        {
            DisposeOwned();
        }
        else if (!_isDisposed)
        {
            _isDisposed = true;
            if (_swapChainPanel != null)
            {
                _swapChainPanel.CompositionScaleChanged -= OnCompositionScaleChanged;
                _swapChainPanel.SizeChanged -= OnSizeChanged;
            }

            ClearAllCaches();
            DWriteFactory?.Dispose();
            D2DTargetBitmap?.Dispose();
            D2DContext?.Dispose();
            D2DDevice?.Dispose();
            D2DFactory?.Dispose();
            RenderTargetView?.Dispose();
            SwapChain?.Dispose();
            D3DContext?.Dispose();
            D3DDevice?.Dispose();
            Logger.Log("DirectX resources disposed");
        }
    }
}
