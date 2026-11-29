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

    private async void OnSeasonChanged(object sender, SelectionChangedEventArgs e)
    {
        var season = SeasonComboBox.SelectedItem as VideoSeason;
        ViewModel.ChangeSeasonCommand.Execute(season);
        await CheckSelectedItemAsync();
    }

    private async Task CheckSelectedItemAsync()
    {
        await Task.Delay(200);
        var ordered = GetOrderedVideos(ViewModel.Items, ViewModel.Page.Parent.PlaylistSortIndex);
        var index = ordered.TakeWhile(item => !item.IsSelected).Count();
        if (index == ordered.Count)
        {
            return;
        }

        var offset = 86 * index;
        var actualOffset = offset - View.ViewportHeight;
        if (actualOffset > 0)
        {
            View.ScrollTo(0, actualOffset + (View.ViewportHeight / 2));
        }
    }
}

/// <summary>
/// 视频播放器合集部分基类.
/// </summary>
public abstract class VideoSeasonSectionBase : LayoutUserControlBase<VideoPlayerSeasonSectionDetailViewModel>
{
}
