// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.UI.Xaml.Controls.Primitives;

namespace BiliCopilot.UI.Controls.Core;

public abstract class ListeningTransportBase : PlayerControlBase
{
    protected void BindPlaybackMode(Button button)
        => ListeningRadioMenu.Bind(button, () => ViewModel?.PlaylistModeIndex, index =>
        {
            if (ViewModel is { CanSelectListeningMode: true } player)
            {
                player.PlaylistModeIndex = index;
            }
        });

    protected async void OnVolumeChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        if (sender is Slider { IsLoaded: true } && ViewModel?.Player is { IsPlaybackInitialized: true } player
            && Math.Abs(player.Volume - args.NewValue) >= 1)
        {
            await ViewModel.ChangeVolumeAsync(args.NewValue);
        }
    }
}
