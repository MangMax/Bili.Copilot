// Copyright (c) Richasy. All rights reserved.

using System;

namespace Richasy.Danmaku;

internal sealed class CorePlaybackClock
{
    private readonly TimeProvider time;

    private long sample;

    private long scene = -1L;

    private long intent = -1L;

    private bool playing;

    private TimeSpan total;

    internal CorePlaybackClock(TimeProvider time = null)
    {
        this.time = time ?? TimeProvider.System;
    }

    internal (TimeSpan Step, TimeSpan Total) Frame(SchedulerCurrent state)
    {
        long timestamp = time.GetTimestamp();
        if (scene != state.Scene)
        {
            scene = state.Scene;
            total = TimeSpan.Zero;
            intent = -1L;
        }

        TimeSpan timeSpan = playing && state.Playing && !state.Stopped && intent == state.Intent ? time.GetElapsedTime(sample, timestamp) : TimeSpan.Zero;
        if (timeSpan < TimeSpan.Zero)
        {
            timeSpan = TimeSpan.Zero;
        }

        sample = timestamp;
        intent = state.Intent;
        playing = state.Playing && !state.Stopped;
        total += timeSpan;
        return (Step: timeSpan, Total: total);
    }
}
