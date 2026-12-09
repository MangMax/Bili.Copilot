// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls.Danmaku;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Richasy.MpvKernel.Core;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// mpv/libass embedded danmaku hosting: renderer registry, media-transition draining,
/// client observation and window visibility state for the ASS subtitle pipeline.
/// </summary>
public sealed partial class PlayerViewModel
{
    private readonly List<IMpvDanmakuRenderer> _mpvDanmakuRenderers = [];
    private MpvClient? _mpvDanmakuClient;
    private AppWindow? _mpvDanmakuObservedWindow;
    private bool _mpvDanmakuMediaChanging;
    private long _mpvDanmakuTransitionVersion;
    private long _mpvDanmakuClientVersion;

    /// <summary>
    /// Raised on the UI queue when the media transition drain is complete and a file
    /// is loaded again; panels may recreate their ASS renderers at this point.
    /// </summary>
    internal event EventHandler? MpvDanmakuHostReady;

    /// <summary>
    /// Raised on the UI queue when window visibility, danmaku enablement or the player
    /// instance changes; consumers re-evaluate visibility and playback state.
    /// </summary>
    internal event EventHandler? MpvDanmakuHostStateChanged;

    /// <summary>
    /// Gets the identity of the mpv client generation; renderers created for an older
    /// generation must be recreated after a playback core rebuild.
    /// </summary>
    internal long MpvDanmakuClientVersion => _mpvDanmakuClientVersion;

    /// <summary>
    /// Gets a value indicating whether the player window is visible and not minimized.
    /// ASS danmaku builds and visibility are gated on this so hidden playback costs nothing.
    /// </summary>
    internal bool MpvDanmakuWindowVisible
    {
        get
        {
            var window = Window?.GetWindow();
            return window is null || (window.IsVisible
                && window.Presenter is not OverlappedPresenter { State: OverlappedPresenterState.Minimized });
        }
    }

    /// <summary>
    /// Gets the mpv playback position in seconds for realtime danmaku placement;
    /// falls back to the danmaku view model position while the player is unset.
    /// </summary>
    internal double MpvDanmakuPosition => Player is { } player ? player.Position : Danmaku.Position;

    /// <summary>
    /// Creates and registers an ASS subtitle renderer for the current client, or
    /// <see langword="null"/> while no client exists, playback is closing, or a media
    /// transition drain is in progress (the renderer would otherwise bind the old file).
    /// </summary>
    internal IMpvDanmakuRenderer? CreateMpvDanmakuRenderer()
    {
        if (Session.IsClosing || Session.IsReleased || Client is not { } client || client.IsDisposed)
        {
            return null;
        }

        ObserveMpvDanmakuClient(client);
        if (_mpvDanmakuMediaChanging)
        {
            return null;
        }

        _mpvDanmakuRenderers.RemoveAll(renderer => renderer.IsDisposed);
        var renderer = new MpvAssDanmakuRenderer(client, Player?.IsPlaybackInitialized == true && !IsConnecting,
            this.Get<ILogger<MpvAssDanmakuRenderer>>());
        _mpvDanmakuRenderers.Add(renderer);
        return renderer;
    }

    private async Task SuspendMpvDanmakuAsync()
    {
        _mpvDanmakuMediaChanging = true;
        Interlocked.Increment(ref _mpvDanmakuTransitionVersion);
        if (Client is { } client)
        {
            ObserveMpvDanmakuClient(client, allowLoadedBinding: false);
        }

        foreach (var renderer in _mpvDanmakuRenderers.ToArray())
        {
            await renderer.SuspendAsync().ConfigureAwait(true);
        }
    }

    private async Task DisposeMpvDanmakuAsync()
    {
        if (_mpvDanmakuClient is not null)
        {
            _mpvDanmakuClient.ReachFileLoaded -= OnMpvDanmakuFileLoaded;
        }

        _mpvDanmakuClient = null;
        if (_mpvDanmakuObservedWindow is not null)
        {
            _mpvDanmakuObservedWindow.Changed -= OnMpvDanmakuWindowChanged;
            _mpvDanmakuObservedWindow = null;
        }

        foreach (var renderer in _mpvDanmakuRenderers.ToArray())
        {
            await renderer.DisposeAsync();
        }

        _mpvDanmakuRenderers.Clear();
    }

    private void ObserveMpvDanmakuClient(MpvClient client, bool allowLoadedBinding = true)
    {
        if (!ReferenceEquals(client, _mpvDanmakuClient))
        {
            if (_mpvDanmakuClient is not null)
            {
                _mpvDanmakuClient.ReachFileLoaded -= OnMpvDanmakuFileLoaded;
            }

            _mpvDanmakuClient = client;
            Interlocked.Increment(ref _mpvDanmakuClientVersion);
            client.ReachFileLoaded += OnMpvDanmakuFileLoaded;
        }

        ObserveMpvDanmakuWindow();
        // The first panel may be materialized after a newly created client's file-loaded event.
        if (allowLoadedBinding && !IsConnecting && Player?.IsPlaybackInitialized == true)
        {
            _mpvDanmakuMediaChanging = false;
        }
    }

    private void ObserveMpvDanmakuWindow()
    {
        var window = Window?.GetWindow();
        if (window is null || ReferenceEquals(window, _mpvDanmakuObservedWindow))
        {
            return;
        }

        if (_mpvDanmakuObservedWindow is not null)
        {
            _mpvDanmakuObservedWindow.Changed -= OnMpvDanmakuWindowChanged;
        }

        _mpvDanmakuObservedWindow = window;
        window.Changed += OnMpvDanmakuWindowChanged;
    }

    private void OnMpvDanmakuWindowChanged(AppWindow sender, AppWindowChangedEventArgs args)
    {
        if (!args.DidPresenterChange && !args.DidVisibilityChange)
        {
            return;
        }

        queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (Session.IsClosing || Session.IsReleased)
            {
                return;
            }

            MpvDanmakuHostStateChanged?.Invoke(this, EventArgs.Empty);
        });
    }

    private void OnMpvDanmakuFileLoaded(object? sender, EventArgs args)
    {
        var version = Volatile.Read(ref _mpvDanmakuTransitionVersion);
        queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (Session.IsClosing || Session.IsReleased || version != _mpvDanmakuTransitionVersion
                || !ReferenceEquals(sender, _mpvDanmakuClient))
            {
                return;
            }

            _mpvDanmakuMediaChanging = false;
            MpvDanmakuHostReady?.Invoke(this, EventArgs.Empty);
        });
    }

    private void RaiseMpvDanmakuHostStateChanged()
    {
        queue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (!Session.IsClosing && !Session.IsReleased)
            {
                MpvDanmakuHostStateChanged?.Invoke(this, EventArgs.Empty);
            }
        });
    }

    partial void OnPlayerChanged(Richasy.MpvKernel.Player.MpvPlayer value)
        => RaiseMpvDanmakuHostStateChanged();

    partial void OnIsDanmakuEnabledChanged(bool value)
        => RaiseMpvDanmakuHostStateChanged();
}