// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;

namespace BiliCopilot.UI.Controls.Favorites;

/// <summary>
/// 收藏页面侧边栏主体.
/// </summary>
public sealed partial class FavoritesPageSideBody : FavoritesPageControlBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FavoritesPageSideBody"/> class.
    /// </summary>
    public FavoritesPageSideBody() => InitializeComponent();

    /// <inheritdoc/>
    protected override void OnControlLoaded()
    {
        SectionView.ItemsSource ??= ViewModel.Sections;
        ViewModel.SectionInitialized += OnSectionInitialized;
        SectionView.SelectionChanged += OnSectionSelectionChanged;
        CheckSectionSelection();
    }

    /// <inheritdoc/>
    protected override void OnControlUnloaded()
    {
        ViewModel.SectionInitialized -= OnSectionInitialized;
        SectionView.SelectionChanged -= OnSectionSelectionChanged;
        SectionView.ItemsSource = default;
    }

    private void OnSectionInitialized(object? sender, EventArgs e)
        => CheckSectionSelection();

    private void OnSectionSelectionChanged(ItemsView sender, ItemsViewSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is IFavoriteSectionDetailViewModel item)
            ViewModel.SelectSectionCommand.Execute(item);
        else if (ViewModel.CurrentSection is not null)
            CheckSectionSelection();
    }

    private void CheckSectionSelection()
    {
        var index = ViewModel.CurrentSection is { } current ? ViewModel.Sections.IndexOf(current) : -1;
        if (index < 0)
        {
            if (SectionView.SelectedItem is not null)
                SectionView.DeselectAll();
        }
        else if (!ReferenceEquals(SectionView.SelectedItem, ViewModel.CurrentSection))
        {
            SectionView.Select(index);
        }
    }
}
