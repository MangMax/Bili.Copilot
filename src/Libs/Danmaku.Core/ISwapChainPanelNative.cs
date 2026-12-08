// Copyright (c) Richasy. All rights reserved.

using SharpGen.Runtime;
using System.Runtime.InteropServices;

namespace Richasy.Danmaku;

[ComImport]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
[Guid("63aad0b8-7c24-40ff-85a8-640d944cc325")]
public interface ISwapChainPanelNative
{
    [PreserveSig]
    Result SetSwapChain([In] nint swapChain);

    [PreserveSig]
    ulong Release();
}
