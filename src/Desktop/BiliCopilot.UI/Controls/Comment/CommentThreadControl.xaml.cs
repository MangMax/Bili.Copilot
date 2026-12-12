// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using Microsoft.UI.Xaml.Media;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.Comment;

public sealed partial class CommentThreadControl : CommentThreadControlBase
{
    public CommentThreadControl() => InitializeComponent();

    public static string GetLoadLabel(bool failed)
        => ResourceToolkit.GetLocalizedString(failed ? StringNames.RetryLoadReplies : StringNames.LoadMoreReplies);

    public static double GetChevronAngle(bool expanded) => expanded ? 180 : 0;

    private void OnBranchClick(object sender, RoutedEventArgs e)
    {
        if (sender is not HyperlinkButton { FocusState: FocusState.Keyboard } button)
        {
            return;
        }

        for (DependencyObject parent = this; parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            if (parent is CommentMainPanel panel)
            {
                panel.RememberBranch(button);
                break;
            }
        }
    }

    private void OnCollapseClick(object sender, RoutedEventArgs e)
    {
        ToggleRepliesButton.Focus(FocusState.Programmatic);
        RootComment.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }
}

public abstract class CommentThreadControlBase : LayoutUserControlBase<CommentDetailViewModel>;
