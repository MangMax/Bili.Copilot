// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Extensions;
using BiliCopilot.UI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.PlaybackRouting;
using BiliCopilot.UI.Toolkits;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Bili.Authorization;
using Richasy.BiliKernel.Models.Media;
using Richasy.MpvKernel.Core.Models;
using Richasy.MpvKernel.Player;
using Richasy.MpvKernel.Player.Models;
using Richasy.MpvKernel.Relay;

namespace BiliCopilot.UI.Resolvers;

/// <summary>普通视频和番剧共用的点播取源、刷新与无缝切换流程。</summary>
internal abstract class DashMediaSourceResolver(BiliMediaType mediaType) : MediaSourceResolverBase, IAdaptiveQualityResolver
{
    protected MediaSnapshot Snapshot { get; private set; }
    internal DashMediaInformation? PlaybackInfo { get; private set; }
    protected int SourceGeneration { get; private set; }
    protected abstract IBiliCookiesResolver CookiesResolver { get; }
    protected abstract ILogger Logger { get; }

    private CancellationTokenSource? _initCts;
    private Task? _loadTask;
    private int? _requiredQuality;
    private int? _selectedQuality;
    private string? _selectedCodec;
    private string? _codec;
    private string? _previousVideoHost;
    private string? _previousAudioHost;
    private string? _videoHost;
    private string? _audioHost;
    private (int Quality, DashSegmentInformation Segment, IReadOnlyList<StreamCandidate> Candidates)? _seamlessCache;

    /// <inheritdoc cref="IAdaptiveQualityResolver.AdaptiveStartQualityProvider"/>
    public Func<IReadOnlyList<AdaptiveQualityCandidate>, int, double, int?>? AdaptiveStartQualityProvider { get; set; }

    internal bool IsPreviewPlayback => PlaybackInfo?.IsPreview == true;

    internal bool IsDashPlayback => _videoHost is not null || IsAudioOnly;

    internal bool IsAudioOnly { get; set; }

    internal bool CanListen => ListeningTrack is not null;

    private DashSegmentInformation? ListeningTrack =>
        PlaybackInfo is { IsPreview: false, Audios.Count: > 0 } info
            && (mediaType != BiliMediaType.Video || info.PreviewUrls is not { Count: > 0 })
            ? info.Audios.Where(a => PlaybackRouteSelector.SelectOrdered(a.BaseUrl, a.BackupUrls).Count > 0)
                .MaxBy(a => a.Bandwidth)
            : null;

    private (string? Id, string? Title) Media => mediaType == BiliMediaType.Video
        ? (Snapshot.Video.Identifier.Id, Snapshot.Video.Identifier.Title)
        : (Snapshot.Episode?.Identifier.Id ?? Snapshot.Season?.Identifier.Id,
           Snapshot.Episode?.Identifier.Title ?? Snapshot.Season?.Identifier.Title);

    protected abstract DashMediaSourceResolver CreateFresh();

    protected abstract Task<DashMediaInformation> FetchAsync(CancellationToken cancellationToken);

    public override IMpvMediaSourceResolver Clone() => throw new NotImplementedException();

    internal void ResetSnapshot(MediaSnapshot snapshot)
    {
        SourceGeneration++;
        Snapshot = snapshot;
    }

    protected void ResetDashState(MediaSnapshot snapshot)
    {
        ResetSnapshot(snapshot);
        IsAudioOnly = false;
        _requiredQuality = _selectedQuality = null;
        _selectedCodec = null;
        _codec = null;
        _previousVideoHost = _previousAudioHost = _videoHost = _audioHost = null;
        _seamlessCache = null;
        ResetStreamSelection();
        PlaybackInfo = default;
        _loadTask = null;
        _initCts?.Cancel();
        _initCts?.Dispose();
        _initCts = null;
    }

    internal PlayerFormatInformation? GetCurrentFormat()
    {
        var selection = QualitySelectionAdapter.SelectFormat(
            _requiredQuality is { } quality ? PlaybackInfo?.Formats?.Where(p => p.Quality == quality).ToList() : PlaybackInfo?.Formats,
            IsUploader ? QualityEntitlement.VideoAuthor : QualityEntitlement.Standard,
            Snapshot.PreferQuality,
            SettingsToolkit.ReadLocalSetting(SettingNames.PreferQuality, PreferQualityType.Auto),
            SettingsToolkit.ReadLocalSetting(SettingNames.LastSelectedVideoQuality, 0));
        if (!selection.HasSelection)
        {
            Logger.LogWarning("未能选择清晰度（{Title}）：{Reason}", Media.Title, selection.Reason);
        }

        return selection.Format;
    }

    public override async Task<MpvMediaSource> RefreshSourceAsync(CancellationToken cancellationToken)
    {
        var result = await PrepareRefreshAsync(IsAudioOnly, cancellationToken);
        result.Commit();
        return result.Source;
    }

    // A mode switch is committed only after mpv confirms the new load. Until then the
    // current resolver still describes the playing streams, including the relay routes.
    internal async Task<(MpvMediaSource Source, Action Commit)> PrepareRefreshAsync(bool audioOnly, CancellationToken cancellationToken)
    {
        var quality = GetAdaptiveTargetQuality() ?? _selectedQuality ?? GetCurrentFormat()?.Quality;
        if (quality is null && !audioOnly && !IsAudioOnly)
        {
            throw new InvalidOperationException("当前清晰度不可用，无法刷新播放。");
        }
        var generation = ++SourceGeneration;
        _initCts?.Cancel();
        // 刷新成功后才替换当前可播放的缓存。
        var fresh = CreateFresh();
        fresh.WindowHandle = WindowHandle;
        fresh.IsAudioOnly = audioOnly;
        fresh._requiredQuality = quality;
        fresh._codec = _selectedCodec ?? AppToolkit.GetPreferCodecId();
        fresh._previousVideoHost = _videoHost;
        fresh._previousAudioHost = _audioHost;
        CopyStreamSelectionTo(fresh);
        try
        {
            var source = await fresh.GetSourceAsync().WaitAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (generation != SourceGeneration)
            {
                throw new OperationCanceledException();
            }

            if (audioOnly != fresh.IsAudioOnly)
            {
                throw new InvalidOperationException(ResourceToolkit.GetLocalizedString(StringNames.ListeningAudioUnavailable));
            }

            return (source, () =>
            {
                if (generation != SourceGeneration)
                {
                    return;
                }

                PlaybackInfo = fresh.PlaybackInfo;
                IsAudioOnly = audioOnly;
                _previousVideoHost = fresh._previousVideoHost;
                _previousAudioHost = fresh._previousAudioHost;
                _videoHost = fresh._videoHost;
                _audioHost = fresh._audioHost;
                AdoptStreamSelectionFrom(fresh);
            });
        }
        finally
        {
            fresh.SourceGeneration++;
            fresh._initCts?.Cancel();
            fresh._initCts?.Dispose();
        }
    }

    internal async Task<List<PlayerFormatInformation>?> GetSourcesAsync()
    {
        await LoadMediaInfoAsync();
        if (mediaType == BiliMediaType.Pgc)
        {
            return PlaybackInfo?.Formats?.ToList() ?? [];
        }

        return PlaybackInfo?.PreviewUrls is { Count: > 0 } ? null : PlaybackInfo?.Formats?.ToList();
    }

    internal async Task LoadMediaInfoAsync()
    {
        if (Snapshot is null)
        {
            throw new InvalidOperationException("必须先初始化媒体信息.");
        }

        if (PlaybackInfo is not null)
        {
            return;
        }

        var generation = SourceGeneration;
        var load = _loadTask ??= LoadPlaybackInfoAsync(generation);
        try
        {
#pragma warning disable VSTHRD003 // This resolver owns the asynchronous request.
            await load;
#pragma warning restore VSTHRD003
        }
        catch
        {
            if (generation == SourceGeneration && _loadTask == load)
            {
                _loadTask = null;
            }

            throw;
        }
    }

    private async Task LoadPlaybackInfoAsync(int generation)
    {
        _initCts?.Dispose();
        _initCts = new CancellationTokenSource();
        var information = await FetchAsync(_initCts.Token);
        if (generation != SourceGeneration)
        {
            throw new OperationCanceledException();
        }

        PlaybackInfo = information;
    }

    public override async Task<MpvMediaSource> GetSourceAsync()
    {
        var (mediaId, title) = Media;
        var publishDimensions = PublishDisplayDimensionsAsync;
        var generation = SourceGeneration;
        var volume = SettingsToolkit.ReadLocalSetting(SettingNames.PlayerVolume, 100d);
        var speed = SettingsToolkit.ReadLocalSetting(SettingNames.PlayerSpeed, 1d);
        var cookies = CookiesResolver.GetCookieString();

        var options = new MpvPlayOptions
        {
            WindowHandle = WindowHandle,
            InitialVolume = volume,
            InitialSpeed = speed,
            UserAgent = InternalHttpExtensions.VideoUserAgent,
            HttpHeaders = InternalHttpExtensions.CreateVideoPlaybackHeaders(cookies),
            EnableCookies = true,
            MediaName = title,
        };

        await LoadMediaInfoAsync();
        if (generation != SourceGeneration)
        {
            throw new OperationCanceledException();
        }

        if (IsAudioOnly)
        {
            if (ListeningTrack is { } audio)
            {
                var (preference, withoutP2P) = ReadRouteSettings();
                var url = SelectStreamUrl(PlaybackStreamKind.Audio, audio.BaseUrl, audio.BackupUrls, preference, withoutP2P, _previousAudioHost);
                if (!string.IsNullOrEmpty(url))
                {
                    _audioHost = new Uri(url).Host;
                    PublishStreamSelection(0, 0, audio.Bandwidth, StandardAudioBandwidthOf(PlaybackInfo?.Audios));
                    return new MpvMediaSource(url, mediaId, title, options)
                    {
                        Relay = CreateRelaySource(InternalHttpExtensions.VideoUserAgent, options.HttpHeaders, Logger),
                    };
                }
            }

            // A new episode may only have a preview or a muxed file.
            IsAudioOnly = false;
        }

        if (mediaType == BiliMediaType.Video && PlaybackInfo?.PreviewUrls?.FirstOrDefault() is { } previewUrl)
        {
            // 试看源没有候选表：单地址仍走中转（打开失败/超时由策略在原地址上重试），
            // 但中转不可用时按内核语义静默回退直放。
            return new MpvMediaSource(previewUrl, mediaId, title, options)
            {
                Relay = CreateRelaySourceForPreview(previewUrl, cookies),
            };
        }

        var (videoUrl, audioUrl, selectedVideo) = SelectDashPlayUrls();
        var fileUrl = string.IsNullOrEmpty(videoUrl) ? audioUrl ?? string.Empty : videoUrl;
        if (!string.IsNullOrEmpty(videoUrl))
        {
            if (!string.IsNullOrEmpty(audioUrl))
            {
                options.AudioTracks ??= [];
                options.AudioTracks.Add(audioUrl);
            }

            if (publishDimensions is not null && selectedVideo is not null)
            {
                await publishDimensions(selectedVideo.Width, selectedVideo.Height);
            }
        }

        if (mediaType == BiliMediaType.Pgc && string.IsNullOrEmpty(fileUrl))
        {
            // 仅可试看时服务端只给 durl，没有 DASH 分轨。
            fileUrl = PlaybackInfo?.PreviewUrls?.FirstOrDefault(p => !string.IsNullOrEmpty(p)) ?? string.Empty;
            return new MpvMediaSource(fileUrl, mediaId, title, options)
            {
                Relay = CreateRelaySourceForPreview(fileUrl, cookies),
            };
        }

        return new MpvMediaSource(fileUrl, mediaId, title, options)
        {
            Relay = CreateRelaySource(InternalHttpExtensions.VideoUserAgent, options.HttpHeaders, Logger),
        };
    }

    private (string? video, string? audio, DashSegmentInformation? selectedVideo) SelectDashPlayUrls()
    {
        if (PlaybackInfo is null)
        {
            return (default, default, default);
        }

        var videoSegments = PlaybackInfo.Videos;
        var audioSegments = PlaybackInfo.Audios;
        var audio = audioSegments?.MaxBy(p => Convert.ToInt32(p.Id));
        var preferCodec = _codec ?? AppToolkit.GetPreferCodecId();

        // 自适应清晰度（#264）：已记录的自适应档位钉住本次取源，
        // 否则在「自动」偏好且无手动指定时询问宿主的四维决策；两者都不写上次清晰度。
        var adaptiveQuality = ResolveAdaptiveQuality(audio?.Bandwidth ?? 0);
        var selectedFormat = adaptiveQuality is { } target
            ? PlaybackInfo.Formats?.FirstOrDefault(p => p.Quality == target) ?? GetCurrentFormat()
            : GetCurrentFormat();
        if (selectedFormat is null)
        {
            if (mediaType == BiliMediaType.Video)
            {
                throw new InvalidCastException("无法获取到有效的播放地址");
            }

            if (_requiredQuality.HasValue)
            {
                throw new InvalidOperationException("当前清晰度已不可用，请重新选择清晰度。");
            }

            return (default, default, default);
        }

        var qualityId = selectedFormat.Quality.ToString();
        var video = videoSegments?.FirstOrDefault(p => p.Id == qualityId && p.Codecs.Contains(preferCodec))
            ?? videoSegments?.FirstOrDefault(p => p.Id == qualityId);
        if (_requiredQuality.HasValue && (video is null || !video.Codecs.Contains(preferCodec)))
        {
            throw new InvalidOperationException("当前清晰度或编码已不可用，请重新选择清晰度。");
        }

        var (preference, withoutP2P) = ReadRouteSettings();
        // 排序与手动单选一致，但产出完整候选表：第一候选即手动选择会选中的地址，
        // 后续候选供内核中转自动换节点；已试过的地址从头就被绕开。
        var videoUrl = SelectStreamUrl(PlaybackStreamKind.Video, video?.BaseUrl, video?.BackupUrls, preference, withoutP2P, _previousVideoHost);
        var audioUrl = SelectStreamUrl(PlaybackStreamKind.Audio, audio?.BaseUrl, audio?.BackupUrls, preference, withoutP2P, _previousAudioHost);
        PublishStreamSelection(selectedFormat.Quality, video?.Bandwidth ?? 0, audio?.Bandwidth ?? 0, StandardAudioBandwidthOf(audioSegments));

        if (!adaptiveQuality.HasValue)
        {
            var setting = mediaType == BiliMediaType.Video ? SettingNames.LastSelectedVideoQuality : SettingNames.LastSelectedPgcQuality;
            SettingsToolkit.WriteLocalSetting(setting, selectedFormat.Quality);
        }

        if (_requiredQuality.HasValue && string.IsNullOrEmpty(videoUrl))
        {
            throw new InvalidOperationException("当前清晰度已不可用，请重新选择清晰度。");
        }

        _selectedQuality = selectedFormat.Quality;
        _selectedCodec = video?.Codecs;
        _videoHost = videoUrl is null ? null : new Uri(videoUrl).Host;
        _audioHost = audioUrl is null ? null : new Uri(audioUrl).Host;
        return (videoUrl, audioUrl, video);
    }

    /// <summary>上传者本人视角：UP 主可见未解锁清晰度；PGC 无作者例外，恒为 false。</summary>
    protected virtual bool IsUploader => false;

    /// <summary>账号权益过滤后的清晰度表，与手动选择的过滤同一来源。</summary>
    private IReadOnlyList<PlayerFormatInformation> GetEntitledFormats()
    {
        var formats = PlaybackInfo?.Formats;
        if (formats is null || formats.Count == 0)
        {
            return [];
        }

        var isUploader = IsUploader;
        var entitled = new List<PlayerFormatInformation>(formats.Count);
        foreach (var format in formats)
        {
            if (isUploader || new ViewModels.Items.SourceItemViewModel(format, default).IsEnabled)
            {
                entitled.Add(format);
            }
        }

        return entitled;
    }

    /// <inheritdoc cref="IAdaptiveQualityResolver.GetAdaptiveCandidates"/>
    public IReadOnlyList<AdaptiveQualityCandidate> GetAdaptiveCandidates()
        => AdaptiveQualitySelection.BuildCandidates(GetEntitledFormats(), PlaybackInfo?.Videos, _codec ?? AppToolkit.GetPreferCodecId());

    /// <inheritdoc cref="IAdaptiveQualityResolver.BuildSeamlessVideoTarget(int)"/>
    public MpvSeamlessTarget? BuildSeamlessVideoTarget(int quality)
    {
        var segments = PlaybackInfo?.Videos;
        var segment = AdaptiveQualitySelection.SelectVideoSegment(segments, quality, _codec ?? AppToolkit.GetPreferCodecId());
        if (segment is null || string.IsNullOrEmpty(segment.Initialization) || string.IsNullOrEmpty(segment.IndexRange))
        {
            return null;
        }

        var (preference, withoutP2P) = ReadRouteSettings();
        if (SelectSeamlessCandidates(segment, preference, withoutP2P) is not { } selection)
        {
            return null;
        }

        var cookies = CookiesResolver.GetCookieString();
        var headers = CreateVideoUpstreamHeaders(cookies);
        var audioId = PlaybackInfo?.Audios?.Select(p => Convert.ToInt32(p.Id)).DefaultIfEmpty().Max() ?? 0;
        var restrictions = AdaptiveQualitySelection.GetRestrictions(quality,
            AdaptiveQualitySelection.IsDolbyAudioId(audioId), AdaptiveQualitySelection.IsHiResAudioId(audioId), segment.Codecs);
        var target = AdaptiveQualitySelection.BuildSeamlessTarget(segment, selection.Upstreams, selection.Current, headers,
            Media.Title, restrictions);
        _seamlessCache = (quality, segment, selection.Candidates);
        return target;
    }

    /// <inheritdoc cref="IAdaptiveQualityResolver.AdoptSeamlessVideoStream(int, string)"/>
    public void AdoptSeamlessVideoStream(int quality, string? selectedUrl = null)
    {
        var cached = _seamlessCache;
        _seamlessCache = null;
        var (segment, candidates) = cached is { } cache && cache.Quality == quality
            ? (cache.Segment, cache.Candidates)
            : (AdaptiveQualitySelection.SelectVideoSegment(PlaybackInfo?.Videos, quality, _codec ?? AppToolkit.GetPreferCodecId()),
                (IReadOnlyList<StreamCandidate>?)null);
        if (segment is null)
        {
            return;
        }

        if (candidates is null)
        {
            var (preference, withoutP2P) = ReadRouteSettings();
            if (SelectSeamlessCandidates(segment, preference, withoutP2P) is not { } selection)
            {
                return;
            }

            candidates = selection.Candidates;
        }

        if (AdoptSeamlessVideoSelection(segment, candidates, quality, selectedUrl) is { } current)
        {
            _selectedQuality = quality;
            _selectedCodec = segment.Codecs;
            _videoHost = new Uri(current.Url).Host;
        }
    }

    /// <summary>
    /// 预览地址的中转源：仅单地址（无候选表），与正式流一致的头部。
    /// 地址不支持中转时返回 null，预览回退直放。
    /// </summary>
    private static MpvRelaySource? CreateRelaySourceForPreview(string previewUrl, string cookies)
    {
        if (!RelayUpstream.IsSupported(previewUrl))
        {
            return null;
        }

        return new MpvRelaySource
        {
            Video = new(new RelayUpstream[] { new(previewUrl, CdnHost.Classify(previewUrl)) }),
            Headers = CreateVideoUpstreamHeaders(cookies),
        };
    }

    private static (PlaybackRoutePreference Preference, bool WithoutP2P) ReadRouteSettings()
        => (PlaybackRouteSettings.ReadPreference(), SettingsToolkit.ReadLocalSetting(SettingNames.PlayWithoutP2P, false));

    private static Dictionary<string, string> CreateVideoUpstreamHeaders(string cookies)
        => CreateUpstreamHeaders(InternalHttpExtensions.CreateVideoPlaybackHeaders(cookies), InternalHttpExtensions.VideoUserAgent);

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
            || Snapshot.PreferQuality is > 0
            || _requiredQuality.HasValue
            || IsPreviewPlayback)
        {
            return null;
        }

        var speed = SettingsToolkit.ReadLocalSetting(SettingNames.PlayerSpeed, 1d);
        return provider(GetAdaptiveCandidates(), audioBandwidth, speed);
    }
}
