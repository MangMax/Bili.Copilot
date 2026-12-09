using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Player;
using CommunityToolkit.Mvvm.Input;
using Richasy.MpvKernel.Core.Enums;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class PlayerViewModel
{
    partial void OnIsConnectingChanged(bool value)
    {
        UpdateTaskbarPlayback();
        this.Get<AppViewModel>().NotifyPlaybackActivityChanged();
    }

    partial void OnIsLiveRoomTerminalChanged(bool value) => UpdateTaskbarPlayback();

    private void UpdateTaskbarPlayback()
    {
        if (queue.HasThreadAccess)
        {
            Window?.UpdateTaskbarPlayback(GetTaskbarPlaybackState());
        }
        else
        {
            queue.TryEnqueue(UpdateTaskbarPlayback);
        }
    }

    private PlayerTaskbarToolbar.PlaybackState GetTaskbarPlaybackState()
    {
        var state = Player?.PlaybackState ?? MpvPlayerState.Idle;
        var canControl = !IsConnecting && !IsLiveRoomTerminal && !IsPlaybackCommandBlocked();
        var isReady = state is MpvPlayerState.Playing or MpvPlayerState.Paused or MpvPlayerState.End;
        var canToggle = isReady || LongPauseResumeDecision.ShouldResumeViaLoadfile(
            state, IsSeveredByLongPause, LongPausePendingResumePosition);
        var canSeek = canControl && IsSeekAvailable && isReady && Player is { IsPlaybackInitialized: true, Duration: >= 1 };

        return new(
            IsPlaying: state == MpvPlayerState.Playing,
            CanToggle: canControl && canToggle,
            ShowNavigation: IsVideoNavigationAvailable,
            CanGoPrevious: canControl && IsPrevButtonEnabled,
            CanGoNext: canControl && IsNextButtonEnabled,
            ShowSeekButtons: IsSeekAvailable,
            CanSeek: canSeek);
    }

    private void OnTaskbarPlaybackRequested(PlayerTaskbarToolbar.PlaybackAction action)
    {
        var isCurrent = CapturePlaybackValidity();
        queue.TryEnqueue(() =>
        {
            if (!isCurrent())
            {
                return;
            }

            var state = GetTaskbarPlaybackState();
            IAsyncRelayCommand? command = action switch
            {
                PlayerTaskbarToolbar.PlaybackAction.PlayPause when state.CanToggle => PlayPauseCommand,
                PlayerTaskbarToolbar.PlaybackAction.Previous when state.CanGoPrevious => PlayPreviousCommand,
                PlayerTaskbarToolbar.PlaybackAction.Next when state.CanGoNext => PlayNextCommand,
                PlayerTaskbarToolbar.PlaybackAction.SeekBackward when state.CanSeek => SkipBackwardCommand,
                PlayerTaskbarToolbar.PlaybackAction.SeekForward when state.CanSeek => SkipForwardCommand,
                _ => null,
            };

            object? parameter = action is PlayerTaskbarToolbar.PlaybackAction.Previous or PlayerTaskbarToolbar.PlaybackAction.Next
                ? true : null;
            if (command?.CanExecute(parameter) == true)
            {
                command.Execute(parameter);
            }
        });
    }
}
