// Copyright (c) Richasy. All rights reserved.

using System;

namespace Richasy.Danmaku;

internal readonly record struct CoreResourceStamp(Guid Instance, long Scene, long Intent, long Epoch);
