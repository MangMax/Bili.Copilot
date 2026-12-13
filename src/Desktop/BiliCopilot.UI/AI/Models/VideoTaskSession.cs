// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.AI.Models;

internal enum VideoTaskPhase
{
    Ready,
    Resolving,
    Confirming,
    Generating,
    MissingModel,
    Unavailable,
    Failed,
    Canceled,
}

internal sealed record VideoTaskDraft(VideoTaskRoute Route, VideoTaskResult Result);

/// <summary>One player's current episode. All transitions run on the owning UI thread.</summary>
internal sealed class VideoTaskSession(
    VideoTaskInput input,
    Func<bool> isCurrent,
    Func<CancellationToken, Task<VideoTaskRoute?>> resolve,
    Func<VideoTaskRoute, VideoTaskInput, bool, CancellationToken, Task<VideoTaskResult>> run,
    Func<IReadOnlyList<VideoChapter>?, bool> project)
{
    private readonly Stack<VideoTaskDraft> _applied = [];
    private VideoTaskDraft? _summary;
    private VideoTaskDraft? _draft;
    private Action? _cancel;
    private bool _closed;

    public event EventHandler? Changed;

    public VideoTaskInput Input { get; } = input;

    public VideoTaskPhase Phase { get; private set; }

    public bool IsBusy => Phase is VideoTaskPhase.Resolving or VideoTaskPhase.Generating;

    public bool Chapters { get; private set; }

    public bool CanApply => Chapters && _draft is not null;

    public bool CanUndo => Chapters && _applied.Count > 0;

    public bool CanDiscard => Chapters ? _draft is not null : _summary is not null;

    public VideoTaskDraft? Preview => Chapters ? _draft ?? _applied.FirstOrDefault() : _summary;

    public VideoTaskRoute? PendingRoute { get; private set; }

    public string? Error { get; private set; }

    public void Select(bool chapters)
    {
        if (!_closed && !IsBusy && Chapters != chapters)
        {
            Chapters = chapters;
            Cancel();
        }
    }

    public Task PrepareAsync()
        => _closed || IsBusy || PendingRoute is not null ? Task.CompletedTask : ExecuteAsync(null);

    public Task ConfirmAsync()
        => !_closed && !IsBusy && PendingRoute is { } route ? ExecuteAsync(route) : Task.CompletedTask;

    public void Cancel()
    {
        var cancel = _cancel;
        _cancel = null;
        PendingRoute = null;
        Error = null;
        Phase = Phase == VideoTaskPhase.Generating ? VideoTaskPhase.Canceled : VideoTaskPhase.Ready;
        cancel?.Invoke();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Close()
    {
        _closed = true;
        _summary = _draft = null;
        _applied.Clear();
        Cancel();
    }

    public bool CanSeek(VideoChapter item)
        => !_closed && isCurrent() && Preview?.Result.Chapters.Any(row => ReferenceEquals(item, row)) == true;

    public void Discard()
    {
        if (_closed || IsBusy || !CanDiscard)
        {
            return;
        }

        if (Chapters)
        {
            _draft = null;
        }
        else
        {
            _summary = null;
        }

        Cancel();
    }

    public void Apply()
    {
        if (!_closed && !IsBusy && CanApply && _draft is { } draft && isCurrent())
        {
            if (project(draft.Result.Chapters))
            {
                _applied.Push(draft);
                _draft = null;
                Cancel();
            }
            else
            {
                Phase = VideoTaskPhase.Unavailable;
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    public void Undo()
    {
        if (!_closed && !IsBusy && CanUndo && isCurrent())
        {
            // Undoing a replacement restores the preceding local version. Null restores the platform list.
            if (project(_applied.ElementAtOrDefault(1)?.Result.Chapters))
            {
                var previous = _applied.Pop();
                _draft ??= previous;
                Cancel();
            }
        }
    }

    private async Task ExecuteAsync(VideoTaskRoute? confirmed)
    {
        if (!isCurrent())
        {
            PendingRoute = null;
            Phase = VideoTaskPhase.Unavailable;
            Changed?.Invoke(this, EventArgs.Empty);
            return;
        }

        using var operation = new CancellationTokenSource();
        _cancel = operation.Cancel;
        PendingRoute = null;
        Error = null;
        Phase = confirmed is null ? VideoTaskPhase.Resolving : VideoTaskPhase.Generating;
        Changed?.Invoke(this, EventArgs.Empty);
        try
        {
            if (confirmed is null)
            {
                var route = await resolve(operation.Token);
                if (!operation.IsCancellationRequested && isCurrent())
                {
                    PendingRoute = route;
                    Phase = route is null ? VideoTaskPhase.MissingModel : VideoTaskPhase.Confirming;
                }
            }
            else
            {
                var result = await run(confirmed, Input, Chapters, operation.Token);
                if (!operation.IsCancellationRequested && isCurrent())
                {
                    var draft = new VideoTaskDraft(confirmed, result);
                    if (Chapters)
                    {
                        _draft = draft;
                    }
                    else
                    {
                        _summary = draft;
                    }

                    Phase = VideoTaskPhase.Ready;
                }
            }
        }
        catch (Exception ex)
        {
            if (!operation.IsCancellationRequested)
            {
                Phase = VideoTaskPhase.Failed;
                Error = (ex as InvalidOperationException)?.Message;
            }
        }
        finally
        {
            // A canceled request can finish after a retry or even after the same video was reopened.
            if (!operation.IsCancellationRequested)
            {
                _cancel = null;
                if (IsBusy)
                {
                    Phase = VideoTaskPhase.Unavailable;
                }

                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
    }
}
