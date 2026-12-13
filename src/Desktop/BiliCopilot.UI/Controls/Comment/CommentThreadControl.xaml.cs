// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Richasy.WinUIKernel.Share.Base;
using System.ComponentModel;
using Windows.UI.ViewManagement;

namespace BiliCopilot.UI.Controls.Comment;

public sealed partial class CommentThreadControl : CommentThreadControlBase
{
    private static readonly UISettings Settings = new();
    private Storyboard? _transition;
    private double _targetHeight;
    private bool _attached;

    public CommentThreadControl()
    {
        InitializeComponent();
        Loading += OnLoading;
        Unloaded += OnUnloaded;
    }

    public static string GetLoadLabel(bool failed)
        => ResourceToolkit.GetLocalizedString(failed ? StringNames.RetryLoadReplies : StringNames.LoadMoreReplies);

    public static string GetLoadCaption(bool failed)
        => ResourceToolkit.GetLocalizedString(failed ? StringNames.Retry : StringNames.MoreRepliesShort);

    public static string GetToggleLabel(bool expanded)
        => ResourceToolkit.GetLocalizedString(expanded ? StringNames.CollapseReplies : StringNames.ExpandReplies);

    public static Visibility GetLoadVisibility(bool canLoadMore, bool loading)
        => canLoadMore && !loading ? Visibility.Visible : Visibility.Collapsed;

    // 列表可能为同一楼层重新挂载控件，也可能复用控件展示其他楼层。
    private void OnLoading(FrameworkElement sender, object args)
    {
        if (!_attached)
        {
            _attached = true;
            ObserveThread(null, ViewModel);
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _attached = false;
        ObserveThread(ViewModel, null);
    }

    protected override void OnViewModelChanged(CommentDetailViewModel? oldValue, CommentDetailViewModel? newValue)
    {
        if (_attached)
        {
            ObserveThread(oldValue, newValue);
        }
    }

    private void ObserveThread(CommentDetailViewModel? oldValue, CommentDetailViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.PropertyChanged -= OnThreadChanged;
        }

        if (newValue is not null)
        {
            newValue.PropertyChanged += OnThreadChanged;
        }

        ApplyExpansion(newValue?.IsExpanded == true, animate: false);
    }

    private void OnThreadChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(CommentDetailViewModel.IsExpanded) && ReferenceEquals(sender, ViewModel))
        {
            ApplyExpansion(ViewModel.IsExpanded, animate: true);
        }
    }

    private void ApplyExpansion(bool expanded, bool animate)
    {
        // 先读取当前呈现值，连续点击时从中途反向播放。
        var fromHeight = RepliesViewport.ActualHeight;
        var fromOpacity = RepliesViewport.Opacity;
        var fromAngle = ReplyChevron.Angle;
        if (_transition is not null)
        {
            _transition.Completed -= OnTransitionCompleted;
            _transition.Stop();
            _transition = null;
        }

        RepliesViewport.IsHitTestVisible = expanded;
        if (expanded && ExpandedReplies is null)
        {
            FindName(nameof(ExpandedReplies));
        }

        if (!animate || !IsLoaded || !Settings.AnimationsEnabled || RepliesViewport.ActualWidth <= 0)
        {
            RepliesViewport.Height = double.NaN;
            RepliesViewport.Clip = null;
            RepliesViewport.Opacity = expanded ? 1 : 0;
            ReplyChevron.Angle = expanded ? 180 : 0;
            if (!expanded && ExpandedReplies is not null)
            {
                UnloadObject(ExpandedReplies);
            }

            return;
        }

        RepliesViewport.Height = fromHeight;
        RepliesViewport.Clip = new RectangleGeometry { Rect = new Rect(0, 0, RepliesViewport.ActualWidth, fromHeight) };
        if (expanded)
        {
            ExpandedReplies.Measure(new Size(RepliesViewport.ActualWidth, double.PositiveInfinity));
        }

        _targetHeight = expanded ? ExpandedReplies.DesiredSize.Height : 0;
        var duration = TimeSpan.FromMilliseconds(expanded ? 190 : 150);
        var storyboard = new Storyboard();
        AddTransition(RepliesViewport, nameof(Height), fromHeight, _targetHeight);
        AddTransition(RepliesViewport, nameof(Opacity), fromOpacity, expanded ? 1 : 0);
        AddTransition(ReplyChevron, nameof(RotateTransform.Angle), fromAngle, expanded ? 180 : 0);
        storyboard.Completed += OnTransitionCompleted;
        _transition = storyboard;
        storyboard.Begin();

        void AddTransition(DependencyObject target, string property, double from, double to)
        {
            var animation = new DoubleAnimation
            {
                From = from,
                To = to,
                Duration = duration,
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true,
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            storyboard.Children.Add(animation);
        }
    }

    private void OnTransitionCompleted(object? sender, object e)
    {
        if (ReferenceEquals(sender, _transition))
        {
            ApplyExpansion(ViewModel?.IsExpanded == true, animate: false);
        }
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (RepliesViewport.Clip is RectangleGeometry clip)
        {
            clip.Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        }
    }

    private void OnRepliesSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 首屏数据可能在展开期间返回，此时按实际内容重新确定目标高度。
        if (_transition is not null && ViewModel?.IsExpanded == true && ReferenceEquals(sender, ExpandedReplies)
            && Math.Abs(ExpandedReplies.DesiredSize.Height - _targetHeight) > 1)
        {
            ApplyExpansion(true, animate: true);
        }
    }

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
        var focus = CollapseButton.FocusState == FocusState.Keyboard ? FocusState.Keyboard : FocusState.Programmatic;
        if (!ToggleRepliesButton.Focus(focus))
        {
            RootComment.Focus(focus);
        }

        RootComment.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }
}

public abstract class CommentThreadControlBase : LayoutUserControlBase<CommentDetailViewModel>;
