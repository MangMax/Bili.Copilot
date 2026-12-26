// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls.Core;
using BiliCopilot.UI.Toolkits;
using Richasy.MpvKernel.Core.Enums;
using Windows.Media;
using Windows.Storage.Streams;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class PlayerViewModel
{
    private ListeningSession? _systemListeningSession;
    private ListeningMedia? _systemSong;
    private double _publishedPosition;

    private void InitializeSystemMediaControls()
    {
        if (_smtc is not null)
        {
            return;
        }

        _nativeMp = new Windows.Media.Playback.MediaPlayer();
        _nativeMp.CommandManager.IsEnabled = false; // 禁用原生播放器的命令管理器.
        _smtc = _nativeMp.SystemMediaTransportControls;
        _smtc.IsEnabled = true; // 启用系统媒体控制.
        _smtc.IsPlayEnabled = true;
        _smtc.IsPauseEnabled = true;
        _smtc.ButtonPressed += OnSmtcButtonPressed;
    }

    private void DetachListeningMedia()
    {
        if (_systemListeningSession is not null)
        {
            ListeningPreferences.Current.PropertyChanged -= OnSystemSongPreferenceChanged;
            _systemListeningSession.Changed -= OnListeningMediaChanged;
            _systemListeningSession = null;
            _smtc!.PlaybackPositionChangeRequested -= OnSystemSeekRequested;
            _systemSong = null;
        }
    }

    private void ReleaseSystemMediaControls()
    {
        DetachListeningMedia();
        _smtc?.ButtonPressed -= OnSmtcButtonPressed;
        _smtc = null;

        _nativeMp?.Dispose();
        _nativeMp = null;
    }

    private ListeningMedia CurrentSong(ListeningSession session)
    {
        var duration = Player?.Duration > 0 ? Player.Duration : ListeningPartDuration;
        return ListeningPreferences.Current.SystemSong
            ? ListeningMedia.Create(session.Track, session.Segment, session.SongQuery, ListeningPartTitle,
                _mediaMetadata?.Title, ListeningAuthor, duration)
            : new ListeningMedia(_mediaMetadata?.Title ?? string.Empty, ListeningAuthor ?? string.Empty, string.Empty, 0, Math.Max(0, duration));
    }

    private void OnSystemSongPreferenceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is "" or nameof(ListeningPreferences.SystemSong))
        {
            queue.TryEnqueue(() => OnListeningMediaChanged(this, EventArgs.Empty));
        }
    }

    private void OnListeningMediaChanged(object? sender, EventArgs args)
    {
        if (IsAudioOnly && _systemListeningSession is { } session && CurrentSong(session) != _systemSong)
        {
            UpdateSystemMediaMetadata();
        }
    }

    private void UpdateSystemPlaybackStatus()
    {
        _smtc?.PlaybackStatus = _listeningStartTimer is not null ? MediaPlaybackStatus.Changing
            : Player?.PlaybackState switch
            {
                MpvPlayerState.Playing => MediaPlaybackStatus.Playing,
                MpvPlayerState.Paused => MediaPlaybackStatus.Paused,
                MpvPlayerState.Buffering or MpvPlayerState.Seeking => MediaPlaybackStatus.Changing,
                _ => MediaPlaybackStatus.Stopped,
            };
        UpdateListeningTimeline(force: true);
    }

    private void UpdateListeningTimeline(bool force = false)
    {
        if (_smtc is null || _systemSong is not { } song || Player is not { } player)
        {
            return;
        }

        var position = song.Position(player.Position);
        if (!force && (position == _publishedPosition || (position > _publishedPosition
            && position - _publishedPosition < 1 && (_listeningStartTimer is not null || player.PlaybackState == MpvPlayerState.Playing))))
        {
            return;
        }

        _publishedPosition = position;
        var duration = TimeSpan.FromSeconds(song.Duration);
        if (force)
        {
            _smtc.PlaybackRate = player.PlaybackRate > 0 ? player.PlaybackRate : 1;
        }

        _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
        {
            Position = TimeSpan.FromSeconds(position),
            EndTime = duration,
            MaxSeekTime = duration,
        });
    }

    private void OnSystemSeekRequested(SystemMediaTransportControls sender, PlaybackPositionChangeRequestedEventArgs args)
    {
        var isCurrent = CapturePlaybackValidity();
        var song = _systemSong;
        var seconds = args.RequestedPlaybackPosition.TotalSeconds;
        queue.TryEnqueue(() =>
        {
            if (isCurrent() && IsAudioOnly && IsSeekAvailable && song is { Duration: > 0 }
                && ReferenceEquals(song, _systemSong) && Player is { IsPlaybackInitialized: true })
            {
                SeekToTimestampCommand.Execute(song.Seek(seconds));
            }
        });
    }

    private void UpdateSystemMediaMetadata()
    {
        if (_smtc is null || _mediaMetadata is not { } e)
        {
            return;
        }

        var updater = _smtc.DisplayUpdater;
        if (IsAudioOnly)
        {
            if (_systemListeningSession is null)
            {
                _systemListeningSession = ListeningSession.For(this);
                _systemListeningSession.Changed += OnListeningMediaChanged;
                ListeningPreferences.Current.PropertyChanged += OnSystemSongPreferenceChanged;
                _smtc.PlaybackPositionChangeRequested += OnSystemSeekRequested;
            }

            _systemSong = CurrentSong(_systemListeningSession);
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = _systemSong.Title;
            updater.MusicProperties.Artist = _systemSong.Artist;
            updater.MusicProperties.AlbumTitle = _systemSong.Album;
        }
        else
        {
            if (_systemListeningSession is not null)
            {
                DetachListeningMedia();
                _smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties());
                _smtc.PlaybackRate = 1;
            }

            updater.Type = MediaPlaybackType.Video;
            updater.VideoProperties.Title = e.Title;
            updater.VideoProperties.Subtitle = e.Subtitle;
        }

        if (e.Cover is RandomAccessStreamReference streamRef)
        {
            updater.Thumbnail = streamRef;
        }
        else if (e.Cover is Uri uri)
        {
            updater.Thumbnail = RandomAccessStreamReference.CreateFromUri(uri);
        }
        else
        {
            updater.Thumbnail = null;
        }

        updater.Update();
        UpdateListeningTimeline(force: true);
    }

    private void OnSmtcButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var action = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => SmtcPlayerAction.Play,
            SystemMediaTransportControlsButton.Pause => SmtcPlayerAction.Pause,
            SystemMediaTransportControlsButton.Next => SmtcPlayerAction.Next,
            SystemMediaTransportControlsButton.Previous => SmtcPlayerAction.Previous,
            _ => SmtcPlayerAction.None,
        };

        // 入队到执行之间可能已经关闭、换集或替换播放器；入队前捕获会话，执行时复查。
        var isCurrent = CapturePlaybackValidity();
        queue.TryEnqueue(() => RunSmtcAction(action, isCurrent));
    }

    partial void ExecuteSmtcPlayerAction(SmtcPlayerAction action)
    {
        if ((action == SmtcPlayerAction.Play && Player?.IsPlaying == false)
            || (action == SmtcPlayerAction.Pause && Player?.IsPlaying == true))
        {
            PlayPauseCommand.Execute(default);
        }
        else if (action == SmtcPlayerAction.Next && IsNextButtonEnabled)
        {
            PlayNextCommand.Execute(default);
        }
        else if (action == SmtcPlayerAction.Previous && IsPrevButtonEnabled)
        {
            PlayPreviousCommand.Execute(default);
        }
    }
}
