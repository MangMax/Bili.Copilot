// Copyright (c) Richasy. All rights reserved.

using System;
using Richasy.Danmaku.Models;

namespace Richasy.Danmaku;

internal sealed class CoreRenderSurface : ICoreOwnedSurface, IDisposable, ICoreSceneSurface, ICoreExecutionSurface
{
    private readonly int ownerThread = Environment.CurrentManagedThreadId;

    private readonly CoreNativeSurface native = new CoreNativeSurface();

    private DirectXResourceManager resources;

    private DanmakuDirectXRender renderer;

    private bool disposed;

    private TimeSpan total;

    private TimeSpan elapsed;

    public nint Pointer
    {
        get
        {
            Verify();
            return native.Pointer;
        }
    }

    private void Verify()
    {
        if (ownerThread != Environment.CurrentManagedThreadId)
        {
            throw new InvalidOperationException("Render surface accessed outside OX owner");
        }

        ObjectDisposedException.ThrowIf(disposed, this);
    }

    public void Initialize(CoreSurfaceSize size)
    {
        Verify();
        native.Initialize(size);
        resources = new DirectXResourceManager(native.RenderContext, size);
        renderer = new DanmakuDirectXRender(resources, size);
    }

    public void Add(uint layer, DanmakuItem item)
    {
        Verify();
        renderer.RenderDanmakuItem(layer, item);
    }

    public void AddCaptured(uint layer, DanmakuItem preparation, DanmakuItem live)
    {
        Verify();
        renderer.PrepareDanmakuItem(layer, preparation, live, preparation.BaseFontSize);
    }

    public void SetPlayback(bool playing)
    {
        Verify();
        renderer.SetPlaybackOwned(playing);
    }

    public void Configure(DanmakuConfiguration config)
    {
        Verify();
        renderer.UpdateConfiguration(config);
    }

    internal void SetDebug(bool value)
    {
        Verify();
        renderer.DebugMode = value;
    }

    internal void SetLayer(uint layer, bool value)
    {
        Verify();
        renderer.SetLayerRenderState(layer, value);
    }

    internal void Clear()
    {
        Verify();
        renderer.Clear();
    }

    public void SetTime(TimeSpan step, TimeSpan now)
    {
        Verify();
        elapsed = step;
        total = now;
    }

    public void BeginRebuild(uint target, TimeSpan total)
    {
        Verify();
        renderer.BeginRebuildOwned(target, total);
    }

    public void AdvanceRebuild(TimeSpan step, TimeSpan now)
    {
        Verify();
        renderer.AdvanceRebuildOwned(step, now);
    }

    public void EndRebuild()
    {
        Verify();
        renderer.EndRebuildOwned();
    }

    public void ChangeScene(long scene)
    {
        Verify();
        renderer.Clear();
        elapsed = total = TimeSpan.Zero;
    }

    public void Resize(CoreSurfaceSize size)
    {
        Verify();
        renderer.Clear();
        native.Resize(size);
        renderer.ResizeOwned(size);
    }

    public void Prepare()
    {
        Verify();
        using (resources.ObjectPool.Borrow())
        {
            using (native.BeginSession())
            {
                renderer.DrawOwned(elapsed, total);
            }
        }
    }

    public void Present()
    {
        Verify();
        native.Present();
    }

    public void AcquireLease()
    {
        Verify();
        native.AcquireLease();
    }

    public void ReleaseLease()
    {
        Verify();
        native.ReleaseLease();
    }

    public void Dispose()
    {
        if (!disposed)
        {
            Verify();
            renderer?.Dispose();
            resources?.Dispose();
            native.Dispose();
            renderer = null;
            resources = null;
            disposed = true;
        }
    }
}
