// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Richasy.BiliKernel.Bili.User;
using Richasy.BiliKernel.Models;

namespace BiliCopilot.UI.ViewModels.Components;

internal abstract class HistorySectionAdapter(ViewHistoryTabType type) : ObservableObject, IHistorySectionDetailViewModel
{
    public ViewHistoryTabType Type { get; } = type;
    public bool IsEmpty => false;
    public bool IsLoading => false;
    public IAsyncRelayCommand TryFirstLoadCommand { get; } = new AsyncRelayCommand(() => Task.CompletedTask);
    public IAsyncRelayCommand RefreshCommand { get; } = new AsyncRelayCommand(() => Task.CompletedTask);
}

internal sealed class VideoHistorySectionDetailViewModel : HistorySectionAdapter
{
    public VideoHistorySectionDetailViewModel(IViewHistoryService service) : base(ViewHistoryTabType.Video) { }
}

internal sealed class ArticleHistorySectionDetailViewModel : HistorySectionAdapter
{
    public ArticleHistorySectionDetailViewModel(IViewHistoryService service) : base(ViewHistoryTabType.Article) { }
}

internal sealed class LiveHistorySectionDetailViewModel : HistorySectionAdapter
{
    public LiveHistorySectionDetailViewModel(IViewHistoryService service) : base(ViewHistoryTabType.Live) { }
}
