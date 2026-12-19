// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Items;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Richasy.BiliKernel.Bili.Comment;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Appearance;
using Richasy.BiliKernel.Models.Comment;
using Richasy.BiliKernel.Models.User;

namespace BiliCopilot.UI.Tests;

public sealed class CommentThreadTests : IDisposable
{
    private readonly CommentTestService _service = new();

    public CommentThreadTests()
        => NavigationTestServices.Current.Value = new()
        {
            [typeof(ILogger<CommentDetailViewModel>)] = NullLogger<CommentDetailViewModel>.Instance,
            [typeof(ILogger<CommentItemViewModel>)] = NullLogger<CommentItemViewModel>.Instance,
        };

    public void Dispose() => NavigationTestServices.Current.Value = null;

    [Fact]
    public async Task MissingAncestorsHaveSeparateEntriesAndOpenBranchTracksLateParent()
    {
        var main = await LoadAsync(Reply("2"), Reply("3"), Reply("4", "2"), Reply("6", "5"), Reply("7", "6"), Reply("9", "8"));
        var thread = main.TopItem!;
        Assert.Empty(main.Comments);
        Assert.Equal(["2", "3"], thread.InlineReplies.Select(x => x.Data.Id));
        Assert.Equal(["6", "9"], thread.UnresolvedBranches.Select(x => x.Data.Id));
        thread.UnresolvedBranches[1].OpenBranchCommand!.Execute(null);
        Assert.Equal("9", Assert.Single(thread.Comments).Data.Id);
        main.BackToMainCommand.Execute(null);
        Assert.Null(main.SelectedItem);
        Assert.True(thread.IsExpanded);
        thread.UnresolvedBranches[0].OpenBranchCommand!.Execute(null);
        Assert.Same(thread, main.SelectedItem);
        Assert.Equal(["6", "7"], thread.Comments.Select(x => x.Data.Id));
        _service.Pages.Enqueue(Page(Reply("5", "3")));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        Assert.Equal(["3", "6", "7", "5"], thread.Comments.Select(x => x.Data.Id));
        Assert.Single(thread.UnresolvedBranches);
        main.BackToMainCommand.Execute(null);
        thread.InlineReplies[0].OpenBranchCommand!.Execute(null);
        Assert.Equal(["2", "4"], thread.Comments.Select(x => x.Data.Id));
    }

    [Fact]
    public async Task RefreshPrunesOnlyAtEndAndIgnoresSupersededRequest()
    {
        var main = await LoadAsync(Reply("2"), Reply("3"), Reply("4", "2"), Reply("6", "5"));
        var thread = main.TopItem!;
        thread.UnresolvedBranches[0].OpenBranchCommand!.Execute(null);
        var late = new TaskCompletionSource<CommentView>();
        _service.Pages.Enqueue(late.Task);
        var old = thread.ReloadAsync();
        _service.Pages.Enqueue(Task.FromResult(new CommentView([Reply("2")], "1", null, false, 42)));
        await thread.ReloadAsync();
        Assert.Equal(4, thread.Data.ChildCount);
        Assert.True(thread.InlineReplies[0].HasNestedReplies);
        _service.Pages.Enqueue(Task.FromException<CommentView>(new IOException()));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        Assert.True(thread.LoadFailed);
        Assert.Single(thread.UnresolvedBranches);
        Assert.Single(thread.Comments);
        _service.Pages.Enqueue(Page(Reply("3")));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        late.SetResult(await Page(Reply("6", "5")));
        await old;
        Assert.Equal([0L, 0L, 42L, 42L], _service.Offsets);
        Assert.Equal(["2", "3"], thread.InlineReplies.Select(x => x.Data.Id));
        Assert.False(thread.InlineReplies[0].HasNestedReplies);
        Assert.Empty(thread.UnresolvedBranches);
        Assert.Empty(thread.Comments);
        Assert.Null(thread.GetRow("4"));
        Assert.Null(thread.GetRow("6"));
        Assert.Null(thread.ReplyTarget);
        Assert.Equal(2, thread.Data.ChildCount);
        Assert.False(thread.CanLoadMore);
    }

    [Fact]
    public async Task StalledRefreshKeepsRowsUntilAnAuthoritativeSinglePageArrives()
    {
        var main = await LoadAsync(Reply("2"), Reply("3"), Reply("4", "2"), Reply("6", "5"));
        var thread = main.TopItem!;
        thread.InlineReplies[0].OpenBranchCommand!.Execute(null);
        _service.Pages.Enqueue(Task.FromResult(new CommentView([Reply("2")], "1", null, false, 0)));
        await thread.ReloadAsync();
        Assert.False(thread.CanLoadMore);
        Assert.Equal(["2", "4"], thread.Comments.Select(x => x.Data.Id));
        Assert.Single(thread.UnresolvedBranches);
        _service.Pages.Enqueue(Page(Reply("2"), Reply("3")));
        await thread.ReloadAsync();
        Assert.Equal("2", Assert.Single(thread.Comments).Data.Id);
        Assert.Equal(2, thread.Data.ChildCount);
        Assert.Empty(thread.UnresolvedBranches);
        Assert.False(thread.InlineReplies[0].HasNestedReplies);
        Assert.Null(thread.GetRow("4"));
        Assert.Null(thread.GetRow("6"));
    }

    [Fact]
    public async Task ChangingRecipientWhileSendingPreservesEvenIdenticalText()
    {
        var main = await LoadAsync(Reply("2"), Reply("3"));
        var thread = main.TopItem!;
        thread.InlineReplies[0].MarkReplyTargetCommand.Execute(null);
        main.Draft.Text = "same";
        var pending = new TaskCompletionSource();
        _service.Send = pending.Task;
        var sending = main.SendReplyCommand.ExecuteAsync(main.Draft.Text);
        thread.InlineReplies[1].MarkReplyTargetCommand.Execute(null);
        _service.Pages.Enqueue(Page(Reply("2"), Reply("3")));
        pending.SetResult();
        await sending;
        Assert.Equal(("1", "2"), _service.LastTarget);
        Assert.Equal("same", main.Draft.Text);
        Assert.Equal("user3", main.ReplyTarget);
    }

    [Fact]
    public async Task LikeCompletingAfterReplacementUpdatesCurrentRowOnce()
    {
        var main = await LoadAsync(Reply("2"));
        var thread = main.TopItem!;
        var pending = new TaskCompletionSource();
        _service.Like = pending.Task;
        var liking = thread.InlineReplies[0].ToggleLikeCommand.ExecuteAsync(null);
        var full = Reply("2");
        _service.Pages.Enqueue(Page(full));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        pending.SetResult();
        await liking;
        var row = Assert.Single(thread.InlineReplies);
        Assert.Same(full, row.Data);
        Assert.True(row.IsLiked);
        Assert.Equal(1, row.LikeCount);
    }

    [Fact]
    public async Task DetailReplacesSameIdPreviewAndKeepsLocalInteraction()
    {
        var main = await LoadAsync(Reply("2"), Reply("3"), Reply("4", "2"));
        var thread = main.TopItem!;
        var preview = thread.GetRow("4")!;
        preview.IsLiked = true;
        preview.LikeCount = 8;
        preview.MarkReplyTargetCommand.Execute(null);
        var gif = new BiliImage(new Uri("https://example.invalid/a.gif"));
        var full = new CommentInformation("4", new EmoteText("text", null, [gif]), "1", false,
            new UserDetailProfile(new UserProfile("42", "author", gif)), DateTimeOffset.UnixEpoch, new("4", 7, 0, false))
        {
            UpMid = 42,
            ParentId = "3",
        };
        _service.Pages.Enqueue(Page(full, Reply("3", "1", "1", Reply("4", "2"))));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        Assert.False(thread.InlineReplies[0].HasNestedReplies);
        Assert.True(thread.InlineReplies[1].HasNestedReplies);
        thread.InlineReplies[1].OpenBranchCommand!.Execute(null);
        var row = thread.Comments.Last();
        Assert.Same(full, row.Data);
        Assert.Same(gif, Assert.Single(row.Content.Pictures!));
        Assert.True(row.IsUploader);
        Assert.Equal("author", row.UserName);
        Assert.Equal("author", main.ReplyTarget);
        Assert.True(row.IsLiked);
        Assert.Equal(8, row.LikeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task FailedSendKeepsDraftAndOnlyConfirmedUnchangedDraftClears(bool detail)
    {
        var main = await LoadAsync(Reply("2"), Reply("4", "2"));
        var thread = main.TopItem!;
        var row = thread.InlineReplies[0];
        if (detail)
        {
            row.OpenBranchCommand!.Execute(null);
        }
        else
        {
            row.MarkReplyTargetCommand.Execute(null);
        }

        var draft = detail ? thread.Draft : main.Draft;
        var command = detail ? thread.SendReplyCommand : main.SendReplyCommand;
        string? Target() => detail ? thread.ReplyTarget : main.ReplyTarget;
        draft.Text = "first";
        _service.Send = Task.FromException(new IOException());
        await command.ExecuteAsync(draft.Text);
        Assert.Equal("first", draft.Text);
        Assert.Equal("user2", Target());
        Assert.Equal(("1", "2"), _service.LastTarget);
        var pending = new TaskCompletionSource();
        _service.Send = pending.Task;
        _service.Pages.Enqueue(Page(Reply("2"), Reply("4", "2")));
        var sending = command.ExecuteAsync(draft.Text);
        draft.Text = "next";
        pending.SetResult();
        await sending;
        Assert.Equal("next", draft.Text);
        Assert.Equal("user2", Target());
        _service.Pages.Enqueue(Page(Reply("2"), Reply("4", "2")));
        await command.ExecuteAsync(draft.Text);
        Assert.Empty(draft.Text);
        Assert.Null(Target());
    }

    [Fact]
    public async Task FirstPageCanBeFoldedAndReopenedWhileLoadingWithoutAnotherRequest()
    {
        var thread = (await LoadAsync()).TopItem!;
        thread.Data.ChildCount = 1;
        var page = new TaskCompletionSource<CommentView>();
        _service.Pages.Enqueue(page.Task);
        var toggle = thread.ToggleRepliesCommand;
        var loading = toggle.ExecuteAsync(null);
        Assert.True(thread.IsExpanded);
        Assert.True(thread.IsLoading);
        Assert.True(toggle.CanExecute(null));
        await toggle.ExecuteAsync(null);
        Assert.False(thread.IsExpanded);
        await toggle.ExecuteAsync(null);
        Assert.True(thread.IsExpanded);
        await toggle.ExecuteAsync(null);

        page.SetResult(await Page(Reply("2")));
        await loading;
        Assert.False(thread.IsExpanded);
        Assert.False(thread.IsLoading);
        var reply = Assert.Single(thread.InlineReplies);
        await toggle.ExecuteAsync(null);
        Assert.True(thread.IsExpanded);
        Assert.Same(reply, Assert.Single(thread.InlineReplies));
        Assert.Equal([0L], _service.Offsets);
    }

    [Fact]
    public async Task FailedPageWaitsForExplicitRetryAndRejectsOverlappingLoads()
    {
        var thread = (await LoadAsync(Reply("2"))).TopItem!;
        _service.Pages.Enqueue(Task.FromResult(new CommentView([Reply("3")], "1", null, false, 55)));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        var rows = thread.InlineReplies.ToArray();
        _service.Pages.Enqueue(Task.FromException<CommentView>(new IOException()));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        await thread.AutoLoadCommand.ExecuteAsync(null);
        Assert.True(thread.LoadFailed);
        Assert.True(thread.CanLoadMore);
        Assert.Equal(rows, thread.InlineReplies);
        Assert.Equal([0L, 55L], _service.Offsets);

        var retry = new TaskCompletionSource<CommentView>();
        _service.Pages.Enqueue(retry.Task);
        var pending = thread.LoadItemsCommand.ExecuteAsync(null);
        Assert.True(thread.IsLoading);
        Assert.False(thread.LoadItemsCommand.CanExecute(null));
        await thread.AutoLoadCommand.ExecuteAsync(null);
        retry.SetResult(await Page(Reply("4")));
        await pending;
        Assert.Equal([0L, 55L, 55L], _service.Offsets);
        Assert.False(thread.IsLoading);
        Assert.False(thread.LoadFailed);
        Assert.False(thread.CanLoadMore);
        Assert.Equal(["2", "3", "4"], thread.InlineReplies.Select(row => row.Data.Id));
    }

    [Fact]
    public async Task LateParentSeparatesOnlyTheVerifiedPrefixAndKeepsMediaAndLinks()
    {
        var mention = new TextLink(TextLinkKind.Mention, "@user2", "9") { IsFirstOccurrenceOnly = true };
        var topic = new TextLink(TextLinkKind.Topic, "#topic#", "topic");
        var content = new EmoteText("回复 @user2：02:16 @user2 #topic# [笑]", [], []) { Links = [mention, topic] };
        var child = new CommentInformation("3", content, "1", false, Reply("3").User, DateTimeOffset.UnixEpoch) { ParentId = "2" };
        var thread = (await LoadAsync(child)).TopItem!;
        var row = Assert.Single(thread.UnresolvedBranches);
        Assert.Null(row.ReplyPrefix);
        Assert.Same(content, row.ReplyBody);
        _service.Pages.Enqueue(Page(Reply("2")));
        await thread.LoadItemsCommand.ExecuteAsync(null);
        Assert.Equal("回复 @user2：", row.ReplyPrefix!.Text);
        Assert.Equal("回复 @user2", row.ReplyPrefix.Label);
        Assert.Same(thread.GetRow("2")!.Data.User.User, row.ReplyPrefix.User);
        var body = row.ReplyBody;
        Assert.Equal(content.Text, row.ReplyPrefix.Text + body.Text);
        Assert.Same(topic, Assert.Single(body.Links!));
        Assert.Same(content.Emotes, body.Emotes);
        Assert.Same(content.Pictures, body.Pictures);
    }

    [Theory]
    [InlineData("@user2：正文", "9")]
    [InlineData("回复 @user：正文", "9")]
    [InlineData("回复 @user2 正文", "9")]
    [InlineData("回复 @user2：正文", "8")]
    public async Task OrdinaryOrConflictingMentionsRemainIntact(string text, string target)
    {
        var content = new EmoteText(text, null) { Links = [new TextLink(TextLinkKind.Mention, "@user2", target)] };
        var child = new CommentInformation("3", content, "1", false, Reply("3").User, DateTimeOffset.UnixEpoch) { ParentId = "2" };
        var thread = (await LoadAsync(Reply("2"), child)).TopItem!;
        var row = thread.GetRow("3")!;
        Assert.Null(row.ReplyPrefix);
        Assert.Same(content, row.ReplyBody);
    }

    private async Task<CommentMainViewModel> LoadAsync(params CommentInformation[] replies)
    {
        _service.Root = Reply("1", "0", "0", replies);
        var main = new CommentMainViewModel(_service, NullLogger<CommentMainViewModel>.Instance);
        main.Initialize("10", default, CommentSortType.Time);
        await main.TryFirstLoadCommand.ExecuteAsync(null);
        Assert.NotNull(main.TopItem);
        return main;
    }

    private static Task<CommentView> Page(params CommentInformation[] rows)
        => Task.FromResult(new CommentView(rows, "1", null, true, 0));

    [Fact]
    public void PreviewAndFlatPagesKeepEveryDirectReplyAndResolveLateParents()
    {
        var thread = new CommentThread("1");
        thread.AddReplies([Reply("2"), Reply("3"), Reply("4"), Reply("6", "5")]);
        Assert.True(thread.CanLoadMore);
        Assert.Equal("5", thread.FindBranch(thread.Items.Last()));
        Assert.Equal(3, thread.Items.Count(row => !thread.IsNested(row)));

        thread.AddPage(new CommentView([Reply("2"), Reply("7", "6")], "1", null, false, 88));
        Assert.Equal(88, thread.Offset);
        Assert.True(thread.CanLoadMore);
        thread.AddPage(new CommentView([Reply("5"), Reply("8", "1", "99")], "1", null, true, 99));
        Assert.False(thread.CanLoadMore);
        Assert.Equal(["2", "3", "4", "5"], thread.Items.Where(row => !thread.IsNested(row)).Select(row => row.Id));
        Assert.Equal(["6", "7"], thread.Items.Where(row => thread.IsNested(row) && thread.FindBranch(row) == "5").Select(row => row.Id));
    }

    [Fact]
    public void ExplicitParentCorrectsIncompletePreviewAndRepeatingCursorStopsPaging()
    {
        var thread = new CommentThread("1");
        thread.AddReplies([Reply("2", "0"), Reply("3", "0")]);
        Assert.All(thread.Items, row => Assert.False(thread.IsNested(row)));
        thread.AddPage(new CommentView([Reply("2", "1", "1", Reply("3", "2"))], "1", null, false, 12));
        Assert.Equal("2", thread.FindBranch(thread.Items.Single(row => row.Id == "3")));
        thread.AddPage(new CommentView([Reply("4", "5"), Reply("5", "4")], "1", null, false, 12));
        Assert.False(thread.CanLoadMore);
        Assert.Equal("4", thread.FindBranch(thread.Items.Last()));
    }

    [Theory]
    [InlineData(42, "42", true)]
    [InlineData(42, "43", false)]
    [InlineData(42, "0", false)]
    [InlineData(0, "0", false)]
    [InlineData(0, "42", false)]
    [InlineData(42, "", false)]
    [InlineData(42, "same display name", false)]
    public void OnlyPositiveMatchingAuthorIdsGetBadge(long author, string commenter, bool expected)
        => Assert.Equal(expected, CommentThread.IsUploader(author, commenter));

    private static CommentInformation Reply(string id, string parent = "1", string root = "1", params CommentInformation[] replies)
        => new(id, new EmoteText("text", null), root, false, new UserDetailProfile(new UserProfile("9", "user" + id, null)), DateTimeOffset.UnixEpoch, new(id, 0, replies.Length, false))
        {
            ParentId = parent,
            Replies = replies,
        };
}

internal sealed class CommentTestService : ICommentService
{
    public CommentInformation? Root { get; set; }
    public Queue<Task<CommentView>> Pages { get; } = new();
    public List<long> Offsets { get; } = [];
    public Task Like { get; set; } = Task.CompletedTask;
    public Task Send { get; set; } = Task.CompletedTask;
    public (string Root, string Parent) LastTarget { get; private set; }

    public List<(string Id, CommentTargetType Type)> Requests { get; } = [];

    public Task<CommentView> GetCommentsAsync(string targetId, CommentTargetType type, CommentSortType sort, long offset, CancellationToken cancellationToken)
    {
        Requests.Add((targetId, type));
        return Task.FromResult(new CommentView(Root is null ? [] : [Root], targetId, Root, true, 0));
    }

    public Task<CommentView> GetDetailCommentsAsync(string targetId, CommentTargetType type, CommentSortType sort, string rootId, long offset, CancellationToken cancellationToken)
    {
        Offsets.Add(offset);
        return Pages.Dequeue();
    }

    public Task SendTextCommentAsync(string message, string targetId, CommentTargetType type, string rootId, string parentId, CancellationToken cancellationToken)
    {
        LastTarget = (rootId, parentId);
        return Send;
    }

    public Task ToggleLikeAsync(bool isLike, string commentId, string targetId, CommentTargetType type, CancellationToken cancellationToken)
        => Like;

    public Task<IReadOnlyList<EmotePackage>> GetEmotePackagesAsync(CancellationToken cancellationToken)
        => throw new NotSupportedException();
}
