// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Richasy.BiliKernel.Bili.User;
using Richasy.BiliKernel.Models;
using Richasy.BiliKernel.Models.Media;
using Richasy.BiliKernel.Models.User;

namespace BiliCopilot.UI.ViewModels.Components;

public abstract class FavoriteSectionAdapter : ObservableObject, IFavoriteSectionDetailViewModel
{
    public IAsyncRelayCommand TryFirstLoadCommand { get; } = new AsyncRelayCommand(() => Task.CompletedTask);

    public IAsyncRelayCommand RefreshCommand => TryFirstLoadCommand;
}

public sealed class VideoFavoriteSectionDetailViewModel : FavoriteSectionAdapter
{
    public VideoFavoriteSectionDetailViewModel(VideoFavoriteFolder folder, IFavoriteService service) => Data = folder;

    public VideoFavoriteFolder Data { get; }

    public void InjectFirstPageData(VideoFavoriteFolderDetail detail) { }
}

public sealed class UgcSeasonFavoriteSectionDetailViewModel : FavoriteSectionAdapter
{
    public UgcSeasonFavoriteSectionDetailViewModel(VideoFavoriteFolder folder, IFavoriteService service) => Data = folder;

    public VideoFavoriteFolder Data { get; }
}

public sealed class PgcFavoriteSectionDetailViewModel : FavoriteSectionAdapter
{
    public PgcFavoriteSectionDetailViewModel(PgcFavoriteType type, IFavoriteService service) => Type = type;

    public PgcFavoriteType Type { get; }
}

public abstract class MessageSectionAdapter : ObservableObject, IMessageSectionDetailViewModel
{
    public IAsyncRelayCommand InitializeCommand { get; } = new AsyncRelayCommand(() => Task.CompletedTask);

    public IAsyncRelayCommand RefreshCommand => InitializeCommand;

    public int UnreadCount { get; set; }
}

public sealed class NotifyMessageSectionDetailViewModel : MessageSectionAdapter
{
    public NotifyMessageSectionDetailViewModel(NotifyMessageType type, IMessageService service) => Type = type;

    public NotifyMessageType Type { get; }
}

public sealed class ChatMessageSectionDetailViewModel(ChatSession session) : MessageSectionAdapter
{
    public ChatSession Data { get; } = session;
}
