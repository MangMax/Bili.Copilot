// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.View;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media.Animation;
using System.ComponentModel;
using System.Numerics;

namespace BiliCopilot.UI.Controls.Moment;

/// <summary>
/// 用户空间页面头部.
/// </summary>
public sealed partial class UserSpacePageHeader : UserSpacePageControlBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UserSpacePageHeader"/> class.
    /// </summary>
    public UserSpacePageHeader() => InitializeComponent();

    public static string GetFollowLabel(bool isFollowed)
        => ResourceToolkit.GetLocalizedString(isFollowed ? StringNames.Followed : StringNames.Follow);

    /// <summary>
    /// 页头头像元素，供串联动画作为目标.
    /// </summary>
    public FrameworkElement AvatarElement => AvatarGroup;

    internal RecommendationCoverImage AvatarImage => AvatarCover;

    private bool _avatarAnimated;

    internal void ResetAvatarDetails()
    {
        if (!_avatarAnimated)
        {
            return;
        }

        _avatarAnimated = false;
        ResetMotion(AvatarGroup);
        ResetMotion(AvatarBadge);
        Restore(AvatarFrame);
        Restore(IdentityPanel);

        static void ResetMotion(UIElement element)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.StopAnimation("Translation");
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            visual.StopAnimation(nameof(visual.Scale));
            visual.Scale = Vector3.One;
        }

        static void Restore(UIElement element)
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.StopAnimation(nameof(visual.Opacity));
            visual.Opacity = 1f;
        }
    }

    internal void StartAvatarTransition(Windows.Foundation.Rect origin, double badgeWidth)
    {
        try
        {
            // 快退重开时，头像的合成变换可能还停在上一帧。用同级静止外框换算到头像内容区。
            var target = AvatarFrame.TransformToVisual(XamlRoot.Content).Inverse.TransformBounds(origin);
            target.X -= AvatarGroup.Margin.Left;
            target.Y -= AvatarGroup.Margin.Top;
            var ratio = (float)(target.Width / AvatarGroup.ActualWidth);
            if (!(ratio > 0) || Math.Abs(target.Width - target.Height) > 1)
            {
                return;
            }

            ElementCompositionPreview.SetIsTranslationEnabled(AvatarGroup, true);
            ElementCompositionPreview.SetIsTranslationEnabled(AvatarBadge, true);
            _avatarAnimated = true;
            var avatar = ElementCompositionPreview.GetElementVisual(AvatarGroup);
            var frame = ElementCompositionPreview.GetElementVisual(AvatarFrame);
            var identity = ElementCompositionPreview.GetElementVisual(IdentityPanel);
            var duration = ConnectedAnimationService.GetForCurrentView().DefaultDuration;
            using var move = avatar.Compositor.CreateVector3KeyFrameAnimation();
            using var scale = avatar.Compositor.CreateVector3KeyFrameAnimation();
            using var fade = avatar.Compositor.CreateScalarKeyFrameAnimation();
            move.Duration = scale.Duration = duration;
            move.InsertKeyFrame(0, new Vector3((float)target.X, (float)target.Y, 0));
            move.InsertKeyFrame(1, Vector3.Zero);
            scale.InsertKeyFrame(0, new Vector3(ratio, ratio, 1));
            scale.InsertKeyFrame(1, Vector3.One);
            fade.DelayTime = duration;
            fade.DelayBehavior = Microsoft.UI.Composition.AnimationDelayBehavior.SetInitialValueBeforeDelay;
            fade.Duration = duration / 4;
            fade.InsertKeyFrame(0, 0);
            fade.InsertKeyFrame(1, 1);

            // 同次提交给合成器，让位移、等比缩放和落位淡入共享起点。
            avatar.StartAnimation("Translation", move);
            avatar.StartAnimation(nameof(avatar.Scale), scale);
            // 两条轨迹共用时长与缓动，右下角始终重合。入口未知时沿用头像比例，允许资料稍后补齐。
            var badge = ElementCompositionPreview.GetElementVisual(AvatarBadge);
            var size = badgeWidth > 0 ? badgeWidth * target.Width / origin.Width : AvatarBadge.Width * ratio;
            var badgeRatio = (float)(size / AvatarBadge.Width);
            var dx = target.Right - size - (AvatarGroup.ActualWidth - AvatarBadge.Width);
            var dy = target.Bottom - size - (AvatarGroup.ActualHeight - AvatarBadge.Height);
            move.InsertKeyFrame(0, new Vector3((float)dx, (float)dy, 0));
            scale.InsertKeyFrame(0, new Vector3(badgeRatio, badgeRatio, 1));
            badge.StartAnimation("Translation", move);
            badge.StartAnimation(nameof(badge.Scale), scale);
            frame.StartAnimation(nameof(frame.Opacity), fade);
            identity.StartAnimation(nameof(identity.Opacity), fade);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
            ResetAvatarDetails();
        }
    }

    private void OnHeaderSizeChanged(object sender, SizeChangedEventArgs e)
        => VisualStateManager.GoToState(this, e.NewSize.Width < 760 ? "Compact" : "Wide", false);

    /// <inheritdoc/>
    protected override void OnControlLoaded()
    {
        Selector.SelectionChanged += OnSelectorChanged;
        ViewModel.PropertyChanged += OnTabChanged;
        InitializeChildPartitions();
    }

    /// <inheritdoc/>
    protected override void OnControlUnloaded()
    {
        if (ViewModel is not null)
        {
            ViewModel.PropertyChanged -= OnTabChanged;
        }

        Selector.SelectionChanged -= OnSelectorChanged;
    }

    private void OnTabChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UserSpacePageViewModel.Tabs))
        {
            InitializeChildPartitions();
        }
        else if (e.PropertyName == nameof(UserSpacePageViewModel.SelectedTab))
        {
            Selector.Select(ViewModel.SelectedTab);
        }
    }

    private void OnSelectorChanged(object? sender, EventArgs args)
    {
        if (Selector.SelectedItem is UserSpaceTabViewModel item && item != ViewModel.SelectedTab)
        {
            ViewModel.SelectTabCommand.Execute(item);
        }
    }

    private void InitializeChildPartitions()
    {
        var items = new List<SelectorBarItem>();
        if (ViewModel.Tabs is { Count: > 0 } tabs)
        {
            foreach (var item in tabs)
            {
                items.Add(new SelectorBarItem()
                {
                    Text = item.Title,
                    Tag = item,
                });
            }
        }

        Selector.SetItems(items, ViewModel.SelectedTab);
    }
}
