// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Extensions;
using BiliCopilot.UI.PlaybackRouting;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Toolkits;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Authorization;
using Richasy.BiliKernel.Bili.Media;
using Richasy.BiliKernel.Models.Media;
using Richasy.MpvKernel.Core.Models;
using Richasy.MpvKernel.Player;
using Richasy.MpvKernel.Player.Models;

namespace BiliCopilot.UI.Resolvers;

internal sealed partial class VideoMediaSourceResolver(IPlayerService playerService, IBiliCookiesResolver cookiesResolver, IBiliTokenResolver tokenResolver,
    ILogger<VideoMediaSourceResolver> logger) : MediaSourceResolverBase, IAdaptiveQualityResolver
{
    private MediaSnapshot _snapshot;
    private VideoPart _part;
    private Task? _loadTask;
    private CancellationTokenSource? _initCts;
    private DashMediaInformation? _playbackInfo;
    private int _sourceGeneration;
    private int? _requiredQuality;
    private int? _selectedQuality;
    private string? _selectedCodec;
    private string? _codec;
    private string? _previousVideoHost;
    private string? _previousAudioHost;
    private string? _videoHost;
    private string? _audioHost;

    /// <inheritdoc/>
    public Func<IReadOnlyList<AdaptiveQualityCandidate>, int, double, int?>? AdaptiveStartQualityProvider { get; set; }

    // 无缝目标的候选缓存：构建与采纳之间状态不能重排，避免候选表漂移。
    private (int Quality, DashSegmentInformation Segment, IReadOnlyList<StreamCandidate> Candidates)? _seamlessCache;

    internal bool IsPreviewPlayback => _playbackInfo?.IsPreview == true;

    internal bool HasPreviewSource => _playbackInfo?.PreviewUrls is { Count: > 0 }
        || _playbackInfo?.Videos is { Count: > 0 };

    public void Initialize(MediaSnapshot snapshot, VideoPart part)
    {
        _sourceGeneration++;
        _requiredQuality = _selectedQuality = null;
        _selectedCodec = null;
        _codec = null;
        _previousVideoHost = _previousAudioHost = _videoHost = _audioHost = null;
        ResetStreamSelection();
        _snapshot = snapshot;
        _part = part;
        _playbackInfo = default;
        _loadTask = null;
        _initCts?.Cancel();
    }

    internal void ResetSnapshot(MediaSnapshot snapshot)
    {
        _sourceGeneration++;
        _snapshot = snapshot;
    }

    /// <inheritdoc/>
    IReadOnlyList<AdaptiveQualityCandidate> IAdaptiveQualityResolver.GetAdaptiveCandidates()
        => AdaptiveQualitySelection.BuildCandidates(GetEntitledFormats(), _playbackInfo?.Videos, _codec ?? AppToolkit.GetPreferCodecId());

    /// <summary>账号权益过滤后的清晰度表：UP 主本人可见未解锁清晰度，与手动选择的过滤同一来源。</summary>
    private IReadOnlyList<PlayerFormatInformation> GetEntitledFormats()
    {
        var formats = _playbackInfo?.Formats;
        if (formats is null || formats.Count == 0)
        {
            return [];
        }

        var isVideoAuthor = tokenResolver.GetToken() is { UserId: > 0 } token
            && _snapshot.Video.Publisher?.User?.Id == token.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var entitled = new List<PlayerFormatInformation>(formats.Count);
        foreach (var format in formats)
        {
            if (isVideoAuthor || new ViewModels.Items.SourceItemViewModel(format, default).IsEnabled)
            {
                entitled.Add(format);
            }
        }

        return entitled;
    }

    /// <inheritdoc/>
    public MpvSeamlessTarget? BuildSeamlessVideoTarget(int quality)
    {
        var segments = _playbackInfo?.Videos;
        var segment = AdaptiveQualitySelection.SelectVideoSegment(segments, quality, _codec ?? AppToolkit.GetPreferCodecId());
        if (segment is null || string.IsNullOrEmpty(segment.Initialization) || string.IsNullOrEmpty(segment.IndexRange))
        {
            return null;
        }

        var preference = PlaybackRouteSettings.ReadPreference();
        var withoutP2P = SettingsToolkit.ReadLocalSetting(SettingNames.PlayWithoutP2P, false);
        if (SelectSeamlessCandidates(segment, preference, withoutP2P) is not { } selection)
        {
            return null;
        }

        var cookies = cookiesResolver.GetCookieString();
        var headers = new Dictionary<string, string>(InternalHttpExtensions.CreateVideoPlaybackHeaders(cookies), StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = InternalHttpExtensions.VideoUserAgent,
        };
        var audioId = _playbackInfo?.Audios?.Max(p => Convert.ToInt32(p.Id)) ?? 0;
        var restrictions = AdaptiveQualitySelection.GetRestrictions(quality, isHdr: false,
            AdaptiveQualitySelection.IsDolbyAudioId(audioId), AdaptiveQualitySelection.IsHiResAudioId(audioId), segment.Codecs);
        var target = AdaptiveQualitySelection.BuildSeamlessTarget(segment, selection.Upstreams, selection.Current, headers,
            _snapshot.Video.Identifier.Title, restrictions);
        if (target is null)
        {
            return null;
        }

        _seamlessCache = (quality, segment, selection.Candidates);
        return target;
    }

    /// <inheritdoc/>
    public void AdoptSeamlessVideoStream(int quality)
    {
        var cached = _seamlessCache;
        _seamlessCache = null;
        var (segment, candidates) = cached is { } cache && cache.Quality == quality
            ? (cache.Segment, cache.Candidates)
            : (AdaptiveQualitySelection.SelectVideoSegment(_playbackInfo?.Videos, quality, _codec ?? AppToolkit.GetPreferCodecId()),
                (IReadOnlyList<StreamCandidate>?)null);
        if (segment is null)
        {
            return;
        }

        if (candidates is null)
        {
            var preference = PlaybackRouteSettings.ReadPreference();
            var withoutP2P = SettingsToolkit.ReadLocalSetting(SettingNames.PlayWithoutP2P, false);
            if (SelectSeamlessCandidates(segment, preference, withoutP2P) is not { } selection)
            {
                return;
            }

            candidates = selection.Candidates;
        }

        if (AdoptSeamlessVideoSelection(segment, candidates, quality) is { } current)
        {
            _selectedQuality = quality;
            _selectedCodec = segment.Codecs;
            _videoHost = new Uri(current.Url).Host;
        }
    }

    internal PlayerFormatInformation? GetCurrentFormat()
    {
        // 作者例外：UP 主本人可以看到未解锁清晰度，其他人只看已解锁的。
        var isVideoAuthor = tokenResolver.GetToken() is { UserId: > 0 } token
            && _snapshot.Video.Publisher?.User?.Id == token.UserId.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var selection = QualitySelectionAdapter.SelectFormat(
            _requiredQuality is { } quality ? _playbackInfo?.Formats?.Where(p => p.Quality == quality).ToList() : _playbackInfo?.Formats,
            isVideoAuthor ? QualityEntitlement.VideoAuthor : QualityEntitlement.Standard,
            _snapshot.PreferQuality,
            SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.PreferQuality, PreferQualityType.Auto),
            SettingsToolkit.ReadLocalSetting(SettingNames.LastSelectedVideoQuality, 0));
        if (!selection.HasSelection)
        {
            // 规格要求把“不可用原因”留给排查：这里只记录，不改变选择行为。
            logger.LogWarning("未能选择清晰度（{Title}）：{Reason}", _snapshot.Video.Identifier.Title, selection.Reason);
        }

        return selection.Format;
    }

    public override async Task<MpvMediaSource> RefreshSourceAsync(CancellationToken cancellationToken)
    {
        var quality = GetAdaptiveTargetQuality() ?? _selectedQuality ?? GetCurrentFormat()?.Quality
            ?? throw new InvalidOperationException("当前清晰度不可用，无法刷新播放。");
        var generation = ++_sourceGeneration;
        _initCts?.Cancel();
        // A private request keeps the current playable cache intact on failure.
        var fresh = new VideoMediaSourceResolver(playerService, cookiesResolver, tokenResolver, logger);
        fresh.Initialize(_snapshot, _part);
        fresh.WindowHandle = WindowHandle;
        fresh._requiredQuality = quality;
        fresh._codec = _selectedCodec ?? AppToolkit.GetPreferCodecId();
        fresh._previousVideoHost = _videoHost;
        fresh._previousAudioHost = _audioHost;
        // 同一媒体的重载绕开已失败的地址：克隆继承已试表，排序从一开始就避开它们。
        CopyTriedStreamUrlsTo(fresh);
        CopyAdaptiveTargetTo(fresh);
        try
        {
            var source = await fresh.GetSourceAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (generation != _sourceGeneration)
            {
                throw new OperationCanceledException();
            }

            _playbackInfo = fresh._playbackInfo;
            _previousVideoHost = fresh._previousVideoHost;
            _previousAudioHost = fresh._previousAudioHost;
            _videoHost = fresh._videoHost;
            _audioHost = fresh._audioHost;
            AdoptStreamSelectionFrom(fresh);
            return source;
        }
        finally
        {
            fresh._sourceGeneration++;
            fresh._initCts?.Cancel();
            fresh._initCts?.Dispose();
        }
    }

    public override IMpvMediaSourceResolver Clone() => throw new NotImplementedException();

    public override async Task<MpvMediaSource> GetSourceAsync()
    {
        var publishDimensions = PublishDisplayDimensionsAsync;
        var generation = _sourceGeneration;
        var volume = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.PlayerVolume, 100d);
        var speed = SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.PlayerSpeed, 1d);
        var cookies = cookiesResolver.GetCookieString();

        var options = new MpvPlayOptions
        {
            WindowHandle = WindowHandle,
            InitialVolume = volume,
            InitialSpeed = speed,
            UserAgent = InternalHttpExtensions.VideoUserAgent,
            HttpHeaders = InternalHttpExtensions.CreateVideoPlaybackHeaders(cookies),
            EnableCookies = true,
            MediaName = _snapshot.Video.Identifier.Title,
        };

        await LoadMediaInfoAsync();
        if (generation != _sourceGeneration)
        {
            throw new OperationCanceledException();
        }

        if (_playbackInfo?.PreviewUrls?.FirstOrDefault() is { } previewUrl)
        {
            // 试看源没有候选表：单地址仍走中转（打开失败/超时由策略在原地址上重试），
            // 但中转不可用时按内核语义静默回退直放。
            return new MpvMediaSource(previewUrl, _snapshot.Video.Identifier.Id, _snapshot.Video.Identifier.Title, options)
            {
                Relay = CreateRelaySourceForPreview(previewUrl, cookies),
            };
        }

        var (videoUrl, audioUrl, selectedVideo) = GetPlayUrls();
        var fileUrl = string.Empty;
        if (!string.IsNullOrEmpty(videoUrl))
        {
            fileUrl = videoUrl;
            if (!string.IsNullOrEmpty(audioUrl))
            {
                options.AudioTracks ??= [];
                options.AudioTracks.Add(audioUrl);
            }
        }
        else if (!string.IsNullOrEmpty(audioUrl))
        {
            fileUrl = audioUrl;
        }

        // Use the exact selected stream for this part/episode, never the first part
        // of the overall video or a coarse aspect-ratio category.
        if (publishDimensions is not null && selectedVideo is not null && !string.IsNullOrEmpty(videoUrl))
        {
            await publishDimensions(selectedVideo.Width, selectedVideo.Height);
        }

        return new MpvMediaSource(fileUrl, _snapshot.Video.Identifier.Id, _snapshot.Video.Identifier.Title, options)
        {
            Relay = CreateRelaySource(InternalHttpExtensions.VideoUserAgent, options.HttpHeaders ?? new Dictionary<string, string>(), logger),
        };
    }

    private MpvRelaySource? CreateRelaySourceForPreview(string previewUrl, string cookies)
    {
        if (!Richasy.MpvKernel.Relay.RelayUpstream.IsSupported(previewUrl))
        {
            return null;
        }

        var headers = new Dictionary<string, string>(InternalHttpExtensions.CreateVideoPlaybackHeaders(cookies), StringComparer.OrdinalIgnoreCase)
        {
            ["User-Agent"] = InternalHttpExtensions.VideoUserAgent,
        };
        return new MpvRelaySource
        {
            Video = new(new Richasy.MpvKernel.Relay.RelayUpstream[] { new(previewUrl, CdnHost.Classify(previewUrl)) }),
            Headers = headers,
        };
    }

    public async Task<List<PlayerFormatInformation>?> GetSourcesAsync()
    {
        await LoadMediaInfoAsync();
        return _playbackInfo?.PreviewUrls is { Count: > 0 } ? null : _playbackInfo?.Formats?.ToList();
    }

    /// <summary>
    /// 获取视频章节列表.
    /// </summary>
    /// <returns>章节列表，视频未标记章节时为空.</returns>
    /// <remarks>
    /// 数据来自播放接口的 view_points 字段（由 UP 主在 B 站上标记），
    /// 与容器内嵌章节无关，因此 B 站的 DASH 流也能拿到.
    /// </remarks>
    internal async Task<List<VideoChapter>> GetChaptersAsync()
    {
        if (_snapshot is null || _part is null)
        {
            return [];
        }

        try
        {
            var chapters = await playerService.GetVideoChaptersAsync(
                _snapshot.Video.Identifier,
                Convert.ToInt64(_part.Identifier.Id));
            return chapters is null ? [] : [.. chapters];
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "获取章节信息失败，将不展示分段进度.");
            return [];
        }
    }

    internal async Task LoadMediaInfoAsync()
    {
        if (_snapshot is null || _part is null)
        {
            throw new InvalidOperationException("必须先初始化媒体信息.");
        }

        if (_playbackInfo is not null)
        {
            return;
        }

        var generation = _sourceGeneration;
        _loadTask ??= LoadPlaybackInfoAsync();
        try
        {
#pragma warning disable VSTHRD003 // This resolver owns the asynchronous request.
            await _loadTask;
#pragma warning restore VSTHRD003
        }
        catch
        {
            if (generation == _sourceGeneration)
            {
                _loadTask = null;
            }

            throw;
        }
    }

    private async Task LoadPlaybackInfoAsync()
    {
        var generation = _sourceGeneration;
        _initCts = new CancellationTokenSource();
        var information = await playerService.GetVideoPlayDetailAsync(_snapshot.Video.Identifier, Convert.ToInt64(_part.Identifier.Id), _initCts.Token);
        if (generation != _sourceGeneration)
        {
            throw new OperationCanceledException();
        }

        _playbackInfo = information;
    }

    private (string? video, string? audio, DashSegmentInformation? selectedVideo) GetPlayUrls()
    {
        var videoSegments = _playbackInfo.Videos;
        var audioSegments = _playbackInfo.Audios;
        var maxAudioQuality = audioSegments?.Max(p => Convert.ToInt32(p.Id));
        var preferCodec = _codec ?? AppToolkit.GetPreferCodecId();
        var audioBandwidth = audioSegments?.FirstOrDefault(p => p.Id == maxAudioQuality.ToString())?.Bandwidth ?? 0;

        // 自适应清晰度（#264）：已记录的自适应档位钉住本次取源，
        // 否则在「自动」偏好且无手动指定时询问宿主的四维决策；两者都不写上次清晰度。
        var adaptiveQuality = ResolveAdaptiveQuality(audioBandwidth);
        var selectedFormat = adaptiveQuality is { } target
            ? _playbackInfo.Formats?.FirstOrDefault(p => p.Quality == target) ?? GetCurrentFormat()
            : GetCurrentFormat();
        if (selectedFormat is null)
        {
            throw new InvalidCastException("无法获取到有效的播放地址");
        }

        var vSeg = videoSegments?.FirstOrDefault(p => p.Id == selectedFormat.Quality.ToString() && p.Codecs.Contains(preferCodec))
            ?? videoSegments?.FirstOrDefault(p => p.Id == selectedFormat.Quality.ToString());
        if (_requiredQuality.HasValue && (vSeg is null || !vSeg.Codecs.Contains(preferCodec)))
        {
            throw new InvalidOperationException("当前清晰度或编码已不可用，请重新选择清晰度。");
        }

        var aSeg = audioSegments?.FirstOrDefault(p => p.Id == maxAudioQuality.ToString());

        var preference = PlaybackRouteSettings.ReadPreference();
        var withoutP2P = SettingsToolkit.ReadLocalSetting(SettingNames.PlayWithoutP2P, false);
        // 排序与手动单选一致，但产出完整候选表：第一候选即手动选择会选中的地址，
        // 后续候选供内核中转自动换节点；已试过的地址从头就被绕开。
        var videoUrl = SelectStreamUrl(PlaybackStreamKind.Video, vSeg?.BaseUrl, vSeg?.BackupUrls, preference, withoutP2P, _previousVideoHost);
        var audioUrl = SelectStreamUrl(PlaybackStreamKind.Audio, aSeg?.BaseUrl, aSeg?.BackupUrls, preference, withoutP2P, _previousAudioHost);
        PublishStreamSelection(selectedFormat.Quality, vSeg?.Bandwidth ?? 0, aSeg?.Bandwidth ?? 0);

        if (!adaptiveQuality.HasValue)
        {
            SettingsToolkit.WriteLocalSetting(SettingNames.LastSelectedVideoQuality, selectedFormat.Quality);
        }

        if (_requiredQuality.HasValue && string.IsNullOrEmpty(videoUrl))
        {
            throw new InvalidOperationException("当前清晰度已不可用，请重新选择清晰度。");
        }

        _selectedQuality = selectedFormat.Quality;
        _selectedCodec = vSeg?.Codecs;
        _videoHost = videoUrl is null ? null : new Uri(videoUrl).Host;
        _audioHost = audioUrl is null ? null : new Uri(audioUrl).Host;
        return (videoUrl, audioUrl, vSeg);
    }

    /// <summary>
    /// 自适应档位的取源内解析：已生效/钉住的档位直接采用；
    /// 起播在「自动」偏好、无手动指定、无强制档位且非试看时询问宿主四维决策。
    /// 任何一条不满足返回 null，按既有偏好规则选择。
    /// </summary>
    private int? ResolveAdaptiveQuality(int audioBandwidth)
    {
        if (GetAdaptiveTargetQuality() is { } pinned)
        {
            return pinned;
        }

        if (AdaptiveStartQualityProvider is not { } provider
            || SettingsToolkit.ReadLocalSetting(SettingNames.PreferQuality, PreferQualityType.Auto) != PreferQualityType.Auto
            || _snapshot.PreferQuality is > 0
            || _requiredQuality.HasValue
            || IsPreviewPlayback)
        {
            return null;
        }

        var speed = SettingsToolkit.ReadLocalSetting(SettingNames.PlayerSpeed, 1d);
        return provider(((IAdaptiveQualityResolver)this).GetAdaptiveCandidates(), audioBandwidth, speed);
    }
}
