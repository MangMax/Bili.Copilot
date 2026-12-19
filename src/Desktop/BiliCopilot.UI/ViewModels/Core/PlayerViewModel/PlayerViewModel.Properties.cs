// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Live;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Items;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using Richasy.BiliKernel.Models.Media;
using Richasy.MpvKernel.Core;
using Richasy.MpvKernel.Core.Models;
using Richasy.MpvKernel.Player;
using Richasy.WinUIKernel.Share.Toolkits;
using System.Collections.ObjectModel;
using Windows.Media;

namespace BiliCopilot.UI.ViewModels.Core;

/// <summary>
/// 播放器视图模型.
/// </summary>
public sealed partial class PlayerViewModel
{
    private MediaSnapshot _snapshot;
    private MediaSourceResolverBase? _sourceResolver;
    private IMpvMediaHistoryResolver? _historyResolver;
    private bool _uiElementSetted;
    private bool _isDanmakuInitialized;
    private bool _isChapterInitialized;
    private double _lastSpeed;
    private double? _continuePosition;
    private Windows.Media.Playback.MediaPlayer? _nativeMp;
    private SystemMediaTransportControls? _smtc;
    private double _verticalSubtitlePosition = 100;
    private double _horizontalSubtitlePosition = 100;
    private bool _isRightKeyTripleSpeed;
    private DispatcherQueueTimer? _rightKeyLongPressTimer;
    private DispatcherQueueTimer? _tripleTimer;
    private DispatcherQueueTimer? _volumeCommitTimer;
    private readonly VolumeCommitTracker _volumeCommitTracker = new();
    private DateTimeOffset _lastPlayNextOrPrevTime = DateTimeOffset.MinValue;

    private const int RightKeyLongPressDelay = 500;
    private const int VolumeCommitDelay = 500;
    private bool _isRightKeyDown;
    private bool _isTlsFailed;
    private bool _isBroken;
    private bool _liveProfileApplied;

    public event EventHandler<string> WarningOccurred;
    public event EventHandler ChapterInitialized;
    public event EventHandler<double> ProgressChanged;
    public event EventHandler<MpvCacheStateEventArgs> CacheStateChanged;
    public event EventHandler RequestShowNextTip;
    public event EventHandler RequestHideNextTip;
    public event EventHandler RequestShowSponsorBlockTip;
    public event EventHandler RequestHideSponsorBlockTip;

    public MpvClient? Client { get; private set; }

    public PlayerWindow? Window { get; private set; }

    public bool IsNextTipShown { get; set; }

    public bool IsNextTipShownInThisMedia { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaybackLoading), nameof(IsListeningBusy))]
    public partial MpvPlayer Player { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackHeaderTitle))]
    public partial string? Title { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlaybackHeaderTitle))]
    public partial string? PlaybackAccount { get; set; }

    public string? PlaybackHeaderTitle
    {
        get
        {
            var label = IsAudioOnly ? ResourceToolkit.GetLocalizedString(StringNames.ListeningMode) : Title;
            return PlaybackAccount is null ? label
                : string.Format(ResourceToolkit.GetLocalizedString(StringNames.PlaybackAccountTitle), label, PlaybackAccount);
        }
    }

    [ObservableProperty]
    public partial string? PositionText { get; set; }

    [ObservableProperty]
    public partial string? DurationText { get; set; }

    [ObservableProperty]
    public partial bool IsBlackBackgroundVisible { get; set; } = true;

    [ObservableProperty]
    public partial bool IsControlsVisible { get; set; }

    [ObservableProperty]
    public partial bool IsTouchControlsVisible { get; set; }

    [ObservableProperty]
    public partial double CurrentVolume { get; set; }

    [ObservableProperty]
    public partial double PreviewPosition { get; set; }

    [ObservableProperty]
    public partial bool IsProgressChanging { get; set; }

    [ObservableProperty]
    public partial bool IsPreviewProgressChanging { get; set; }

    [ObservableProperty]
    public partial bool IsVolumeChanging { get; set; }

    [ObservableProperty]
    public partial bool IsSpeedChanging { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectVideoSource))]
    public partial bool IsSourceSelectable { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the current stream contains only the audio track.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanSelectVideoSource))]
    [NotifyPropertyChangedFor(nameof(PlaybackHeaderTitle))]
    [NotifyPropertyChangedFor(nameof(IsListeningBusy))]
    public partial bool IsAudioOnly { get; set; }

    [ObservableProperty]
    public partial bool IsListeningQueueOpen { get; set; }

    [ObservableProperty]
    internal partial bool IsListeningCollapsed { get; set; }

    [ObservableProperty]
    public partial int ListeningPartDuration { get; set; }

    public bool CanSelectVideoSource => IsSourceSelectable && !IsAudioOnly;

    [ObservableProperty]
    public partial Uri? ListeningCover { get; set; }

    public bool CanListen => _sourceResolver is DashMediaSourceResolver { CanListen: true };

    private PlayerInformationUpdatedEventArgs? _mediaMetadata;

    [ObservableProperty]
    public partial string? ListeningPartTitle { get; set; }

    [ObservableProperty]
    public partial string? ListeningSubtitle { get; set; }

    [ObservableProperty]
    public partial string? ListeningAuthor { get; set; }

    [ObservableProperty]
    public partial bool IsSubtitleEmpty { get; set; }

    /// <summary>
    /// 字幕菜单当前是否处于第二层（参数页）。
    /// 关闭菜单时复位，保证下次打开从第一层开始。
    /// </summary>
    [ObservableProperty]
    public partial bool IsSubtitleParameterVisible { get; set; }

    [ObservableProperty]
    public partial string? CacheSpeedText { get; set; }

    [ObservableProperty]
    public partial IPlayerConnectorViewModel? Connector { get; set; }

    /// <summary>
    /// Gets 当前直播连接器；视频/PGC 时为 <c>null</c>，供标题栏的画质/线路选择绑定。
    /// </summary>
    public LiveConnectorViewModel? LiveConnector => Connector as LiveConnectorViewModel;

    partial void OnConnectorChanged(IPlayerConnectorViewModel? value)
        => OnPropertyChanged(nameof(LiveConnector));

    [ObservableProperty]
    public partial bool IsPrevButtonEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsNextButtonEnabled { get; set; }

    [ObservableProperty]
    public partial string? PrevButtonToolTip { get; set; }

    [ObservableProperty]
    public partial string? NextButtonToolTip { get; set; }

    [ObservableProperty]
    public partial bool IsVideoNavigationAvailable { get; private set; }

    [ObservableProperty]
    public partial bool IsExtraPanelVisible { get; set; }

    [ObservableProperty]
    public partial bool IsHoldingSpeedChanging { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPlaybackLoading), nameof(PlaybackLoadingText), nameof(IsListeningBusy))]
    public partial bool IsConnecting { get; set; }

    public bool IsPlaybackLoading => IsConnecting || Player?.IsLoading == true;

    private DispatcherQueueTimer? _listeningStartTimer;

    public bool IsListeningBusy => IsAudioOnly && string.IsNullOrEmpty(ErrorMessage)
        && (IsPlaybackLoading || Player?.IsBuffering == true || _listeningStartTimer is not null);

    public string PlaybackLoadingText => ResourceToolkit.GetLocalizedString(IsConnecting ? StringNames.Connecting : StringNames.Loading);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsListeningBusy))]
    public partial string? ErrorMessage { get; set; }

    [ObservableProperty]
    public partial bool IsDanmakuEnabled { get; set; }

    [ObservableProperty]
    public partial bool IsDanmakuControlVisible { get; set; }

    [ObservableProperty]
    public partial bool IsDanmakuLoading { get; set; }

    [ObservableProperty]
    public partial SourceItemViewModel? SelectedSource { get; set; }

    [ObservableProperty]
    public partial string? BackwardTip { get; set; }

    [ObservableProperty]
    public partial string? ForwardTip { get; set; }

    [ObservableProperty]
    public partial bool UseIntegrationOperation { get; set; }

    [ObservableProperty]
    public partial bool IsVerticalScreen { get; set; }

    [ObservableProperty]
    public partial double SubtitlePosition { get; set; }

    [ObservableProperty]
    public partial double SubtitleFontSize { get; set; }

    [ObservableProperty]
    public partial string SubtitleFontFamily { get; set; }

    [ObservableProperty]
    public partial bool IsStatsOverlayShown { get; set; }

    [ObservableProperty]
    public partial double SubtitleDelaySeconds { get; set; }

    [ObservableProperty]
    public partial bool IsBottomProgressBarVisible { get; set; }

    [ObservableProperty]
    public partial bool IsChapterVisible { get; set; }

    /// <summary>
    /// 当前视频是否存在可展示的章节列表.
    /// </summary>
    [ObservableProperty]
    public partial bool IsChapterListAvailable { get; set; }

    /// <summary>
    /// 章节列表提示文本.
    /// </summary>
    public string ChapterListToolTip => ResourceToolkit.GetLocalizedString(StringNames.ChapterList);

    [ObservableProperty]
    public partial bool IsSubtitleEnabled { get; set; } = true;

    [ObservableProperty]
    public partial double MaxVolume { get; set; }

    [ObservableProperty]
    public partial bool IsEnd { get; set; }

    [ObservableProperty]
    public partial bool UsingPanscan { get; set; }

    [ObservableProperty]
    public partial bool IsTopMost { get; set; }

    [ObservableProperty]
    public partial bool IsWindowDeactivated { get; set; }

    [ObservableProperty]
    public partial bool IsMute { get; set; }

    [ObservableProperty]
    public partial string? SponsorBlockTipText { get; set; }

    [ObservableProperty]
    public partial Anime4KMode Anime4KMode { get; set; }

    [ObservableProperty]
    public partial ArtCNNMode ArtCNNMode { get; set; }

    [ObservableProperty]
    public partial Nnedi3Mode Nnedi3Mode { get; set; }

    [ObservableProperty]
    public partial RavuMode RavuMode { get; set; }

    [ObservableProperty]
    public partial VsrScale VsrScale { get; set; }

    [ObservableProperty]
    public partial bool HasNvidiaGpu { get; set; }

    [ObservableProperty]
    public partial bool IsClearShaderEnabled { get; set; }

    /// <summary>
    /// Gets 当前媒体的直播能力集合；时间轴相关的守卫一律读这里的标志位，
    /// 而不是各自再写一遍"是不是直播"。
    /// </summary>
    /// <remarks>
    /// 唯一判定来源是 <see cref="Live.LiveModePolicy"/>。仍有少量按 <see cref="IsLive"/>
    /// 分支的地方（键盘/快捷键、错误恢复、窗口标题、媒体源类型），它们判断的是"直播这一媒体事实"
    /// 而不是某项时间轴能力，因此保留 <see cref="IsLive"/>。
    /// </remarks>
    public LiveModeCapabilities LiveCapabilities => LiveModePolicy.For(CurrentMediaType);

    /// <summary>
    /// Gets a value indicating whether 当前媒体是否为直播；直接由 <see cref="LiveModePolicy"/> 推导，
    /// 不再单独维护一个布尔字段。
    /// </summary>
    public bool IsLive => LiveModePolicy.IsLive(CurrentMediaType);

    public bool IsDownloadedPlayback => CurrentMediaType == BiliMediaType.Downloaded;

    private BiliMediaType CurrentMediaType => _snapshot?.Type ?? BiliMediaType.Video;

    /// <summary>
    /// Gets a value indicating whether 是否显示进度条（直播不上报进度）.
    /// </summary>
    public bool IsProgressBarVisible => LiveCapabilities.ReportsProgress;

    /// <summary>
    /// Gets 是否显示可跳转的时间轴。直播只有已播时长，不进入章节/进度条逻辑。
    /// </summary>
    public bool IsTimelineProgressVisible => !IsLive && IsProgressBarVisible;

    /// <summary>
    /// Gets 是否显示进度区域：点播按原规则，直播始终显示静态时间轴。
    /// </summary>
    public bool IsProgressPanelVisible => IsLive || IsProgressBarVisible;

    /// <summary>
    /// Gets a value indicating whether 是否允许跳转/倍速（直播没有时间轴）.
    /// </summary>
    public bool IsSeekAvailable => LiveCapabilities.SupportsTimeline;

    public bool IsTouching { get; set; }

    public bool IsPopupVisible { get; set; }

    public DateTimeOffset? LastVolumeChangingTime { get; set; }

    public DateTimeOffset? LastProgressChangingTime { get; set; }

    public DateTimeOffset? LastSpeedChangingTime { get; set; }

    public DanmakuRenderViewModel Danmaku { get; } = new();

    public DanmakuSendViewModel DanmakuSend { get; } = danmakuSend;

    public ObservableCollection<SourceItemViewModel> Sources { get; } = [];

    public ObservableCollection<SubtitleItemViewModel> Subtitles { get; } = [];

    public ObservableCollection<ChapterItemViewModel> Chapters { get; } = [];

    public ObservableCollection<SystemFont> Fonts { get; } = [];

    internal string? GetTimelineThumbnailSource()
    {
        const string endpoint = "https://api.bilibili.com/x/player/videoshot?index=1";
        if (IsDownloadedPlayback)
        {
            var path = _snapshot.LocalPath;
            return string.Equals(Path.GetExtension(path), ".mp4", StringComparison.OrdinalIgnoreCase) ? path : null;
        }

        if (Connector is VideoConnectorViewModel { BvId: { Length: > 0 } bvid, CurrentPartId: { Length: > 0 } cid })
        {
            return $"{endpoint}&bvid={Uri.EscapeDataString(bvid)}&cid={Uri.EscapeDataString(cid)}";
        }

        if (Connector is PgcConnectorViewModel { _episode: { } episode })
        {
            var aid = episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Aid);
            var part = episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Cid);
            return aid > 0 && part > 0 ? $"{endpoint}&aid={aid}&cid={part}" : null;
        }

        return null;
    }
}
