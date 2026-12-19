// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Comment;
using System.Collections.ObjectModel;

namespace BiliCopilot.UI.ViewModels.Components;

/// <summary>
/// 评论详情视图模型.
/// </summary>
public sealed partial class CommentDetailViewModel
{
    private readonly ICommentService _service;
    private readonly ILogger<CommentDetailViewModel> _logger;
    private readonly Action<CommentDetailViewModel> _showMoreAction;

    private readonly Action<CommentItemViewModel> _replyInline;
    private readonly Dictionary<string, CommentItemViewModel> _rows = [];
    private CommentThread _thread;
    private string? _branchId;
    private long _upMid;
    private CommentItemViewModel? _replyItem;

    public ObservableCollection<CommentItemViewModel> InlineReplies { get; } = new();

    [ObservableProperty]
    public partial bool IsExpanded { get; set; }

    [ObservableProperty]
    public partial bool CanLoadMore { get; set; } = true;

    public ObservableCollection<CommentItemViewModel> UnresolvedBranches { get; } = new();

    [ObservableProperty]
    public partial bool LoadFailed { get; set; }

    [ObservableProperty]
    public partial bool IsEmpty { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    public CommentDraft Draft { get; } = new();

    [ObservableProperty]
    public partial string? ReplyTarget { get; set; }

    [ObservableProperty]
    public partial bool IsReplying { get; set; }

    /// <summary>
    /// 列表已更新.
    /// </summary>
    public event EventHandler ListUpdated;

    /// <summary>
    /// 评论列表.
    /// </summary>
    public ObservableCollection<CommentItemViewModel> Comments { get; } = new();
}
