// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls.Core;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using System.ComponentModel;

namespace BiliCopilot.UI.Controls.Player;

public sealed partial class PlayerOfflinePlaylist : PlayerControlBase
{
    private readonly SelectorBarItem _videos = new() { Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.Video), Tag = new object() };
    private readonly SelectorBarItem _audio = new() { Text = ResourceToolkit.GetLocalizedString(Models.Constants.StringNames.Audio), Tag = new object() };

    public PlayerOfflinePlaylist()
    {
        InitializeComponent();
        PageTransition.SetContent(PlaylistBody, PlaylistScroll);
        PlaylistMediaTabs.SetItems(new[] { _videos, _audio }, _videos.Tag);
        Loaded += OnPlaylistLoaded;
        Unloaded += OnPlaylistUnloaded;
    }

    private void OnPlaylistLoaded(object sender, RoutedEventArgs e)
    {
        SelectMediaTab();
        PlaylistMediaTabs.SelectionChanged += OnMediaTabChanged;
        ViewModel.PropertyChanged += OnPlayerPropertyChanged;
    }

    private void OnPlaylistUnloaded(object sender, RoutedEventArgs e)
    {
        PlaylistMediaTabs.SelectionChanged -= OnMediaTabChanged;
        ViewModel.PropertyChanged -= OnPlayerPropertyChanged;
    }

    private void OnPlayerPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlayerViewModel.ShowPlaylistAudio))
            SelectMediaTab();
    }

    private void SelectMediaTab() => PlaylistMediaTabs.Select(ViewModel.ShowPlaylistAudio ? _audio.Tag : _videos.Tag);

    private void OnMediaTabChanged(object? sender, EventArgs e)
    {
        ViewModel.ShowPlaylistAudio = ReferenceEquals(PlaylistMediaTabs.SelectedItem, _audio.Tag);
        PlaylistScroll.ScrollTo(0, 0);
        PageTransition.Play(PlaylistBody, PageTransitionKind.Tab);
    }

    private void OnPlaylistItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PlayerPlaylistItem item })
            ViewModel.PlayPlaylistItemCommand.Execute(item);
    }
}
