// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Pages;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.User;
using Richasy.BiliKernel.Models.User;
using Richasy.WinUIKernel.Share.Base;

namespace BiliCopilot.UI.ViewModels.View;

/// <summary>
/// 消息页面视图模型.
/// </summary>
public sealed partial class MessagePageViewModel : LayoutPageViewModelBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessagePageViewModel"/> class.
    /// </summary>
    public MessagePageViewModel(
        IMessageService service,
        ILogger<MessagePageViewModel> logger)
    {
        _service = service;
        _logger = logger;
    }

    /// <inheritdoc/>
    protected override string GetPageKey() => nameof(MessagePage);

    [RelayCommand]
    private async Task InitializeAsync()
    {
        if (IsLoading)
            return;

        if (Sections.Count == 0 || _chatState == SectionListState.Unavailable)
        {
            await RefreshAsync();
            return;
        }

        UpdateUnreadCountCommand.Execute(default);
        await RestoreSelectionAsync();
    }

    [RelayCommand]
    private Task RefreshAsync() => IsLoading ? Task.CompletedTask : RequestSessionsAsync(refresh: true);

    private static string SectionId(IMessageSectionDetailViewModel section) => section switch
    {
        NotifyMessageSectionDetailViewModel notify => $"nf_{notify.Type}",
        ChatMessageSectionDetailViewModel chat => $"chat_{chat.Data.User.Id}",
        _ => throw new ArgumentOutOfRangeException(nameof(section)),
    };

    [RelayCommand]
    private Task SelectSectionAsync(IMessageSectionDetailViewModel? vm)
    {
        if (vm is null || ReferenceEquals(vm, CurrentSection) || !Sections.Any(item => ReferenceEquals(item, vm)))
            return Task.CompletedTask;

        SettingsToolkit.WriteLocalSetting(SettingNames.LastSelectedMessageSection, SectionId(vm));
        return ActivateAsync(vm);
    }

    private Task RestoreSelectionAsync()
    {
        var preferred = SettingsToolkit.ReadLocalSetting(SettingNames.LastSelectedMessageSection, string.Empty);
        var (section, replacement) = SectionSelection.Restore(Sections, preferred, SectionId, _chatState);
        if (replacement is not null)
            SettingsToolkit.WriteLocalSetting(SettingNames.LastSelectedMessageSection, replacement);

        var load = ActivateAsync(section);
        SectionInitialized?.Invoke(this, EventArgs.Empty);
        return load;
    }

    private async Task ActivateAsync(IMessageSectionDetailViewModel? section)
    {
        if (ReferenceEquals(section, CurrentSection))
            return;

        CurrentSection = section;
        if (section is null)
            return;

        await section.InitializeCommand.ExecuteAsync(default);
        if (ReferenceEquals(section, CurrentSection))
            this.Get<AccountViewModel>().UpdateUnreadCommand.Execute(default);
    }

    [RelayCommand]
    private async Task UpdateUnreadCountAsync()
    {
        try
        {
            var unread = await _service.GetUnreadInformationAsync();
            foreach (var item in Sections.OfType<NotifyMessageSectionDetailViewModel>().ToList())
            {
                if (item.Type == NotifyMessageType.Like)
                {
                    item.UnreadCount = unread.LikeCount;
                }
                else if (item.Type == NotifyMessageType.Reply)
                {
                    item.UnreadCount = unread.ReplyCount;
                }
                else if (item.Type == NotifyMessageType.At)
                {
                    item.UnreadCount = unread.AtCount;
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "无法获取未读消息数量.");
        }
    }

    [RelayCommand]
    private Task LoadChatSessionsAsync()
        => IsChatSessionLoading || _chatState != SectionListState.Partial
            ? Task.CompletedTask : RequestSessionsAsync(refresh: false);

    private async Task RequestSessionsAsync(bool refresh)
    {
        // 刷新可以接管尚未返回的分页请求，旧响应不能改变新列表或下一页的偏移。
        var request = ++_chatRequest;
        IsLoading = refresh;
        IsChatSessionLoading = true;
        try
        {
            var (sessions, offset, hasMore) = await _service.GetChatSessionsAsync(refresh ? null : _chatSessionOffset);
            if (request != _chatRequest)
                return;

            var chats = sessions?.Select(item => new ChatMessageSectionDetailViewModel(item)).ToArray() ?? [];
            if (refresh)
                ResetSections();

            foreach (var chat in chats)
                Sections.Add(chat);

            _chatState = hasMore ? SectionListState.Partial : SectionListState.Complete;
            _chatSessionOffset = offset;
        }
        catch (Exception ex)
        {
            if (request != _chatRequest)
                return;

            _chatState = SectionListState.Unavailable;
            _logger.LogError(ex, "加载聊天会话时失败.");
            this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.FailedToLoadChatSessions), InfoType.Error));
            if (Sections.Count > 0)
                return;

            ResetSections();
        }
        finally
        {
            if (request == _chatRequest)
            {
                IsChatSessionLoading = false;
                IsLoading = false;
            }
        }

        if (refresh)
            UpdateUnreadCountCommand.Execute(default);

        var load = RestoreSelectionAsync();
        ChatSessionsUpdated?.Invoke(this, EventArgs.Empty);
        await load;
    }

    private void ResetSections()
    {
        CurrentSection = null;
        Sections.Clear();
        Sections.Add(new NotifyMessageSectionDetailViewModel(NotifyMessageType.Reply, _service));
        Sections.Add(new NotifyMessageSectionDetailViewModel(NotifyMessageType.At, _service));
        Sections.Add(new NotifyMessageSectionDetailViewModel(NotifyMessageType.Like, _service));
    }
}
