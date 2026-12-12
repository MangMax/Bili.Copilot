// Copyright (c) Bili Copilot. All rights reserved.

using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Comment;
using Richasy.BiliKernel.Models.Appearance;
using Richasy.BiliKernel.Models.User;

namespace BiliCopilot.UI.ViewModels.Items;

/// <summary>
/// 评论项视图模型.
/// </summary>
public sealed partial class CommentItemViewModel
{
    private readonly ICommentService _service;
    private readonly ILogger<CommentItemViewModel> _logger;
    private readonly Action<CommentItemViewModel> _markReplyTargetAction;

    [ObservableProperty]
    public partial bool IsLiked { get; set; }

    [ObservableProperty]
    public partial int LikeCount { get; set; }

    /// <summary>
    /// 子评论条数.
    /// </summary>
    [ObservableProperty]
    public partial int ChildCount { get; set; }

    [ObservableProperty]
    public partial bool IsUploader { get; set; }

    [ObservableProperty]
    public partial bool HasNestedReplies { get; set; }

    [ObservableProperty]
    public partial bool IsBranchRoot { get; set; }

    [ObservableProperty]
    public partial bool IsIndirectReply { get; set; }

    public System.Windows.Input.ICommand? OpenBranchCommand { get; init; }

    /// <summary>
    /// 发布的相对时间.
    /// </summary>
    public string RelativeTime { get; init; }

    /// <summary>
    /// 发布的实际时间.
    /// </summary>
    public string ActualTime { get; init; }

    /// <summary>
    /// 用户头像.
    /// </summary>
    public Uri? Avatar { get; init; }

    /// <summary>
    /// 用户名.
    /// </summary>
    public string UserName { get; init; }

    /// <summary>
    /// 是否为大会员.
    /// </summary>
    public bool IsVip { get; init; }

    /// <summary>
    /// 用户等级.
    /// </summary>
    public int Level { get; init; }

    /// <summary>
    /// 是否为置顶评论.
    /// </summary>
    public bool IsTop { get; init; }

    /// <summary>
    /// 内容.
    /// </summary>
    public EmoteText Content { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ReplyBody))]
    public partial ReplyReference? ReplyPrefix { get; set; }

    public EmoteText ReplyBody
    {
        get
        {
            if (ReplyPrefix is null)
            {
                return Content;
            }

            var body = Content.Text[ReplyPrefix.Text.Length..];
            return new EmoteText(body, Content.Emotes, Content.Pictures)
            {
                Links = Content.Links?.Where(link => !link.IsFirstOccurrenceOnly || link.Text.Length == 0
                    || !(link.Kind == TextLinkKind.Mention && link.Text == "@" + ReplyPrefix.User.Name)).ToArray(),
            };
        }
    }
}

public sealed record ReplyReference(string Text, UserProfile User)
{
    public string Label => Text[..^1];
}
