// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Core;

public sealed partial class ChapterSegmentBar
{
    private bool _mouseHover;
    private double _hoverX;
    private int? _thumbnailSecond;
    private TimelineThumbnails? _thumbnails;
    private Func<bool>? _thumbnailSession;
    private CancellationTokenSource? _thumbnailRequest;

    private void RefreshHoverThumbnail()
    {
        if (!_mouseHover || Duration <= 0 || _canvas.ActualWidth <= 0 || ViewModel is null)
        {
            ClearHoverThumbnail();
            return;
        }

        if (_thumbnailSession?.Invoke() != true)
        {
            ResetThumbnailSession();
            _thumbnailSession = ViewModel.CapturePlaybackValidity();
            if (!_thumbnailSession())
            {
                return;
            }
        }

        var target = Math.Clamp(_hoverX / _canvas.ActualWidth, 0, 1) * Duration;
        if (target > Position && !_cachedRanges.Exists(range => target >= range.Start && target <= range.End))
        {
            ClearHoverThumbnail();
            return;
        }

        var second = (int)target;
        if (_thumbnailSecond == second)
        {
            return;
        }

        _hoverPopup.SetFrame(null);
        _thumbnailSecond = second;
        if (_thumbnails is null)
        {
            var source = ViewModel.GetTimelineThumbnailSource();
            if (source is null)
            {
                return;
            }

            _thumbnails = new TimelineThumbnails(source);
        }

        if (_thumbnailRequest is null)
        {
            _thumbnailRequest = new CancellationTokenSource();
            _ = LoadHoverThumbnailAsync(_thumbnails, _thumbnailRequest);
        }
    }

    private async Task LoadHoverThumbnailAsync(TimelineThumbnails thumbnails, CancellationTokenSource request)
    {
        int? attemptedSecond = null;
        var failed = false;
        try
        {
            while (_thumbnailSecond is int second && !request.IsCancellationRequested)
            {
                attemptedSecond = second;
                request.CancelAfter(TimeSpan.FromSeconds(10));
                var image = await thumbnails.GetAsync(second, request.Token);
                request.Token.ThrowIfCancellationRequested();
                if (_thumbnailSession?.Invoke() != true)
                {
                    return;
                }

                if (_thumbnailSecond != second)
                {
                    continue;
                }

                _hoverPopup.SetFrame(image);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            failed = true;
        }
        catch (Exception ex)
        {
            failed = true;
            System.Diagnostics.Debug.WriteLine($"Timeline thumbnail unavailable: {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(request, _thumbnailRequest))
            {
                _thumbnailRequest = null;
                if (failed && _thumbnailSecond != attemptedSecond)
                {
                    _thumbnailSecond = null;
                    RefreshHoverThumbnail();
                }
            }

            request.Dispose();
        }
    }

    private void ClearHoverThumbnail()
    {
        if (_thumbnailSecond is null)
        {
            return;
        }

        var request = _thumbnailRequest;
        _thumbnailRequest = null;
        request?.Cancel();
        _thumbnailSecond = null;
        _hoverPopup.SetFrame(null);
    }

    private void ResetThumbnailSession()
    {
        ClearHoverThumbnail();
        _thumbnails = null;
        _thumbnailSession = null;
        _cachedRanges.Clear();
    }
}
