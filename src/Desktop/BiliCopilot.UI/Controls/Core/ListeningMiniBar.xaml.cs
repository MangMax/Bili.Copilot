// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace BiliCopilot.UI.Controls.Core;

/// <summary>主窗口的听视频播放条，所有操作均指向当前账号已有的播放会话。</summary>
public sealed partial class ListeningMiniBar : PlayerControlBase
{
    private uint? _seekingPointer;
    private ListeningSession? _session;
    private ListeningTrack? _track;
    private string? _songQuery;

    public ListeningMiniBar()
    {
        InitializeComponent();
        Loaded += (_, _) => FollowSession(ViewModel);
        Unloaded += (_, _) =>
        {
            if (!IsLoaded)
            {
                FollowSession(null);
            }
        };
        Timeline.AddHandler(PointerPressedEvent, new PointerEventHandler(OnSeekPressed), true);
        Timeline.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnSeekReleased), true);
        Timeline.AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnSeekCanceled), true);
        Timeline.AddHandler(PointerCanceledEvent, new PointerEventHandler(OnSeekCanceled), true);
        Timeline.AddHandler(KeyUpEvent, new KeyEventHandler(OnSeekKeyUp), true);
    }

    public event RoutedEventHandler? ExpandRequested;

    /// <inheritdoc/>
    protected override void OnViewModelChanged(PlayerViewModel? oldValue, PlayerViewModel? newValue)
    {
        _seekingPointer = null;
        PlaybackMode.Flyout?.Hide();
        Volume.Flyout?.Hide();
        if (IsLoaded)
        {
            FollowSession(newValue);
        }
    }

    private void FollowSession(PlayerViewModel? player)
    {
        _session?.Changed -= OnSessionChanged;
        _session = player is null ? null : ListeningSession.For(player);
        _session?.Changed += OnSessionChanged;
        OnSessionChanged(this, EventArgs.Empty);
    }

    private void OnSessionChanged(object? sender, EventArgs args)
    {
        if (!ReferenceEquals(_track, _session?.Track) || _songQuery != _session?.SongQuery)
        {
            _track = _session?.Track;
            _songQuery = _session?.SongQuery;
            if (IsLoaded)
            {
                Bindings.Update();
            }
        }
    }

    private string? TrackTitle(string? title, string? partTitle)
        => _track?.Title ?? _songQuery ?? ListeningNowPlaying.TrackLabel(title, partTitle);

    private string? Artist(string? author) => string.IsNullOrWhiteSpace(_track?.Artist) ? author : _track.Artist;

    private void OnBarSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var width = e.NewSize.Width;
        VisualStateManager.GoToState(this, width < 760 ? "Narrow" : "Wide", false);
        FloatButton.Visibility = width < 420 ? Visibility.Collapsed : Visibility.Visible;
        Volume.Visibility = width < 328 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string TimeLabel(double position, double duration, int partDuration)
        => $"{ListeningNowPlaying.FormatTime(position)} / {ListeningNowPlaying.FormatDuration(duration, partDuration)}";

    private double PreviewPosition(double position) => _seekingPointer.HasValue ? Timeline.Value : position;

    private void OnSeekPressed(object sender, PointerRoutedEventArgs args)
        => _seekingPointer = args.Pointer.PointerId;

    private void OnSeekReleased(object sender, PointerRoutedEventArgs args)
    {
        if (_seekingPointer == args.Pointer.PointerId)
        {
            _seekingPointer = null;
            Seek();
        }
    }

    private void OnSeekCanceled(object sender, PointerRoutedEventArgs args)
    {
        // Slider 可能先释放捕获，随后才发送 PointerReleased，等它提交进度后再决定是否撤销预览。
        var pointer = args.Pointer.PointerId;
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_seekingPointer == pointer)
            {
                _seekingPointer = null;
                Timeline.Value = ViewModel?.Player?.Position ?? 0;
            }
        });
    }

    private void OnSeekKeyUp(object sender, KeyRoutedEventArgs args)
    {
        if (args.Key is VirtualKey.Left or VirtualKey.Right or VirtualKey.Up or VirtualKey.Down
            or VirtualKey.Home or VirtualKey.End or VirtualKey.PageDown or VirtualKey.PageUp)
        {
            Seek();
        }
    }

    private void Seek()
    {
        if (ViewModel?.Player is { IsPlaybackInitialized: true } player && Math.Abs(player.Position - Timeline.Value) >= 0.5)
        {
            ViewModel.SeekToTimestampCommand.Execute(Timeline.Value);
        }
    }

    private async void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (sender is Slider { IsLoaded: true } && ViewModel?.Player is { IsPlaybackInitialized: true } player
            && Math.Abs(player.Volume - args.NewValue) >= 1)
        {
            await ViewModel.ChangeVolumeAsync(args.NewValue);
        }
    }

    private void OnModeOpening(object sender, object args)
    {
        if (sender is MenuFlyout menu && ViewModel is { } player)
        {
            for (var i = 0; i < menu.Items.Count; i++)
            {
                ((RadioMenuFlyoutItem)menu.Items[i]).IsChecked = i == player.PlaylistModeIndex;
            }
        }
    }

    private void OnModeClick(object sender, RoutedEventArgs args)
    {
        if (sender is RadioMenuFlyoutItem item && PlaybackMode.Flyout is MenuFlyout menu
            && ViewModel is { CanSelectListeningMode: true } player)
        {
            var index = menu.Items.IndexOf(item);
            if (index >= 0)
            {
                player.PlaylistModeIndex = index;
            }
        }
    }

    private void OnExpandClick(object sender, RoutedEventArgs args) => ExpandRequested?.Invoke(this, args);

    private void OnLyricsClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { IsAudioOnly: true } player)
        {
            player.IsListeningQueueOpen = false;
            ListeningSession.For(player).Mode = ListeningMode.Lyrics;
            OnExpandClick(sender, args);
        }
    }

    private void OnQueueClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { IsAudioOnly: true } player)
        {
            player.IsListeningQueueOpen = true;
            OnExpandClick(sender, args);
        }
    }

    private async void OnFloatClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { IsAudioOnly: true } player)
        {
            await ListeningSession.ShowFloatingAsync(player);
        }
    }

    private void OnStopClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { IsAudioOnly: true } player)
        {
            player.Get<AppViewModel>().EndListening(player);
        }
    }
}
