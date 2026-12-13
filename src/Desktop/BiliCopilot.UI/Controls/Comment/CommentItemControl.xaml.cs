// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.Controls.Comment;

/// <summary>
/// 评论控件.
/// </summary>
public sealed partial class CommentItemControl : CommentItemControlBase
{
    /// <summary>
    /// <see cref="ThreadAction"/> 的依赖属性.
    /// </summary>
    public static readonly DependencyProperty ThreadActionProperty =
        DependencyProperty.Register(nameof(ThreadAction), typeof(UIElement), typeof(CommentItemControl), new PropertyMetadata(default));

    /// <summary>
    /// <see cref="IsReplyEnabled"/> 的依赖属性.
    /// </summary>
    public static readonly DependencyProperty IsReplyEnabledProperty =
        DependencyProperty.Register(nameof(IsReplyEnabled), typeof(bool), typeof(CommentItemControl), new PropertyMetadata(true));

    public static readonly DependencyProperty AvatarSizeProperty =
        DependencyProperty.Register(nameof(AvatarSize), typeof(double), typeof(CommentItemControl), new PropertyMetadata(36d));

    public double AvatarSize
    {
        get => (double)GetValue(AvatarSizeProperty);
        set => SetValue(AvatarSizeProperty, value);
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="CommentItemControl"/> class.
    /// </summary>
    public CommentItemControl()
        => InitializeComponent();

    private void OnAvatarClick(object sender, RoutedEventArgs args)
    {
        if (ViewModel is { } item)
        {
            UserSpaceNavigation.Open(AvatarCover, item.Data.User.User, item.ShowUserSpaceCommand, AvatarGroup, item.Data.User.IsVip);
        }
    }

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
    {
        var compact = e.NewSize.Width < 220;
        LevelImage.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        Grid.SetColumnSpan(IdentityPanel, compact ? 2 : 1);
        Grid.SetColumn(PublishTimeBlock, compact ? 0 : 1);
        Grid.SetRow(PublishTimeBlock, compact ? 1 : 0);

        var wrapActions = e.NewSize.Width < 180;
        Grid.SetRow(ThreadActionHost, wrapActions ? 1 : 0);
        Grid.SetColumn(ThreadActionHost, wrapActions ? 0 : 2);
        Grid.SetColumnSpan(ThreadActionHost, wrapActions ? 3 : 1);
    }

    /// <summary>
    /// 当前楼层的展开或分支入口.
    /// </summary>
    public UIElement ThreadAction
    {
        get => (UIElement)GetValue(ThreadActionProperty);
        set => SetValue(ThreadActionProperty, value);
    }

    /// <summary>
    /// 是否显示回复操作.
    /// </summary>
    public bool IsReplyEnabled
    {
        get => (bool)GetValue(IsReplyEnabledProperty);
        set => SetValue(IsReplyEnabledProperty, value);
    }
}

/// <summary>
/// Comment item control base.
/// </summary>
public abstract class CommentItemControlBase : LayoutUserControlBase<CommentItemViewModel>;
