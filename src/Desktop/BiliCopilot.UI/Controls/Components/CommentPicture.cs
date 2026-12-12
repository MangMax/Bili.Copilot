// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls.Comment;
using BiliCopilot.UI.Extensions;
using BiliCopilot.UI.Toolkits;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Richasy.BiliKernel.Models.Appearance;
using Windows.Media.Core;
using Windows.Media.Playback;

namespace BiliCopilot.UI.Controls.Components;

/// <summary>Plays the original over the cached comment thumbnail while it is visible.</summary>
public sealed partial class CommentPicture : Grid
{
    private readonly Microsoft.UI.Dispatching.DispatcherQueue _dispatcher;
    private FrameworkElement? _thumbnail;
    private Uri? _cover;
    private bool _gallery;
    private DispatcherTimer? _openTimeout;
    private Rect _viewport;
    private CommentPictureKind _kind;
    private BitmapImage? _bitmap;
    private CancellationTokenSource? _gifLoad;
    private MediaPlayer? _player;
    private MediaSource? _source;
    private FrameworkElement? _overlay;
    private bool _failed;
    private UIElement? _commentHost;
    private long _visibilityToken;

    public CommentPicture() => _dispatcher = DispatcherQueue;

    internal BiliImage? Picture { get; private set; }

    internal void SetPicture(BiliImage? picture, bool gallery = false)
    {
        if (ReferenceEquals(Picture, picture) && _cover == picture?.Uri && _gallery == gallery)
        {
            UpdatePlayback();
            return;
        }

        DetachCommentHost();
        StopPlayback();
        if (_thumbnail is not null)
        {
            _thumbnail.Loaded -= OnThumbnailLoaded;
            _thumbnail.Unloaded -= OnThumbnailUnloaded;
            _thumbnail.EffectiveViewportChanged -= OnViewportChanged;
            Children.Remove(_thumbnail);
            _thumbnail = null;
        }

        _viewport = default;
        _failed = false;
        _gallery = gallery;
        _cover = picture?.Uri;
        Picture = picture;
        if (picture is null)
        {
            return;
        }

        // Give each assignment its own cached cover and initial viewport notification.
        // A late draw from the previous request can only reach the detached cover.
        _kind = CommentPictureMedia.Classify(picture.SourceUri);
        // A GIF without a separate cover must not trigger two downloads for the same URL.
        var cover = _kind == CommentPictureKind.Gif && picture.Uri == picture.SourceUri
            ? null
            : CommentPictureMedia.BitmapUri(picture.Uri);
        _thumbnail = gallery && _kind == CommentPictureKind.Video
            ? CreatePoster(cover)
            : new BasicCoverImage { DecodeWidth = 200, Source = cover };
        if (_kind != CommentPictureKind.Still)
        {
            _thumbnail.Loaded += OnThumbnailLoaded;
            _thumbnail.Unloaded += OnThumbnailUnloaded;
            _thumbnail.EffectiveViewportChanged += OnViewportChanged;
        }

        Children.Add(_thumbnail);
    }

    private static Grid CreatePoster(Uri? cover)
    {
        var poster = new Grid();
        poster.Children.Add(new SymbolIcon(Symbol.Video));
        if (cover is { Scheme: "http" or "https" } uri)
        {
            poster.Children.Add(new Image { Source = new BitmapImage(uri), Stretch = Stretch.Uniform });
        }

        return poster;
    }

    private void OnThumbnailLoaded(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _thumbnail))
        {
            // A hidden main list keeps its scroll offset and may not receive a new viewport.
            for (var parent = VisualTreeHelper.GetParent(this); !_gallery && _commentHost is null && parent is not null;
                parent = VisualTreeHelper.GetParent(parent))
            {
                _commentHost = parent switch
                {
                    CommentDetailPanel detail => detail,
                    CommentMainPanel main => main.MainListHost,
                    _ => null,
                };
                if (_commentHost is not null)
                {
                    _visibilityToken = _commentHost.RegisterPropertyChangedCallback(VisibilityProperty, OnHostVisibilityChanged);
                }
            }

            UpdatePlayback();
        }
    }

    private void OnThumbnailUnloaded(object sender, RoutedEventArgs args)
    {
        // A remount at the same position need not raise EffectiveViewportChanged again.
        if (ReferenceEquals(sender, _thumbnail))
        {
            DetachCommentHost();
            StopPlayback();
        }
    }

    private void OnHostVisibilityChanged(DependencyObject sender, DependencyProperty property)
        => UpdatePlayback();

    private void DetachCommentHost()
    {
        _commentHost?.UnregisterPropertyChangedCallback(VisibilityProperty, _visibilityToken);
        _commentHost = null;
    }

    private void OnViewportChanged(FrameworkElement sender, EffectiveViewportChangedEventArgs args)
    {
        if (ReferenceEquals(sender, _thumbnail))
        {
            _viewport = args.EffectiveViewport;
            UpdatePlayback();
        }
    }

    private void UpdatePlayback()
    {
        if (_kind == CommentPictureKind.Still || Picture is null || _failed)
        {
            return;
        }

        if (_commentHost?.Visibility == Visibility.Collapsed || _thumbnail is not { IsLoaded: true } ||
            !CommentPictureMedia.Intersects(_viewport.Left, _viewport.Top, _viewport.Right, _viewport.Bottom, ActualWidth, ActualHeight))
        {
            StopPlayback();
            return;
        }

        if (_overlay is not null)
        {
            return;
        }

        var uri = Picture.SourceUri;
        try
        {
            switch (_kind)
            {
                case CommentPictureKind.Gif:
                    var image = new Image { Stretch = _gallery ? Stretch.Uniform : Stretch.UniformToFill, IsHitTestVisible = false };
                    _overlay = image;
                    _bitmap = new BitmapImage { AutoPlay = true };
                    _bitmap.ImageOpened += OnImageOpened;
                    _bitmap.ImageFailed += OnImageFailed;
                    image.Source = _bitmap;
                    Children.Add(image);
                    _gifLoad = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                    _ = LoadGifAsync(_bitmap, uri, _gifLoad.Token);
                    break;
                case CommentPictureKind.Video:
                    var video = new MediaPlayerElement { Stretch = _gallery ? Stretch.Uniform : Stretch.UniformToFill, IsHitTestVisible = false, Opacity = 0 };
                    _overlay = video;
                    _player = new MediaPlayer { IsMuted = true, IsLoopingEnabled = true };
                    _player.CommandManager.IsEnabled = false;
                    _player.MediaFailed += OnMediaFailed;
                    _player.MediaOpened += OnMediaOpened;
                    video.SetMediaPlayer(_player);
                    Children.Add(video);
                    _source = MediaSource.CreateFromUri(uri);
                    _player.Source = _source;
                    if (_gallery)
                    {
                        _openTimeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
                        _openTimeout.Tick += OnOpenTimeout;
                        _openTimeout.Start();
                    }

                    _player.Play();
                    break;
            }
        }
        catch (Exception)
        {
            FallBack();
        }
    }

    private void OnImageOpened(object sender, RoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _bitmap) && (_gallery || _bitmap is { IsAnimatedBitmap: true }))
        {
            // Avoid showing the JPEG through transparent GIF frames.
            _thumbnail!.Opacity = 0;
        }
    }

    private async Task LoadGifAsync(BitmapImage bitmap, Uri uri, CancellationToken token)
    {
        const int maxBytes = 16 * 1024 * 1024;
        try
        {
            var cache = (BasicCoverImage)_thumbnail!;
            var key = uri.ToString();
            var path = await cache.GetCacheFilePathAsync(key);
            token.ThrowIfCancellationRequested();
            byte[] bytes;
            if (path is not null)
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, useAsync: true);
                if (file.Length > maxBytes)
                {
                    if (_gallery)
                    {
                        // Keep native preview for originals too large for a playback copy.
                        bitmap.UriSource = new Uri(path);
                        return;
                    }

                    throw new InvalidDataException();
                }

                bytes = new byte[(int)file.Length];
                await file.ReadExactlyAsync(bytes, token);
            }
            else
            {
                using var response = await InternalHttpExtensions.ImageClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, token);
                response.EnsureSuccessStatusCode();
                await response.Content.LoadIntoBufferAsync(maxBytes, token);
                bytes = await response.Content.ReadAsByteArrayAsync(token);
                await cache.WriteCacheAsync(key, bytes);
            }

            token.ThrowIfCancellationRequested();
            // BitmapImage can report IsPlaying even after a finite GIF has stopped.
            // Patch only our private buffer after the untouched original is cached.
            CommentPictureMedia.LoopGif(bytes);
            using var stream = new MemoryStream(bytes).AsRandomAccessStream();
            await bitmap.SetSourceAsync(stream).AsTask(token);
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded
            && _gallery && ReferenceEquals(bitmap, _bitmap))
        {
            bitmap.UriSource = uri;
        }
        catch (Exception)
        {
            if (ReferenceEquals(bitmap, _bitmap))
            {
                FallBack();
            }
        }
    }

    private void OnImageFailed(object sender, ExceptionRoutedEventArgs args)
    {
        if (ReferenceEquals(sender, _bitmap))
        {
            FallBack();
        }
    }

    private void OnMediaOpened(MediaPlayer sender, object args)
        => _dispatcher.TryEnqueue(() =>
        {
            if (ReferenceEquals(sender, _player) && _overlay is not null)
            {
                CancelOpenTimeout();
                if (_gallery)
                {
                    _thumbnail!.Opacity = 0;
                }

                _overlay.Opacity = 1;
            }
        });

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
        => _dispatcher.TryEnqueue(() =>
        {
            if (ReferenceEquals(sender, _player))
            {
                FallBack();
            }
        });

    private void OnOpenTimeout(object? sender, object args)
    {
        if (ReferenceEquals(sender, _openTimeout))
        {
            FallBack();
        }
    }

    private void CancelOpenTimeout()
    {
        if (_openTimeout is { } timer)
        {
            timer.Stop();
            timer.Tick -= OnOpenTimeout;
            _openTimeout = null;
        }
    }

    private void FallBack()
    {
        _failed = true;
        StopPlayback();
    }

    private void StopPlayback()
    {
        if (_bitmap is { } bitmap)
        {
            _bitmap = null;
            _gifLoad?.Cancel();
            _gifLoad?.Dispose();
            _gifLoad = null;
            bitmap.ImageOpened -= OnImageOpened;
            bitmap.ImageFailed -= OnImageFailed;
            bitmap.Stop();
            bitmap.UriSource = null;
            _thumbnail!.Opacity = 1;
        }

        if (_player is { } player)
        {
            CancelOpenTimeout();
            _thumbnail!.Opacity = 1;
            _player = null;
            player.MediaFailed -= OnMediaFailed;
            player.MediaOpened -= OnMediaOpened;
            (_overlay as MediaPlayerElement)?.SetMediaPlayer(null);
            player.Dispose();
            _source?.Dispose();
            _source = null;
        }

        if (_overlay is not null)
        {
            Children.Remove(_overlay);
            _overlay = null;
        }
    }
}
