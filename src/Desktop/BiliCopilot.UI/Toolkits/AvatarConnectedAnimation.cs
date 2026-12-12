// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls;
using BiliCopilot.UI.Forms;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Richasy.BiliKernel.Models.User;
using Windows.UI.ViewManagement;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 把卡片头像串联到用户空间页头的 WinUI 适配器.
/// </summary>
/// <remarks>
/// 所有调用都必须可以安全失败：动画只是增强，不能阻塞导航.
/// </remarks>
public static class AvatarConnectedAnimation
{
    private static (WeakReference<XamlRoot>? Root, Windows.Foundation.Rect Bounds, double BadgeWidth) _origin;
    private const string AnimationKey = "user-space-avatar";

    // 目标叠层始终在主窗口。跨 XamlRoot 的串联可能在 TryStart 返回后触发 WinUI 异步崩溃。
    private static bool IsMainWindowSource(FrameworkElement? source)
        => source is { IsLoaded: true, Visibility: Visibility.Visible, ActualWidth: > 0 }
            && source.Get<AppViewModel>().Windows.OfType<MainWindow>()
                .Any(window => AvatarTransitionPolicy.SharesXamlRoot(source.XamlRoot, window.Content?.XamlRoot));

    /// <summary>
    /// 准备动画时源头像已经解码好的图片；目标头像先用它占位，避免慢网络下落地后仍是空位.
    /// </summary>
    private static ImageSource? _pendingSourceImage;

    /// <summary>
    /// 准备一次头像串联，同时取消之前尚未启动的动画.
    /// </summary>
    /// <param name="source">卡片上可见的头像元素.</param>
    /// <param name="user">卡片对应的作者资料.</param>
    /// <returns>成功准备时为 <see langword="true"/>.</returns>
    public static bool Prepare(FrameworkElement? source, UserProfile? user)
    {
        // 同一时刻只允许一个未完成的串联：先取消旧动画，避免旧快照悬停在界面上.
        Cancel();

        var avatarUri = user?.Avatar?.Uri;
        var animationsEnabled = false;
        try
        {
            animationsEnabled = new UISettings().AnimationsEnabled;
        }
        catch (Exception ex)
        {
            // 无法读取系统动画设置时按关闭处理，导航照常进行.
            System.Diagnostics.Debug.WriteLine(ex);
        }

        var sourceVisible = IsMainWindowSource(source);

        // 卡片可能仍在显示作者首字占位；只有已经解码出图片的头像才值得串联.
        var coverImage = (source as RecommendationCoverImage)?.DisplayedImage;
        var sourceHasImage = source is not RecommendationCoverImage || coverImage is not null;
        if (!AvatarTransitionPolicy.CanPrepare(
                animationsEnabled,
                sourceVisible,
                sourceHasImage,
                user is not null,
                user?.Id,
                avatarUri))
        {
            return false;
        }

        try
        {
            var root = source!.XamlRoot;
            var transform = source.TransformToVisual(root.Content);
            var bounds = transform.TransformBounds(new Windows.Foundation.Rect(0, 0, source.ActualWidth, source.ActualHeight));
            // 会员角标在不同入口与头像的尺寸比例不同，只记录可见角标的实际宽度。
            var badgeWidth = source is Grid group
                && group.Children.OfType<Image>().FirstOrDefault() is { Visibility: Visibility.Visible, ActualWidth: > 0 } badge
                ? badge.ActualWidth * bounds.Width / source.ActualWidth
                : 0;
            _origin = (new WeakReference<XamlRoot>(root), bounds, badgeWidth);
            AvatarTransitionSession.Prepare(user!.Id, avatarUri!, DateTimeOffset.Now);
            return true;
        }
        catch (Exception)
        {
            Cancel();
            return false;
        }
    }

    /// <summary>
    /// 准备一次「源头像 → 目标页封面」的串联.
    /// </summary>
    /// <remarks>
    /// 番剧动态里的头像是 UP 主/番剧账号头像，目标页展示的是季度海报，
    /// 两者不是同一张图，因此只按目标 Id 匹配，不做图片地址校验.
    /// </remarks>
    /// <param name="source">卡片上可见的头像元素.</param>
    /// <param name="targetId">目标页 Id（季度 Id）.</param>
    /// <returns>成功准备时为 <see langword="true"/>.</returns>
    public static bool PrepareForTarget(FrameworkElement? source, string? targetId)
    {
        Cancel();

        var animationsEnabled = false;
        try
        {
            animationsEnabled = new UISettings().AnimationsEnabled;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex);
        }

        var sourceVisible = IsMainWindowSource(source);
        var coverImage = (source as RecommendationCoverImage)?.DisplayedImage;
        var sourceHasImage = source is not RecommendationCoverImage || coverImage is not null;
        if (!AvatarTransitionPolicy.CanPrepareTarget(animationsEnabled, sourceVisible, sourceHasImage, targetId))
        {
            return false;
        }

        try
        {
            var animation = ConnectedAnimationService.GetForCurrentView()
                .PrepareToAnimate(AnimationKey, source!);
            animation.Configuration = new BasicConnectedAnimationConfiguration();
            _pendingSourceImage = coverImage;
            AvatarTransitionSession.PrepareTarget(targetId!, DateTimeOffset.Now);
            return true;
        }
        catch (Exception)
        {
            Cancel();
            return false;
        }
    }

    /// <summary>
    /// 目标页封面完成布局后启动串联.
    /// </summary>
    /// <param name="destination">目标页封面元素.</param>
    /// <param name="targetId">目标页 Id（季度 Id）.</param>
    /// <returns>动画已启动时为 <see langword="true"/>；否则已清理状态.</returns>
    public static bool TryStartForTarget(UIElement destination, string targetId)
    {
        // 目标封面请求回来之前，先用源头像的位图填满海报区域，
        // 否则串联飞过去以后是一块空白.
        TryPrime(destination);

        var request = AvatarTransitionSession.Current;
        if (request is null
            || !AvatarTransitionPolicy.CanStartTarget(request, targetId, DateTimeOffset.Now))
        {
            Cancel();
            return false;
        }

        try
        {
            var animation = ConnectedAnimationService.GetForCurrentView().GetAnimation(AnimationKey);
            if (animation is null || !animation.TryStart(destination))
            {
                Cancel();
                return false;
            }

            _pendingSourceImage = null;
            AvatarTransitionSession.Clear();
            return true;
        }
        catch (Exception)
        {
            Cancel();
            return false;
        }
    }

    /// <summary>
    /// 仅允许同一根下、同一次导航的页头消费源区域。
    /// </summary>
    internal static (Windows.Foundation.Rect Bounds, double BadgeWidth)? TakeOrigin(FrameworkElement destination, string userId, Uri avatarUri)
    {
        if (!AvatarTransitionPolicy.CanStart(AvatarTransitionSession.Current, userId, avatarUri, DateTimeOffset.Now))
        {
            return null;
        }

        var (root, bounds, badgeWidth) = _origin;
        _origin = default;
        AvatarTransitionSession.Clear();
        return root is not null && root.TryGetTarget(out var sourceRoot)
            && AvatarTransitionPolicy.SharesXamlRoot(sourceRoot, destination.XamlRoot)
            ? (bounds, badgeWidth) : null;
    }

    /// <summary>
    /// 用源头像已有的位图给目标头像占位；目标已经显示图片时不做任何事.
    /// </summary>
    /// <param name="destination">目标头像元素.</param>
    public static void TryPrime(UIElement? destination)
    {
        if (_pendingSourceImage is { } image && destination is RecommendationCoverImage cover)
        {
            cover.PrimeImage(image);
        }
    }

    /// <summary>
    /// 取消并释放尚未启动的动画.
    /// </summary>
    public static void Cancel()
    {
        _origin = default;
        _pendingSourceImage = null;
        AvatarTransitionSession.Clear();
        try
        {
            ConnectedAnimationService.GetForCurrentView().GetAnimation(AnimationKey)?.Cancel();
        }
        catch (Exception ex)
        {
            // 服务在窗口关闭或换根时可能不可用；取消本身不再抛出.
            System.Diagnostics.Debug.WriteLine(ex);
        }
    }
}
