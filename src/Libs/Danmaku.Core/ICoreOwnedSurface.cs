// Copyright (c) Richasy. All rights reserved.

using System;

namespace Richasy.Danmaku;

internal interface ICoreOwnedSurface : IDisposable
{
    nint Pointer { get; }

    void AcquireLease();

    void ReleaseLease();

    void Initialize(CoreSurfaceSize size);

    void Resize(CoreSurfaceSize size);

    void Prepare();

    void Present();
}
