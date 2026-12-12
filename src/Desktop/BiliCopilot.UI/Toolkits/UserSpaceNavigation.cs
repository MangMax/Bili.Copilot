// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Controls;
using Microsoft.UI.Xaml.Media;
using Richasy.BiliKernel.Models.User;
using System.Windows.Input;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 卡片作者入口共用的用户空间导航：先准备头像串联，再执行卡片原有的导航命令.
/// </summary>
public static class UserSpaceNavigation
{
    // 导航命令同步调用 SetParameter。仅在这次调用期间传递快照，关闭系统动画时也能复用。
    [ThreadStatic]
    private static (UserProfile? Profile, ImageSource? Image, bool? IsVip) _origin;

    internal static (ImageSource? Image, bool? IsVip) GetOrigin(UserProfile profile)
        => _origin.Profile?.Id == profile.Id && _origin.Profile.Avatar?.Uri == profile.Avatar?.Uri
            ? (_origin.Image, _origin.IsVip)
            : default;

    /// <summary>
    /// 从卡片的作者入口进入用户空间.
    /// </summary>
    /// <param name="source">卡片上可见的头像元素；模板没有头像时可为 <see langword="null"/>.</param>
    /// <param name="profile">卡片对应的用户资料，必须与导航命令使用的数据源一致.</param>
    /// <param name="command">卡片已有的用户空间导航命令.</param>
    /// <param name="group">有角标时串联未裁剪的头像组.</param>
    /// <param name="isVip">入口已知的会员信息.</param>
    public static void Open(RecommendationCoverImage? source, UserProfile? profile, ICommand command,
        FrameworkElement? group = null, bool? isVip = null)
    {
        var image = source?.Source == profile?.Avatar?.Uri ? source?.DisplayedImage : null;
        var previous = _origin;
        _origin = (profile, image, isVip);
        try
        {
            AvatarConnectedAnimation.Prepare(image is null ? null : group ?? source, profile);
            command.Execute(default);
        }
        finally
        {
            _origin = previous;
        }
    }
}
