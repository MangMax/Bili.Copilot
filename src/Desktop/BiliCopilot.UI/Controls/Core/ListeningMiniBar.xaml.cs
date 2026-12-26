// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;

namespace BiliCopilot.UI.Controls.Core;

/// <summary>主窗口的听视频播放条，所有操作均指向当前账号已有的播放会话。</summary>
public sealed partial class ListeningMiniBar : ListeningTransportBase
{
    private ListeningPreferences Pref { get; } = ListeningPreferences.Current;
    private ListeningSession? _session;
    private ListeningTrack? _track;
    private string? _songQuery;

    public ListeningMiniBar()
    {
        InitializeComponent();
        BindPlaybackMode(PlaybackMode);
        Loaded += (_, _) => FollowSession(ViewModel);
        Unloaded += (_, _) =>
        {
            if (!IsLoaded)
            {
                FollowSession(null);
            }
        };
    }

    public event RoutedEventHandler? ExpandRequested;

    /// <inheritdoc/>
    protected override void OnViewModelChanged(PlayerViewModel? oldValue, PlayerViewModel? newValue)
    {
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
        Timeline.Program = _session?.Program;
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
        ModeLabel.Visibility = width >= 960 ? Visibility.Visible : Visibility.Collapsed;
        FloatButton.Visibility = width < 420 ? Visibility.Collapsed : Visibility.Visible;
        Volume.Visibility = width < 328 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string TimeLabel(double position, double duration, int partDuration)
        => $"{ListeningNowPlaying.FormatTime(position)} / {ListeningNowPlaying.FormatDuration(duration, partDuration)}";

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
