// Copyright (c) Richasy. All rights reserved.

using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using WinRT;

namespace Richasy.Danmaku;

internal sealed class CorePanelBinding : ICoreSurfaceBinding
{
    private readonly SwapChainPanel panel;

    private readonly DispatcherQueue queue;

    internal CorePanelBinding(SwapChainPanel panel)
    {
        this.panel = panel;
        queue = panel.DispatcherQueue;
        if (!queue.HasThreadAccess)
        {
            throw new InvalidOperationException("Capture panel binding on UI");
        }
    }

    public bool TryEnqueue(Action callback)
    {
        return queue.TryEnqueue((DispatcherQueueHandler)(() =>
        {
            callback();
        }));
    }

    public unsafe void Bind(nint surface)
    {
        if (!queue.HasThreadAccess)
        {
            throw new InvalidOperationException("Bind on UI only");
        }

        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(CastExtensions.As<IWinRTObject>(panel).NativeObject.ThisPtr, new Guid("63aad0b8-7c24-40ff-85a8-640d944cc325"), out var ppv));
        try
        {
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(IntPtr*)((nint)(*(IntPtr*)ppv) + (nint)3 * (nint)sizeof(nint))))(ppv, surface));
        }
        finally
        {
            Marshal.Release(ppv);
        }
    }
}
