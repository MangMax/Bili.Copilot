// Copyright (c) Richasy. All rights reserved.

using System;

namespace Richasy.Danmaku;

internal interface ICoreSurfaceBinding
{
    bool TryEnqueue(Action callback);

    void Bind(nint surface);
}
