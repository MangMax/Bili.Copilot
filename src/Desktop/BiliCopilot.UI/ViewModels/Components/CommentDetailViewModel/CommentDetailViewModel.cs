// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Comment;
using Richasy.BiliKernel.Models;
using Richasy.WinUIKernel.Share.ViewModels;
using System.Collections.ObjectModel;

namespace BiliCopilot.UI.ViewModels.Components;

/// <summary>
/// 评论详情视图模型.
/// </summary>
public sealed partial class CommentDetailViewModel : ViewModelBase<CommentItemViewModel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="CommentDetailViewModel"/> class.
    /// </summary>
    public CommentDetailViewModel(CommentItemViewModel data, Action<CommentDetailViewModel> showMoreAction, ICommentService service, Action<CommentItemViewModel> replyInline)
        : base(data)
    {
        _service = service;
        _logger = this.Get<ILogger<CommentDetailViewModel>>();
        _showMoreAction = showMoreAction;
        _replyInline = replyInline;
        _upMid = data.Data.UpMid;
        _thread = new(data.Data.Id);
        _thread.AddReplies(data.Data.Replies);
        if (data.Data.Replies.Count > 0)
        {
            UpdateRows();
            IsExpanded = true;
        }
    }

    public void LeaveDetail()
    {
        _branchId = null;
        ResetReplyTarget();
        Comments.Clear();
    }

    [RelayCommand]
    public async Task ReloadAsync()
    {
        _thread = _thread.BeginRefresh();
        CanLoadMore = true;
        IsLoading = false;
        IsExpanded = true;
        await LoadItemsAsync();
    }

    // 首次请求期间仍允许收起和重新展开，LoadItemsAsync 会拦截重复加载。
    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleRepliesAsync()
    {
        IsExpanded = !IsExpanded;
        if (IsExpanded && _rows.Count == 0)
        {
            await LoadItemsAsync();
        }
    }

    [RelayCommand]
    private Task AutoLoadAsync()
        => LoadFailed ? Task.CompletedTask : LoadItemsAsync();

    [RelayCommand]
    private async Task LoadItemsAsync()
    {
        if (IsLoading || !CanLoadMore)
        {
            return;
        }

        var thread = _thread;
        try
        {
            IsLoading = true;
            LoadFailed = false;
            var root = Data.Data;
            var view = await _service.GetDetailCommentsAsync(root.CommentId, root.CommentType, CommentSortType.Time, root.Id, thread.Offset);
            if (thread != _thread)
            {
                return;
            }

            var before = Comments.Count;
            if (view.TopComment?.UpMid > 0 && _upMid <= 0)
            {
                _upMid = view.TopComment.UpMid;
                Data.IsUploader = CommentThread.IsUploader(_upMid, root.User.User.Id);
                foreach (var row in _rows.Values)
                {
                    row.IsUploader = CommentThread.IsUploader(_upMid, row.Data.User.User.Id);
                }
            }

            if (view.TopComment?.CommunityInformation is { } community)
            {
                Data.ChildCount = community.ChildCount;
            }

            thread.AddPage(view);
            CanLoadMore = thread.CanLoadMore;
            UpdateRows();
            if (Comments.Count > before)
            {
                ListUpdated?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            if (thread == _thread)
            {
                LoadFailed = true;
            }

            _logger.LogError(ex, "加载评论详情时出错");
        }
        finally
        {
            if (thread == _thread)
            {
                IsLoading = false;
            }
        }
    }

    internal event Action? RowsUpdated;

    internal CommentItemViewModel? GetRow(string id) => _rows.GetValueOrDefault(id);

    private void UpdateRows()
    {
        var direct = new List<CommentItemViewModel>();
        var branch = new List<CommentItemViewModel>();
        var unresolved = new Dictionary<string, CommentItemViewModel>();
        var selected = _branchId is null ? null : _thread.BranchOf(_branchId);
        foreach (var id in _rows.Keys.Where(id => !_thread.Contains(id)).ToArray())
        {
            _rows.Remove(id);
        }

        foreach (var item in _thread.Items)
        {
            if (!_rows.TryGetValue(item.Id, out var row) || !ReferenceEquals(row.Data, item))
            {
                // The generated Data setter ignores changes when the IDs are equal.
                var previous = row;
                row = new CommentItemViewModel(item, _service, ReplyToRow, _upMid)
                {
                    OpenBranchCommand = new RelayCommand(() => OpenDetail(item.Id)),
                };
                if (previous is not null)
                {
                    row.RestoreInteraction(previous);
                }

                _rows[item.Id] = row;
            }

            row.ReplyPrefix = _thread.GetReplyPrefix(item);
            var parent = _thread.FindBranch(item);
            if (!_thread.IsNested(item))
            {
                direct.Add(row);
            }
            else
            {
                unresolved.TryAdd(parent, row);
            }

            row.IsBranchRoot = selected == item.Id;
            row.IsIndirectReply = selected == parent && !row.IsBranchRoot && item.ParentId != selected;
            if (selected == parent)
            {
                branch.Add(row);
            }
        }

        foreach (var row in direct)
        {
            row.HasNestedReplies = unresolved.Remove(row.Data.Id);
        }

        if (selected is not null && _rows.TryGetValue(selected, out var target))
        {
            branch.Remove(target);
            branch.Insert(0, target);
        }

        if (_replyItem is not null)
        {
            if (_rows.TryGetValue(_replyItem.Data.Id, out var updated))
            {
                SetReplyTarget(updated);
            }
            else
            {
                ResetReplyTarget();
            }
        }

        Synchronize(UnresolvedBranches, [.. unresolved.Values]);
        Synchronize(InlineReplies, direct);
        Synchronize(Comments, branch);
        Data.ChildCount = _thread.IsComplete ? _thread.Count : Math.Max(Data.ChildCount, _thread.Count);
        IsEmpty = !CanLoadMore && _thread.Count == 0;
        RowsUpdated?.Invoke();
    }

    private static void Synchronize(ObservableCollection<CommentItemViewModel> rows, List<CommentItemViewModel> next)
    {
        var index = 0;
        while (index < rows.Count && index < next.Count && rows[index] == next[index])
        {
            index++;
        }

        while (rows.Count > index)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        for (; index < next.Count; index++)
        {
            rows.Add(next[index]);
        }
    }

    private void ReplyToRow(CommentItemViewModel item)
    {
        if (_branchId is not null)
        {
            SetReplyTarget(item);
        }
        else
        {
            _replyInline(item);
        }
    }

    [RelayCommand]
    private void Clear()
    {
        LeaveDetail();
        _thread = new(Data.Data.Id);
        _rows.Clear();
        Draft.Text = string.Empty;
        InlineReplies.Clear();
        UnresolvedBranches.Clear();
    }

    private void OpenDetail(string branchId)
    {
        _branchId = branchId;
        UpdateRows();
        if (_rows.TryGetValue(branchId, out var target))
        {
            SetReplyTarget(target);
        }

        _showMoreAction(this);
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
        var targetId = Data.Data.CommentId;
        var rootId = Data.Data.Id;
        var replyCommentId = _replyItem is null ? rootId : _replyItem.Data.Id;
        try
        {
            await _service.SendTextCommentAsync(content, targetId, Data.Data.CommentType, rootId, replyCommentId);
            if (Draft.Confirm(revision))
            {
                ResetReplyTarget();
            }

            await Task.Delay(500);
            await ReloadAsync();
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
        _replyItem = default;
        ReplyTarget = default;
    }

    private void SetReplyTarget(CommentItemViewModel item)
    {
        if (_replyItem?.Data.Id != item.Data.Id)
        {
            Draft.TargetChanged();
        }

        _replyItem = item;
        ReplyTarget = item?.Data.User.User.Name;
    }
}
