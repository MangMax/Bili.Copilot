// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using Richasy.BiliKernel.Models.Base;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.ViewModels.Core;

public sealed partial class VideoConnectorViewModel
{
    public event EventHandler<PlaylistInitializedEventArgs> PlaylistInitialized;
    public event EventHandler<MediaSnapshot> NewMediaRequest;
    public event EventHandler RequestOpenExtraPanel;
    public event EventHandler<PlayerInformationUpdatedEventArgs> PropertiesUpdated;

    private readonly CommentMainViewModel _comments;
    private MediaSnapshot _snapshot;
    internal VideoPlayerView _view;
    internal VideoPart? _part;

    /// <summary>
    /// 当前分 P 的 cid；尚未选择分 P 时为空.
    /// </summary>
    internal string? CurrentPartId => _part?.Identifier.Id;

    /// <summary>
    /// 区块加载完成.
    /// </summary>
    public event EventHandler SectionInitialized;

    [ObservableProperty]
    public partial Uri? Cover { get; set; }

    [ObservableProperty]
    public partial string? Title { get; set; }

    [ObservableProperty]
    public partial string? Subtitle { get; set; }

    [ObservableProperty]
    public partial string? Description { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    public partial bool IsMyVideo { get; set; }

    [ObservableProperty]
    public partial string? UpName { get; set; }

    [ObservableProperty]
    public partial Uri? UpAvatar { get; set; }

    /// <summary>
    /// 联合投稿时除主投稿人以外的合作者，用于头像名称列表.
    /// </summary>
    [ObservableProperty]
    public partial List<VideoCollaboratorViewModel>? Collaborators { get; set; }

    /// <summary>
    /// 是否需要在信息区展示合作投稿人列表.
    /// </summary>
    [ObservableProperty]
    public partial bool HasCollaborators { get; set; }

    [ObservableProperty]
    public partial string? PublishRelativeTime { get; set; }

    [ObservableProperty]
    public partial bool IsFollow { get; set; }

    [ObservableProperty]
    public partial double PlayCount { get; set; }

    [ObservableProperty]
    public partial double DanmakuCount { get; set; }

    [ObservableProperty]
    public partial double CommentCount { get; set; }

    [ObservableProperty]
    public partial double LikeCount { get; set; }

    [ObservableProperty]
    public partial double CoinCount { get; set; }

    [ObservableProperty]
    public partial double FavoriteCount { get; set; }

    [ObservableProperty]
    public partial string? OnlineCountText { get; set; }

    [ObservableProperty]
    public partial string? AvId { get; set; }

    [ObservableProperty]
    public partial string? BvId { get; set; }

    [ObservableProperty]
    public partial bool IsLiked { get; set; }

    [ObservableProperty]
    public partial bool IsCoined { get; set; }

    [ObservableProperty]
    public partial bool IsFavorited { get; set; }

    [ObservableProperty]
    public partial bool IsCoinAlsoLike { get; set; }

    [ObservableProperty]
    public partial bool IsPrivatePlay { get; set; }

    [ObservableProperty]
    public partial bool IsInteractionVideo { get; set; }

    [ObservableProperty]
    public partial List<BiliTag>? Tags { get; set; }

    [ObservableProperty]
    public partial List<PlayerFavoriteFolderViewModel>? FavoriteFolders { get; set; }

    [ObservableProperty]
    public partial IPlayerSectionDetailViewModel? SelectedSection { get; set; }

    internal int ListeningPartDuration => _part?.Duration ?? 0;

    internal bool HasMultipleParts => _view?.Parts?.Count > 1;

    internal string? ListeningPartTitle
    {
        get
        {
            if (_view?.Parts?.Count is not > 1 || _part is not { } part)
            {
                return null;
            }

            var name = part.Identifier.Title?.Trim();
            return string.IsNullOrEmpty(name) || string.Equals(name, _view.Information.Identifier.Title?.Trim(), StringComparison.Ordinal)
                ? $"P{part.Index}"
                : $"P{part.Index} {name}";
        }
    }

    // PropertiesUpdated precedes InitializeView, so UpName may still belong to the last video.
    internal string? ListeningAuthor => _view?.Information.Publisher?.User.Name;

    public IPlayerSectionDetailViewModel? ListeningQueue =>
        Sections?.FirstOrDefault(p => p is VideoPlayerPartSectionDetailViewModel)
        ?? Sections?.FirstOrDefault(p => p is VideoPlayerPlaylistSectionDetailViewModel)
        ?? Sections?.FirstOrDefault(p => p is VideoPlayerSeasonSectionDetailViewModel);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ListeningQueue))]
    public partial List<IPlayerSectionDetailViewModel>? Sections { get; set; }

    [ObservableProperty]
    public partial bool IsAISectionPanelVisible { get; set; }

    [ObservableProperty]
    public partial bool IsAISectionPanelLoaded { get; set; }

    /// <summary>
    /// 下载视图模型.
    /// </summary>
    public DownloadViewModel Downloader { get; }

    /// <summary>
    /// AI 视图模型.
    /// </summary>
    public AIViewModel AI { get; }

    /// <summary>
    /// 播放视图模型.
    /// </summary>
    public PlayerViewModel Parent { get; set; }
}
