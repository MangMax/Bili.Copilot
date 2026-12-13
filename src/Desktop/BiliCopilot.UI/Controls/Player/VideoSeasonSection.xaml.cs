// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.Items;
using Richasy.BiliKernel.Models.Media;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// 视频播放器合集部分.
/// </summary>
public sealed partial class VideoSeasonSection : VideoSeasonSectionBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VideoSeasonSection"/> class.
    /// </summary>
    public VideoSeasonSection() => InitializeComponent();

    private static IReadOnlyList<VideoItemViewModel> GetOrderedVideos(List<VideoItemViewModel>? videos, int sortIndex)
        => PlayerViewModel.OrderPlaylistItems(videos, sortIndex, item => item.Data.Identifier.Title);

    private void OnSeasonViewLoaded(object sender, RoutedEventArgs e)
        => PlayerSectionScroll.Track<VideoItemViewModel>(this, (ScrollView)sender, static item => item.IsSelected);

    private void OnSeasonChanged(object sender, SelectionChangedEventArgs e)
        => ViewModel.ChangeSeasonCommand.Execute(SeasonComboBox.SelectedItem as VideoSeason);
}

/// <summary>
/// 视频播放器合集部分基类.
/// </summary>
public abstract class VideoSeasonSectionBase : LayoutUserControlBase<VideoPlayerSeasonSectionDetailViewModel>
{
}
