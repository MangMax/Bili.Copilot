// Copyright (c) Richasy. All rights reserved.

using System;
using System.Numerics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.DCommon;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DXGI.AlphaMode;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;

namespace Richasy.Danmaku;

internal sealed class CoreNativeSurface : ICoreOwnedSurface, IDisposable
{
    private sealed class DrawingSession(CoreNativeSurface surface) : IDisposable
    {
        private bool ended;

        public void Dispose()
        {
            if (ended)
            {
                return;
            }

            surface.Verify();
            ended = true;
            try
            {
                var result = surface.context.EndDraw();
                result.CheckError();
            }
            finally
            {
                surface.session = false;
            }
        }
    }

    private readonly int ownerThread = Environment.CurrentManagedThreadId;

    private ID3D11Device d3d;

    private ID3D11DeviceContext immediate;

    private IDXGISwapChain1 swap;

    private ID2D1Factory1 factory;

    private ID2D1Device device;

    private ID2D1DeviceContext context;

    private ID2D1Bitmap1 target;

    private bool session;

    private bool disposed;

    private nint lease;

    public nint Pointer
    {
        get
        {
            Verify();
            return swap.NativePointer;
        }
    }

    internal ID2D1DeviceContext DrawingContext
    {
        get
        {
            Verify();
            if (!session)
            {
                throw new InvalidOperationException("No drawing session");
            }

            return context;
        }
    }

    internal ID2D1DeviceContext RenderContext
    {
        get
        {
            Verify();
            return context;
        }
    }

    [DllImport("combase.dll")]
    private static extern int RoInitialize(uint kind);

    [DllImport("combase.dll")]
    private static extern void RoUninitialize();

    internal CoreNativeSurface()
    {
        Marshal.ThrowExceptionForHR(RoInitialize(1u));
    }

    private void Verify()
    {
        if (Environment.CurrentManagedThreadId != ownerThread)
        {
            throw new InvalidOperationException("Native resource accessed outside its owner");
        }

        ObjectDisposedException.ThrowIf(disposed, this);
    }

    public void Initialize(CoreSurfaceSize size)
    {
        CreateDevice();
        CreateSwapChain(size);
        CreateDrawingContext();
        CreateTarget(size);
    }

    internal void CreateDevice()
    {
        Verify();
        var result = D3D11.D3D11CreateDevice(null, DriverType.Hardware, DeviceCreationFlags.BgraSupport, new FeatureLevel[] { FeatureLevel.Level_11_0 }, out d3d, out immediate);
        result.CheckError();
    }

    internal void CreateSwapChain(CoreSurfaceSize size)
    {
        Verify();
        using var dxgiDevice = d3d.QueryInterface<IDXGIDevice>();
        using var adapter = dxgiDevice.GetAdapter();
        using var parent = adapter.GetParent<IDXGIFactory2>();
        swap = parent.CreateSwapChainForComposition(d3d, new SwapChainDescription1
        {
            Width = checked((uint)(size.Width * size.Scale)),
            Height = checked((uint)(size.Height * size.Scale)),
            Format = Format.B8G8R8A8_UNorm,
            BufferCount = 2u,
            BufferUsage = Usage.RenderTargetOutput,
            SampleDescription = new SampleDescription(1u, 0u),
            Scaling = Scaling.Stretch,
            SwapEffect = SwapEffect.FlipSequential,
            AlphaMode = AlphaMode.Premultiplied,
        }, null);
    }

    internal void CreateDrawingContext()
    {
        Verify();
        using var dxgiDevice = d3d.QueryInterface<IDXGIDevice>();
        factory = D2D1.D2D1CreateFactory<ID2D1Factory1>(FactoryType.SingleThreaded, DebugLevel.None);
        device = factory.CreateDevice(dxgiDevice);
        context = device.CreateDeviceContext(DeviceContextOptions.None);
    }

    internal void CreateTarget(CoreSurfaceSize size)
    {
        Verify();
        using var buffer = swap.GetBuffer<IDXGISurface>(0u);
        target = context.CreateBitmapFromDxgiSurface(buffer, new BitmapProperties1(new PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied), 96f, 96f, BitmapOptions.Target | BitmapOptions.CannotDraw));
        context.Target = target;
        context.SetDpi(96f, 96f);
        using var swapChain2 = swap.QueryInterface<IDXGISwapChain2>();
        swapChain2.MatrixTransform = Matrix3x2.CreateScale(1f / size.Scale);
    }

    public void Resize(CoreSurfaceSize size)
    {
        Verify();
        if (session)
        {
            throw new InvalidOperationException("Resize during session");
        }

        context.Target = null;
        target?.Dispose();
        target = null;
        var result = swap.ResizeBuffers(2u, checked((uint)(size.Width * size.Scale)), checked((uint)(size.Height * size.Scale)), Format.B8G8R8A8_UNorm, SwapChainFlags.None);
        result.CheckError();
        CreateTarget(size);
    }

    internal IDisposable BeginSession()
    {
        Verify();
        if (session)
        {
            throw new InvalidOperationException("Nested drawing session");
        }

        context.BeginDraw();
        session = true;
        return new DrawingSession(this);
    }

    public void Prepare()
    {
        using (BeginSession())
        {
            context.Clear(new Color4(0f, 0f, 0f, 0f));
        }
    }

    public void Present()
    {
        Verify();
        if (session)
        {
            throw new InvalidOperationException("Present during session");
        }

        var result = swap.Present(1u, PresentFlags.None);
        result.CheckError();
    }

    public void AcquireLease()
    {
        Verify();
        if (lease != 0)
        {
            throw new InvalidOperationException("Duplicate lease");
        }

        lease = Pointer;
        Marshal.AddRef(lease);
    }

    public void ReleaseLease()
    {
        Verify();
        if (lease == 0)
        {
            throw new InvalidOperationException("Missing lease");
        }

        Marshal.Release(lease);
        lease = 0;
    }

    public void Dispose()
    {
        if (!disposed)
        {
            Verify();
            if (session || lease != 0)
            {
                throw new InvalidOperationException("Resource still borrowed");
            }

            if (context != null)
            {
                context.Target = null;
            }

            target?.Dispose();
            target = null;
            context?.Dispose();
            context = null;
            device?.Dispose();
            device = null;
            factory?.Dispose();
            factory = null;
            swap?.Dispose();
            swap = null;
            immediate?.Dispose();
            immediate = null;
            d3d?.Dispose();
            d3d = null;
            disposed = true;
            RoUninitialize();
        }
    }
}
