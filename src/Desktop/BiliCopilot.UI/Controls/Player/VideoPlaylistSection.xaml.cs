// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.Items;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// 视频播放列表.
/// </summary>
public sealed partial class VideoPlaylistSection : VideoPlaylistSectionBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="VideoPlaylistSection"/> class.
    /// </summary>
    public VideoPlaylistSection() => InitializeComponent();

    private static IReadOnlyList<VideoItemViewModel> GetOrderedVideos(List<VideoItemViewModel>? videos, int sortIndex)
        => PlayerViewModel.OrderPlaylistItems(videos, sortIndex, item => item.Data.Identifier.Title);

    /// <inheritdoc/>
    protected override async void OnControlLoaded()
        => await CheckSelectedItemAsync();

    /// <inheritdoc/>
    protected override async void OnViewModelChanged(VideoPlayerPlaylistSectionDetailViewModel? oldValue, VideoPlayerPlaylistSectionDetailViewModel? newValue)
        => await CheckSelectedItemAsync();

    private async Task CheckSelectedItemAsync()
    {
        await Task.Delay(200);
        var ordered = GetOrderedVideos(ViewModel?.Items, ViewModel?.Page.Parent.PlaylistSortIndex ?? 0);
        var index = ordered.TakeWhile(item => !item.IsSelected).Count();
        if (index == ordered.Count)
        {
            return;
        }

        var offset = 98 * index;
        var actualOffset = offset - View.ViewportHeight;
        if (actualOffset > 0)
        {
            View.ScrollTo(0, actualOffset + (View.ViewportHeight / 2));
        }
    }
}

/// <summary>
/// 视频播放列表基类.
/// </summary>
public abstract class VideoPlaylistSectionBase : LayoutUserControlBase<VideoPlayerPlaylistSectionDetailViewModel>
{
}
