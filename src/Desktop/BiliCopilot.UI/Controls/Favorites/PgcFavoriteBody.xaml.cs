// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;

namespace BiliCopilot.UI.Controls.Favorites;

/// <summary>
/// PGC收藏主体.
/// </summary>
public sealed partial class PgcFavoriteBody : PgcFavoriteControlBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="PgcFavoriteBody"/> class.
    /// </summary>
    public PgcFavoriteBody() => InitializeComponent();

    /// <inheritdoc/>
    protected override void OnControlUnloaded()
    {
        if (ViewModel is not null)
        {
            ViewModel.ListUpdated -= OnSeasonListUpdatedAsync;
        }

        // ItemsRepeater 离开视觉树后不会自行退订数据源的集合变更，
        // GC 后再有变更会从 ObservableCollection 的 Clear/Remove 中抛出 E_FAIL 并终止进程
        //（上游 microsoft-ui-xaml#12488）。收藏分区视图模型常驻 Sections 缓存，
        // 切走的分区仍会被移除/刷新驱动，必须在卸载时手动切断订阅。
        SeasonRepeater.ItemsSource = null;
    }

    /// <inheritdoc/>
    protected override void OnViewModelChanged(PgcFavoriteSectionDetailViewModel? oldValue, PgcFavoriteSectionDetailViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.ListUpdated -= OnSeasonListUpdatedAsync;
        }

        if (newValue is null)
        {
            return;
        }

        newValue.ListUpdated += OnSeasonListUpdatedAsync;
    }

    private async void OnSeasonListUpdatedAsync(object? sender, EventArgs e)
    {
        await View.DelayCheckItemsAsync();
    }
}
