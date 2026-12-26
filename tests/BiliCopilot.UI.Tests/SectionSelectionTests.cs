// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.View;
using Microsoft.Extensions.Logging.Abstractions;
using Richasy.BiliKernel.Bili.User;
using Richasy.BiliKernel.Models.Media;
using Richasy.BiliKernel.Models.User;
using System.Reflection;
using Chats = (System.Collections.Generic.IReadOnlyList<Richasy.BiliKernel.Models.User.ChatSession> Sessions, long Offset, bool HasNext);

namespace BiliCopilot.UI.Tests;

public sealed class SectionSelectionTests : IDisposable
{
    private readonly AppViewModel _app = new();
    private readonly IFavoriteService _favorites = DispatchProxy.Create<IFavoriteService, Service>();
    private readonly IMessageService _messages = DispatchProxy.Create<IMessageService, Service>();
    private readonly FavoritesPageViewModel _folders;
    private readonly MessagePageViewModel _chats;

    public SectionSelectionTests()
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new()
        {
            [typeof(AppViewModel)] = _app,
            [typeof(AccountViewModel)] = new AccountViewModel(),
        };
        _folders = new(_favorites, NullLogger<FavoritesPageViewModel>.Instance);
        _chats = new(_messages, NullLogger<MessagePageViewModel>.Instance);
    }

    private Service Favorites => (Service)_favorites;
    private Service Messages => (Service)_messages;
    private static Dictionary<SettingNames, object?> Settings => NavigationTestServices.Settings.Value!;

    public void Dispose()
    {
        NavigationTestServices.Settings.Value = null;
        NavigationTestServices.Current.Value = null;
    }

    [Fact]
    public void EmptyListClearsSelectionWithoutReplacingPreference()
    {
        var (section, replacement) = SectionSelection.Restore(Array.Empty<string>(), "last", item => item, SectionListState.Complete);
        Assert.Null(section);
        Assert.Null(replacement);
    }

    [Theory]
    [InlineData("video_target", false)]
    [InlineData("ugc_target", true)]
    public async Task FolderRefreshUsesNewInstanceThenFallsBackForRemovedFolder(string key, bool isSeason)
    {
        Settings[SettingNames.LastSelectedFavoriteSection] = key;
        Favorites.Folders = [Folder("target", isSeason)];
        await _folders.InitializeCommand.ExecuteAsync(null);
        var previous = _folders.CurrentSection;
        Assert.Same(_folders.Sections.Last(), previous);

        await _folders.RefreshCommand.ExecuteAsync(null);
        Assert.NotSame(previous, _folders.CurrentSection);
        Assert.Same(_folders.Sections.Last(), _folders.CurrentSection);
        Favorites.Folders = [];
        await _folders.RefreshCommand.ExecuteAsync(null);
        _folders.SelectSectionCommand.Execute(previous);
        Assert.Same(_folders.Sections.First(), _folders.CurrentSection);
        Assert.Equal("pgc_Anime", Settings[SettingNames.LastSelectedFavoriteSection]);
    }

    [Fact]
    public async Task FolderLoadFailureAndPartialResultsPreservePreferenceUntilRecovery()
    {
        Settings[SettingNames.LastSelectedFavoriteSection] = "video_target";
        Favorites.Fail = true;
        await _folders.InitializeCommand.ExecuteAsync(null);
        Assert.Same(_folders.Sections.First(), _folders.CurrentSection);
        Assert.Equal("FavoriteFoldersLoadFailed", Assert.Single(_app.Tips).Message);
        Assert.Equal("video_target", Settings[SettingNames.LastSelectedFavoriteSection]);
        Favorites.Fail = false;
        Favorites.Total = 20;
        await _folders.InitializeCommand.ExecuteAsync(null);
        Assert.Same(_folders.Sections.First(), _folders.CurrentSection);
        Assert.Equal("video_target", Settings[SettingNames.LastSelectedFavoriteSection]);
        Favorites.Folders = [Folder("target")];
        await _folders.RefreshCommand.ExecuteAsync(null);
        var selected = _folders.CurrentSection;
        Assert.Same(_folders.Sections.Last(), selected);

        Favorites.Fail = true;
        await _folders.RefreshCommand.ExecuteAsync(null);
        Assert.Same(selected, _folders.CurrentSection);
        Assert.Same(_folders.Sections.Last(), selected);
        Assert.False(_folders.IsLoading);
    }

    [Fact]
    public async Task ChatsUseDefaultForDeletedTargetAndRejectEventsFromOldList()
    {
        Messages.Pages.Enqueue(Page("target"));
        await _chats.InitializeCommand.ExecuteAsync(null);
        var oldChat = _chats.Sections.Last();
        await _chats.SelectSectionCommand.ExecuteAsync(oldChat);
        Messages.Pages.Enqueue(Page());
        await _chats.RefreshCommand.ExecuteAsync(null);
        await _chats.SelectSectionCommand.ExecuteAsync(oldChat);
        Assert.Same(_chats.Sections.First(), _chats.CurrentSection);
        Assert.Equal("nf_Reply", Settings[SettingNames.LastSelectedMessageSection]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LaterPageRestoresChatUnlessUserMadeAnotherChoice(bool manual)
    {
        Settings[SettingNames.LastSelectedMessageSection] = "chat_target";
        Messages.Pages.Enqueue(Page(null, hasMore: true));
        await _chats.InitializeCommand.ExecuteAsync(null);
        Assert.Same(_chats.Sections.First(), _chats.CurrentSection);
        Assert.Equal("chat_target", Settings[SettingNames.LastSelectedMessageSection]);
        if (manual)
            await _chats.SelectSectionCommand.ExecuteAsync(_chats.Sections[1]);

        Messages.Pages.Enqueue(Page("target"));
        await _chats.LoadChatSessionsCommand.ExecuteAsync(null);
        Assert.Same(manual ? _chats.Sections[1] : _chats.Sections.Last(), _chats.CurrentSection);
        Assert.Equal(manual ? "nf_At" : "chat_target", Settings[SettingNames.LastSelectedMessageSection]);
        Assert.Equal([null, 42L], Messages.Offsets);
    }

    [Fact]
    public async Task ChatFailurePreservesPreferenceAndRetryFindsChat()
    {
        Settings[SettingNames.LastSelectedMessageSection] = "chat_target";
        Messages.Fail = true;
        await _chats.InitializeCommand.ExecuteAsync(null);
        Assert.Same(_chats.Sections.First(), _chats.CurrentSection);
        Assert.Equal("FailedToLoadChatSessions", Assert.Single(_app.Tips).Message);
        Assert.Equal("chat_target", Settings[SettingNames.LastSelectedMessageSection]);
        Messages.Fail = false;
        Messages.Pages.Enqueue(Page("target"));
        await _chats.RefreshCommand.ExecuteAsync(null);
        Assert.Same(_chats.Sections.Last(), _chats.CurrentSection);
        Messages.Fail = true;
        await _chats.RefreshCommand.ExecuteAsync(null);
        Assert.IsType<ChatMessageSectionDetailViewModel>(_chats.CurrentSection);
        Assert.Same(_chats.Sections.Last(), _chats.CurrentSection);
        Assert.False(_chats.IsChatSessionLoading);
    }

    [Fact]
    public async Task RefreshDiscardsLatePageFromPreviousChatList()
    {
        Messages.Pages.Enqueue(Page("old", hasMore: true));
        await _chats.InitializeCommand.ExecuteAsync(null);
        var oldPage = new TaskCompletionSource<Chats>(TaskCreationOptions.RunContinuationsAsynchronously);
        Messages.Pages.Enqueue(oldPage.Task);
        var loading = _chats.LoadChatSessionsCommand.ExecuteAsync(null);
        Messages.Pages.Enqueue(Page("new"));
        await _chats.RefreshCommand.ExecuteAsync(null);
        oldPage.SetResult(([Chat("late")], 66, true));
        await loading;
        Assert.Equal("new", Assert.Single(_chats.Sections.OfType<ChatMessageSectionDetailViewModel>()).Data.User.Id);
        Assert.Equal([null, 42L, null], Messages.Offsets);
        Assert.Same(_chats.Sections.First(), _chats.CurrentSection);
    }

    private static VideoFavoriteFolder Folder(string id, bool isSeason = false)
        => new(id, id, null, null, null, 0) { IsUgcSeason = isSeason };

    private static ChatSession Chat(string id) => new() { User = new UserProfile(id) };

    private static Task<Chats> Page(string? id = null, bool hasMore = false)
        => Task.FromResult<Chats>((id is null ? [] : [Chat(id)], 42, hasMore));

    public class Service : DispatchProxy
    {
        public bool Fail { get; set; }
        public List<VideoFavoriteFolder> Folders { get; set; } = [];
        public int Total { get; set; }
        public List<long?> Offsets { get; } = [];
        public Queue<Task<Chats>> Pages { get; } = [];

        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IMessageService.GetUnreadInformationAsync))
                return Task.FromResult(new UnreadInformation(0, 0, 0, 0));

            if (Fail)
                throw new IOException();

            if (targetMethod?.Name == nameof(IFavoriteService.GetVideoFavoriteGroupsAsync))
            {
                var group = new VideoFavoriteFolderGroup("1", "Group", false, Folders, Total);
                return Task.FromResult<(IReadOnlyList<VideoFavoriteFolderGroup>, VideoFavoriteFolderDetail)>(
                    ([group], new(Folder("default"), [], 0)));
            }

            if (targetMethod?.Name == nameof(IMessageService.GetChatSessionsAsync))
            {
                Offsets.Add((long?)args![0]);
                return Pages.Dequeue();
            }

            throw new NotSupportedException();
        }
    }
}
