// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;

namespace BiliCopilot.UI.Tests;

public sealed class VideoTaskSessionTests
{
    private static readonly VideoTaskRoute Route = new(Guid.NewGuid(), "local", "text", "http://localhost/v1", false, 3);
    private static readonly VideoTaskInput Input = new("7", "3", "Episode 3", 60);

    [Fact]
    public async Task ResolvingAModelDoesNotSendAnythingUntilTheDisplayedRouteIsConfirmed()
    {
        var selected = Route;
        var calls = new List<(VideoTaskRoute Route, VideoTaskInput Input, bool Chapters)>();
        var session = new VideoTaskSession(Input, () => true, _ => Task.FromResult<VideoTaskRoute?>(selected),
            (route, input, chapters, _) =>
            {
                calls.Add((route, input, chapters));
                return Task.FromResult(Result("first"));
            }, _ => true);

        await session.ConfirmAsync();
        await session.PrepareAsync();
        Assert.Empty(calls);
        Assert.Same(Route, session.PendingRoute);
        selected = Route with { ModelId = "other" };
        await session.ConfirmAsync();
        await session.ConfirmAsync();
        Assert.Equal((Route, Input, false), Assert.Single(calls));
        Assert.Same(Route, session.Preview?.Route);
    }

    [Fact]
    public async Task MissingModelAndChangingTaskBothLeaveNothingToConfirm()
    {
        VideoTaskRoute? selected = null;
        var calls = 0;
        var session = new VideoTaskSession(Input, () => true, _ => Task.FromResult(selected),
            (_, _, _, _) => Task.FromResult(Result((++calls).ToString())), _ => true);
        await session.PrepareAsync();
        Assert.Equal(VideoTaskPhase.MissingModel, session.Phase);
        await session.ConfirmAsync();
        selected = Route;
        await session.PrepareAsync();
        session.Select(chapters: true);
        await session.ConfirmAsync();
        Assert.Equal(0, calls);
        Assert.Null(session.PendingRoute);
    }

    [Fact]
    public async Task CancelAndRetryIgnoreAServiceThatCompletesTheFirstRequestLast()
    {
        var old = new TaskCompletionSource<VideoTaskResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken oldToken = default;
        var session = Create(token =>
        {
            if (!oldToken.CanBeCanceled)
            {
                oldToken = token;
                return old.Task;
            }

            return Task.FromResult(Result("retry"));
        });
        await session.PrepareAsync();
        var started = session.ConfirmAsync();
        session.Cancel();
        Assert.True(oldToken.IsCancellationRequested);
        Assert.Equal(VideoTaskPhase.Canceled, session.Phase);
        await GenerateAsync(session);
        old.SetResult(Result("late"));
        await started;
        Assert.Equal("retry", session.Preview?.Result.Summary);
    }

    [Fact]
    public async Task ClosingAnEpisodeInvalidatesItsPendingConfirmationAndInFlightRequest()
    {
        var old = new TaskCompletionSource<VideoTaskResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken token = default;
        var episode = Create(t =>
        {
            token = t;
            return old.Task;
        });
        var secondWindow = Create(_ => Task.FromResult(Result("second")));
        await episode.PrepareAsync();
        var running = episode.ConfirmAsync();
        await secondWindow.PrepareAsync();
        episode.Close();
        Assert.True(token.IsCancellationRequested);
        Assert.NotNull(secondWindow.PendingRoute);
        await secondWindow.ConfirmAsync();
        old.SetResult(Result("old episode"));
        await running;
        Assert.Null(episode.Preview);
        Assert.Equal("second", secondWindow.Preview?.Result.Summary);
        await secondWindow.PrepareAsync();
        secondWindow.Close();
        await secondWindow.ConfirmAsync();
        Assert.Null(secondWindow.PendingRoute);
        Assert.Null(secondWindow.Preview);
    }

    [Fact]
    public async Task StaleResolutionCannotPresentConsentAfterEpisodeChange()
    {
        var resolve = new TaskCompletionSource<VideoTaskRoute?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new VideoTaskSession(Input, () => true, _ => resolve.Task,
            (_, _, _, _) => Task.FromResult(Result("stale")), _ => true);
        var loading = session.PrepareAsync();
        session.Close();
        resolve.SetResult(Route);
        await loading;
        Assert.Null(session.PendingRoute);
    }

    [Fact]
    public async Task AWindowThatNoLongerOwnsTheEpisodeCannotSendSeekOrApply()
    {
        var current = true;
        var sends = 0;
        var projections = 0;
        var session = new VideoTaskSession(Input, () => current, _ => Task.FromResult<VideoTaskRoute?>(Route),
            (_, _, _, _) => Task.FromResult(Result((++sends).ToString())), _ => ++projections > 0);
        session.Select(chapters: true);
        await GenerateAsync(session);
        var point = Assert.Single(session.Preview!.Result.Chapters);
        await session.PrepareAsync();
        current = false;
        await session.ConfirmAsync();
        Assert.False(session.CanSeek(point));
        session.Apply();
        Assert.Equal(1, sends);
        Assert.Equal(0, projections);
        Assert.Equal(VideoTaskPhase.Unavailable, session.Phase);
    }

    [Fact]
    public async Task ChaptersStayInPreviewUntilAppliedAndUndoRestoresPreviousThenPlatformList()
    {
        var projected = new List<IReadOnlyList<VideoChapter>?>();
        var index = 0;
        var session = Create(_ => Task.FromResult(Result((++index).ToString())), list =>
        {
            projected.Add(list);
            return true;
        });
        await GenerateAsync(session);
        var summary = session.Preview;
        Assert.False(session.CanApply);
        session.Select(chapters: true);
        await GenerateAsync(session);
        var first = session.Preview!;
        var point = Assert.Single(first.Result.Chapters);
        Assert.True(session.CanSeek(point));
        Assert.False(session.CanSeek(point with { }));
        Assert.Empty(projected);
        session.Apply();
        await GenerateAsync(session);
        var replacement = session.Preview!;
        Assert.False(session.CanSeek(point));
        Assert.Same(first.Result.Chapters, Assert.Single(projected));
        session.Apply();
        Assert.Same(replacement.Result.Chapters, projected[1]);
        session.Undo();
        Assert.Same(first.Result.Chapters, projected[2]);
        session.Discard();
        Assert.Same(first, session.Preview);
        session.Undo();
        Assert.Null(projected[3]);
        Assert.False(session.CanUndo);
        session.Select(chapters: false);
        Assert.Same(summary, session.Preview);
    }

    [Fact]
    public async Task RejectedChapterProjectionKeepsDraftAndDoesNotClaimItWasApplied()
    {
        var session = Create(_ => Task.FromResult(Result("wrong duration")), _ => false);
        session.Select(chapters: true);
        await GenerateAsync(session);
        session.Apply();
        Assert.True(session.CanApply);
        Assert.False(session.CanUndo);
        Assert.Equal(VideoTaskPhase.Unavailable, session.Phase);
    }

    [Fact]
    public async Task AFailedRegenerationKeepsThePriorPreviewAndHidesUnexpectedExceptionDetails()
    {
        var calls = 0;
        var session = Create(_ => ++calls == 1 ? Task.FromResult(Result("previous")) : throw new IOException("secret"));
        await GenerateAsync(session);
        await GenerateAsync(session);
        Assert.Equal(VideoTaskPhase.Failed, session.Phase);
        Assert.Null(session.Error);
        Assert.Equal("previous", session.Preview?.Result.Summary);
    }

    private static VideoTaskSession Create(Func<CancellationToken, Task<VideoTaskResult>> run, Func<IReadOnlyList<VideoChapter>?, bool>? project = null)
        => new(Input, () => true, _ => Task.FromResult<VideoTaskRoute?>(Route),
            (_, _, _, token) => run(token), project ?? (_ => true));

    private static VideoTaskResult Result(string title) => new(title, [new VideoChapter(0, title)]);

    private static async Task GenerateAsync(VideoTaskSession session)
    {
        await session.PrepareAsync();
        await session.ConfirmAsync();
    }
}
