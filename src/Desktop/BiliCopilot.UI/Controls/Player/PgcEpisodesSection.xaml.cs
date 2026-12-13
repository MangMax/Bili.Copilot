// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.Items;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.Player;

/// <summary>
/// PGC 播放器页面剧集控件.
/// </summary>
public sealed partial class PgcEpisodesSection : PgcEpisodesSectionBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PgcEpisodesSection"/> class.
    /// </summary>
    public PgcEpisodesSection() => InitializeComponent();

    private void OnEpisodeViewLoaded(object sender, RoutedEventArgs e)
        => PlayerSectionScroll.Track<EpisodeItemViewModel>(this, (ScrollView)sender, static item => item.IsSelected);

    private void OnGroupSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // 更换剧集数据时 ComboBox 会先清空旧选择，不能把这个临时空值写回新分组。
        if (sender is ComboBox { SelectedItem: PgcPlayerEpisodeGroupViewModel group }
            && ViewModel is { } model && model.Groups.Contains(group))
        {
            model.SelectedGroup = group;
        }
    }

    private static IReadOnlyList<EpisodeItemViewModel> GetOrderedEpisodes(List<EpisodeItemViewModel>? episodes, int sortIndex)
        => PlayerViewModel.OrderPlaylistItems(episodes, sortIndex, item => item.Data.Identifier.Title);
}

/// <summary>
/// PGC 播放器页面剧集控件基类.
/// </summary>
public abstract class PgcEpisodesSectionBase : LayoutUserControlBase<PgcPlayerEpisodeSectionDetailViewModel>
{
}
