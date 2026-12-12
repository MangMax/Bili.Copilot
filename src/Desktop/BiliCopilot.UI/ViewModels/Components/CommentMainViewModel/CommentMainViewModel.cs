// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Comment;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Comment;
using Richasy.WinUIKernel.Share.ViewModels;

namespace BiliCopilot.UI.ViewModels.Components;

/// <summary>
/// 评论主视图模型.
/// </summary>
public sealed partial class CommentMainViewModel : ViewModelBase, IPlayerSectionDetailViewModel
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CommentMainViewModel"/> class.
    /// </summary>
    public CommentMainViewModel(
        ICommentService service,
        ILogger<CommentMainViewModel> logger)
    {
        _service = service;
        _logger = logger;

        Sorts = Enum.GetValues<CommentSortType>().ToList();
    }

    /// <summary>
    /// 重置评论源.
    /// </summary>
    public void Initialize(string sourceId, CommentTargetType targetType, CommentSortType sortType)
    {
        Clear();
        Draft.Text = string.Empty;
        Id = sourceId;
        _targetType = targetType;
        SortType = sortType;
        IsLoading = false;
        Initialized?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task TryFirstLoadAsync()
    {
        if (Comments.Count > 0)
        {
            return;
        }

        await LoadItemsAsync();
    }

    [RelayCommand]
    private async Task RefreshAsync()
    {
        if (IsLoading || string.IsNullOrEmpty(Id))
        {
            return;
        }

        Clear();
        await LoadItemsAsync();
    }

    [RelayCommand]
    private async Task LoadItemsAsync()
    {
        if (string.IsNullOrEmpty(Id) || IsLoading || _preventLoadMore || IsEmpty)
        {
            return;
        }

        var sourceVersion = _sourceVersion;
        try
        {
            IsLoading = true;
            var view = await _service.GetCommentsAsync(Id, _targetType, SortType, _offset);
            if (sourceVersion != _sourceVersion)
            {
                return;
            }

            _preventLoadMore = view.IsEnd;
            if (view.TopComment is not null && TopItem?.Data.Data.Id != view.TopComment.Id)
            {
                TopItem = CreateThread(view.TopComment);
            }

            foreach (var item in view.Comments)
            {
                if (TopItem?.Data.Data.Id != item.Id && !Comments.Any(p => p.Data.Data.Equals(item)))
                {
                    Comments.Add(CreateThread(item));
                }
            }

            _offset = view.NextOffset;
            ListUpdated?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "尝试加载评论时失败");
            if (sourceVersion == _sourceVersion)
            {
                _preventLoadMore = true;
            }
        }
        finally
        {
            if (sourceVersion == _sourceVersion)
            {
                IsEmpty = TopItem is null && Comments.Count == 0;
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    private async Task ChangeSortTypeAsync(CommentSortType type)
    {
        if (IsLoading)
        {
            return;
        }

        SortType = type;
        await RefreshAsync();
    }

    [RelayCommand]
    private void BackToMain()
    {
        SelectedItem?.LeaveDetail();
        SelectedItem = default;
    }

    [RelayCommand]
    private async Task SendReplyAsync(string content)
    {
        if (IsReplying || string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        var revision = Draft.Revision;
        IsReplying = true;
        content = content.Trim();
        var thread = _replyThread;
        var target = _replyItem;
        var version = _sourceVersion;
        try
        {
            await _service.SendTextCommentAsync(content, Id, _targetType, thread?.Data.Data.Id ?? "0", target?.Data.Id ?? "0");
            if (version == _sourceVersion && Draft.Confirm(revision))
            {
                ResetReplyTarget();
            }

            await Task.Delay(500);
            if (version != _sourceVersion)
            {
                return;
            }

            if (thread is not null)
            {
                await thread.ReloadAsync();
            }
            else if (SortType == CommentSortType.Time && _replyItem is null)
            {
                await RefreshAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "回复评论时出错");
        }
        finally
        {
            IsReplying = false;
        }
    }

    [RelayCommand]
    private void ResetReplyTarget()
    {
        Draft.TargetChanged();
        _replyThread = null;
        _replyItem = null;
        ReplyTarget = default;
    }

    private CommentDetailViewModel CreateThread(CommentInformation root)
    {
        CommentDetailViewModel? thread = null;
        void Reply(CommentItemViewModel item)
        {
            Draft.TargetChanged();
            _replyThread = thread;
            _replyItem = item;
            ReplyTarget = item.UserName;
        }

        thread = new CommentDetailViewModel(new CommentItemViewModel(root, _service, Reply), ShowMore, _service, Reply);
        thread.RowsUpdated += () =>
        {
            if (_replyThread == thread && _replyItem is not null && _replyItem != thread.Data)
            {
                if (thread.GetRow(_replyItem.Data.Id) is { } updated)
                {
                    _replyItem = updated;
                    ReplyTarget = updated.UserName;
                }
                else
                {
                    ResetReplyTarget();
                }
            }
        };

        return thread;
    }

    private void ShowMore(CommentDetailViewModel vm)
        => SelectedItem = vm;

    private void Clear()
    {
        _sourceVersion++;
        TopItem?.ClearCommand.Execute(default);
        if (Comments is not null)
        {
            foreach (var item in Comments)
            {
                item.ClearCommand.Execute(default);
            }
        }

        Comments.Clear();
        _offset = 0;
        _preventLoadMore = false;
        IsEmpty = false;
        TopItem = default;
        SelectedItem = default;
        ResetReplyTarget();
    }
}
