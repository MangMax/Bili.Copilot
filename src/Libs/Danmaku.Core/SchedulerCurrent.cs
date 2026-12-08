// Copyright (c) Richasy. All rights reserved.

using System;

namespace Richasy.Danmaku;

internal readonly record struct SchedulerCurrent(long Instance, long Generation, long Scene, long Intent, bool Playing, bool Stopped, bool Pending, bool Closed, Exception Error);
