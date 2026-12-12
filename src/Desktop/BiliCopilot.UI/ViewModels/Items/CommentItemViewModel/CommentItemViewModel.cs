// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Pages.Overlay;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using CommunityToolkit.Mvvm.Input;
using Humanizer;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Comment;
using Richasy.BiliKernel.Models.Comment;
using Richasy.WinUIKernel.Share.ViewModels;
using WinRT;

namespace BiliCopilot.UI.ViewModels.Items;

/// <summary>
/// 评论项视图模型.
/// </summary>
[GeneratedBindableCustomProperty]
public sealed partial class CommentItemViewModel : ViewModelBase<CommentInformation>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CommentItemViewModel"/> class.
    /// </summary>
    public CommentItemViewModel(CommentInformation data, ICommentService service, Action<CommentItemViewModel> markReplyTargetAction, long upMid = 0)
        : base(data)
    {
        _service = service;
        _logger = this.Get<ILogger<CommentItemViewModel>>();
        Level = data.User.Level ?? 0;
        IsTop = data.IsTop;
        IsUploader = CommentThread.IsUploader(data.UpMid > 0 ? data.UpMid : upMid, data.User.User.Id);
        IsLiked = data.CommunityInformation?.IsLiked ?? false;
        LikeCount = Convert.ToInt32(data.CommunityInformation?.LikeCount ?? 0);
        RelativeTime = data.PublishTime.Humanize();
        ActualTime = data.PublishTime.ToString("yyyy-MM-dd HH:mm:ss");
        ChildCount = data.CommunityInformation?.ChildCount ?? 0;
        Avatar = data.User.User.Avatar?.Uri;
        UserName = data.User.User.Name;
        IsVip = data.User.IsVip ?? false;
        Content = data.Content;
        _markReplyTargetAction = markReplyTargetAction;
    }

    private PendingLike? _pendingLike;

    internal void RestoreInteraction(CommentItemViewModel previous)
    {
        if (previous.IsLiked != (previous.Data.CommunityInformation?.IsLiked ?? false))
        {
            IsLiked = previous.IsLiked;
            LikeCount = previous.LikeCount;
        }

        // The preview's request may finish after the detail row replaces it.
        if (previous._pendingLike is { } pending)
        {
            pending.Row = this;
            _pendingLike = pending;
        }
    }

    [RelayCommand]
    private async Task ToggleLikeAsync()
    {
        if (_pendingLike is not null)
        {
            return;
        }

        var pending = _pendingLike = new PendingLike(this);
        var state = !IsLiked;
        try
        {
            await _service.ToggleLikeAsync(state, Data.Id, Data.CommentId, Data.CommentType);
            if (pending.Row.IsLiked != state)
            {
                pending.Row.IsLiked = state;
                pending.Row.LikeCount += state ? 1 : -1;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "切换评论点赞状态时失败");
        }
        finally
        {
            pending.Row._pendingLike = null;
            _pendingLike = null;
        }
    }

    private sealed class PendingLike(CommentItemViewModel row)
    {
        public CommentItemViewModel Row { get; set; } = row;
    }

    [RelayCommand]
    private void MarkReplyTarget()
        => _markReplyTargetAction?.Invoke(this);

    /// <summary>
    /// 跳转到评论中提到的时间点.
    /// </summary>
    /// <param name="seconds">目标秒数.</param>
    /// <returns><see cref="Task"/>.</returns>
    [RelayCommand]
    private async Task SeekToTimestampAsync(double seconds)
    {
        var players = this.Get<AppViewModel>().Players;
        var player = players.LastOrDefault();
        if (player is null)
        {
            return;
        }

        await player.ChangePositionAsync(seconds);
    }

    [RelayCommand]
    private void ShowReplyUserSpace()
    {
        if (ReplyPrefix is { } reply)
        {
            this.Get<NavigationViewModel>().NavigateToOver(typeof(UserSpacePage), reply.User);
        }
    }

    [RelayCommand]
    private void ShowUserSpace()
        => this.Get<NavigationViewModel>().NavigateToOver(typeof(UserSpacePage), Data.User.User);
}
