// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Components;
using Richasy.BiliKernel.Models;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.Comment;

/// <summary>
/// 评论详情面板.
/// </summary>
public sealed partial class CommentMainPanel : CommentMainPanelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CommentMainPanel"/> class.
    /// </summary>
    public CommentMainPanel() => InitializeComponent();

    private (HyperlinkButton Button, System.Windows.Input.ICommand Command, double Width)? _branch;

    internal UIElement MainListHost => MainList;

    internal void RememberBranch(HyperlinkButton button)
    {
        _branch = (button, button.Command, ActualWidth);
        DispatcherQueue.TryEnqueue(() =>
        {
            if (IsLoaded && BackButton.Visibility == Visibility.Visible && _branch?.Button == button)
            {
                BackButton.Focus(FocusState.Keyboard);
            }
        });
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        var branch = _branch;
        _branch = null;
        if (BackButton.FocusState == FocusState.Keyboard && branch is { } source)
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                var button = source.Button;
                if (!button.IsLoaded || button.Command != source.Command || MainList.Visibility != Visibility.Visible
                    || !button.Focus(FocusState.Keyboard) || ActualWidth == source.Width)
                {
                    return;
                }

                for (DependencyObject parent = button; parent is not null; parent = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetParent(parent))
                {
                    if (parent is CommentItemControl reply)
                    {
                        reply.StartBringIntoView(new BringIntoViewOptions
                        {
                            AnimationDesired = false,
                            VerticalAlignmentRatio = reply.ActualHeight > MainList.ActualHeight ? 1 : double.NaN,
                        });
                        break;
                    }
                }
            });
        }
    }

    /// <inheritdoc/>
    protected override void OnControlLoaded()
    {
        if (ViewModel is null)
        {
            return;
        }

        CheckSortType();
    }

    /// <inheritdoc/>
    protected override void OnControlUnloaded()
    {
        if (ViewModel is not null)
        {
            ViewModel.ListUpdated -= OnCommentListUpdatedAsync;
            ViewModel.Initialized -= OnInitialized;
        }
    }

    /// <inheritdoc/>
    protected override void OnViewModelChanged(CommentMainViewModel? oldValue, CommentMainViewModel? newValue)
    {
        _branch = null;
        if (oldValue is not null)
        {
            oldValue.ListUpdated -= OnCommentListUpdatedAsync;
            oldValue.Initialized -= OnInitialized;
        }

        if (newValue is null)
        {
            return;
        }

        newValue.Initialized += OnInitialized;
        newValue.ListUpdated += OnCommentListUpdatedAsync;
    }

    private async void OnCommentListUpdatedAsync(object? sender, EventArgs e)
    {
        await View.DelayCheckItemsAsync();
    }

    private void OnInitialized(object? sender, EventArgs e)
        => CheckSortType();

    private void CheckSortType()
    {
        var selectedIndex = (int)ViewModel.SortType;
        if (SortTypeComboBox.SelectedIndex != selectedIndex)
        {
            SortTypeComboBox.SelectedIndex = selectedIndex;
        }
    }

    private void OnSortChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || SortTypeComboBox.SelectedIndex < 0)
        {
            return;
        }

        var sortType = (CommentSortType)SortTypeComboBox.SelectedIndex;
        if (sortType != ViewModel.SortType)
        {
            ViewModel.ChangeSortTypeCommand.Execute(sortType);
        }
    }
}

/// <summary>
/// 评论主面板基类.
/// </summary>
public abstract class CommentMainPanelBase : LayoutUserControlBase<CommentMainViewModel>
{
}
