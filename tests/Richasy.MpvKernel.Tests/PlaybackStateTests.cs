// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.MpvKernel.Core;

namespace Richasy.MpvKernel.Tests;

public sealed class PlaybackStateTests
{
    [Fact]
    public void ResumingAfterASeekInvalidatesEarlierStateReads()
    {
        var state = new MpvAudioResumeRecovery();
        var paused = state.BeginStateRead();
        state.SeekStarted();
        var seeking = state.BeginStateRead();
        state.PlaybackRestarted();
        var playing = state.BeginStateRead();

        Assert.Equal(playing, state.PresentationVersion);
        Assert.NotEqual(seeking, state.PresentationVersion);
        Assert.NotEqual(paused, state.PresentationVersion);
    }

    [Fact]
    public void MediaChangeDiscardsTheLastQueuedStateEvenWithoutAudioRecovery()
    {
        var state = new MpvAudioResumeRecovery();
        var previous = state.BeginStateRead();
        state.ResetMedia();

        Assert.NotEqual(previous, state.PresentationVersion);
    }

    [Fact]
    public void ReadingStateDoesNotCancelAPendingAudioResume()
    {
        var state = new MpvAudioResumeRecovery { Enabled = true };
        var paused = state.BeginStateRead();
        var intent = state.RequestResume(waitingForSource: true);
        Assert.NotEqual(paused, state.PresentationVersion);
        var buffering = state.BeginStateRead();

        Assert.True(state.IsResumeBuffering);
        Assert.Equal(intent, state.Intent);
        state.Cancel();
        Assert.False(state.IsResumeBuffering);
        Assert.NotEqual(buffering, state.PresentationVersion);
    }
}
