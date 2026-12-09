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

internal sealed partial class PgcMediaSourceResolver(IPlayerService playerService, IBiliCookiesResolver cookiesResolver, ILogger<PgcMediaSourceResolver> logger) : MediaSourceResolverBase, IAdaptiveQualityResolver
{
    private MediaSnapshot _snapshot;
    private EpisodeInformation _episode;
    private CancellationTokenSource? _initCts;
    private Task? _loadTask;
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

    /// <summary>
    /// 上一次播放信息请求被判定为不可用的原因.
    /// </summary>
    internal PgcPlaybackUnavailableReason? UnavailableReason { get; private set; }

    /// <summary>
    /// 当前拿到的是否只能是试看结果.
    /// </summary>
    internal bool IsPreviewPlayback => _playbackInfo?.IsPreview == true;

    internal bool IsDashPlayback => _videoHost is not null;

    public void Initialize(MediaSnapshot snapshot, EpisodeInformation episode)
    {
        _sourceGeneration++;
        _requiredQuality = _selectedQuality = null;
        _selectedCodec = null;
        _codec = null;
        _previousVideoHost = _previousAudioHost = _videoHost = _audioHost = null;
        ResetStreamSelection();
        _snapshot = snapshot;
        _episode = episode;
        _playbackInfo = default;
        _loadTask = default;
        UnavailableReason = default;
        _initCts?.Cancel();
        _initCts = default;
    }

    internal void ResetSnapshot(MediaSnapshot snapshot)
    {
        _sourceGeneration++;
        _snapshot = snapshot;
    }

    /// <inheritdoc/>
    IReadOnlyList<AdaptiveQualityCandidate> IAdaptiveQualityResolver.GetAdaptiveCandidates()
        => AdaptiveQualitySelection.BuildCandidates(GetEntitledFormats(), _playbackInfo?.Videos, _codec ?? AppToolkit.GetPreferCodecId());

    /// <summary>账号权益过滤后的清晰度表：PGC 没有作者例外，与手动选择的过滤同一来源。</summary>
    private IReadOnlyList<PlayerFormatInformation> GetEntitledFormats()
    {
        var formats = _playbackInfo?.Formats;
        if (formats is null || formats.Count == 0)
        {
            return [];
        }

        var entitled = new List<PlayerFormatInformation>(formats.Count);
        foreach (var format in formats)
        {
            if (new ViewModels.Items.SourceItemViewModel(format, default).IsEnabled)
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
            _snapshot.Episode?.Identifier.Title ?? _snapshot.Season?.Identifier.Title, restrictions);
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
        // PGC 没有作者例外：始终只看当前账号已解锁的清晰度。
        var selection = QualitySelectionAdapter.SelectFormat(
            _requiredQuality is { } quality ? _playbackInfo?.Formats?.Where(p => p.Quality == quality).ToList() : _playbackInfo?.Formats,
            QualityEntitlement.Standard,
            _snapshot.PreferQuality,
            SettingsToolkit.ReadLocalSetting(Models.Constants.SettingNames.PreferQuality, PreferQualityType.Auto),
            SettingsToolkit.ReadLocalSetting(SettingNames.LastSelectedVideoQuality, 0));
        if (!selection.HasSelection)
        {
            // 规格要求把“不可用原因”留给排查：这里只记录，不改变选择行为。
            logger.LogWarning("未能选择清晰度（{Title}）：{Reason}", _episode.Identifier.Title, selection.Reason);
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
        var fresh = new PgcMediaSourceResolver(playerService, cookiesResolver, logger);
        fresh.Initialize(_snapshot, _episode);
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


        var id = _snapshot.Episode?.Identifier.Id ?? _snapshot.Season?.Identifier.Id;
        var title = _snapshot.Episode?.Identifier.Title ?? _snapshot.Season?.Identifier.Title;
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
        if (generation != _sourceGeneration)
        {
            throw new OperationCanceledException();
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

        if (string.IsNullOrEmpty(fileUrl))
        {
            // 仅可试看时服务端只给 durl，没有 DASH 分轨。
            fileUrl = _playbackInfo?.PreviewUrls?.FirstOrDefault(p => !string.IsNullOrEmpty(p)) ?? string.Empty;
            return new MpvMediaSource(fileUrl, id, title, options)
            {
                Relay = CreateRelaySourceForPreview(fileUrl, cookies),
            };
        }

        return new MpvMediaSource(fileUrl, id, title, options)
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

    /// <summary>
    /// 预取播放信息，把“不可用”的原因留给调用方决定如何提示.
    /// </summary>
    /// <returns>是否拿到了可播放的信息.</returns>
    internal async Task<bool> TryPrepareAsync()
    {
        try
        {
            await LoadMediaInfoAsync();
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "准备 {Title} 的播放信息失败", _episode?.Identifier.Title);
            return false;
        }
    }

    internal async Task<List<PlayerFormatInformation>> GetSourcesAsync()
    {
        await LoadMediaInfoAsync();
        return _playbackInfo?.Formats is { Count: > 0 } formats ? [.. formats] : [];
    }

    internal async Task LoadMediaInfoAsync()
    {
        if (_snapshot is null || _episode is null)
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
#pragma warning disable VSTHRD003 // 请求由本实例发起，等待它不会阻塞 UI 线程.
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
        try
        {
            var cid = _episode.GetExtensionIfNotNull<long>(EpisodeExtensionDataId.Cid);
            var seasonType = _episode.GetExtensionIfNotNull<string>(EpisodeExtensionDataId.SeasonType);
            var information = await playerService.GetPgcPlayDetailAsync(cid.ToString(), _episode.Identifier.Id, seasonType, _initCts.Token);
            if (generation != _sourceGeneration)
            {
                throw new OperationCanceledException();
            }

            _playbackInfo = information;
            UnavailableReason = default;

        }
        catch (PgcPlaybackUnavailableException ex) when (generation == _sourceGeneration)
        {
            // 服务端明确判定不可用：保留原因，允许上层区分提示.
            UnavailableReason = ex.Reason;
            _playbackInfo = default;
            _loadTask = default;
            var unavailableTitle = _episode.Identifier.Title;
            var reason = ex.Reason;
            logger.LogWarning(ex, "获取 {Title} 播放信息不可用：{Reason}", unavailableTitle, reason);
            throw;
        }
        catch (Exception ex) when (generation == _sourceGeneration)
        {
            _playbackInfo = default;
            _loadTask = default;
            logger.LogError(ex, $"获取 {_episode.Identifier.Title} 播放信息失败");
            throw;
        }
    }

    private (string? video, string? audio, DashSegmentInformation? selectedVideo) GetPlayUrls()
    {
        if (_playbackInfo is null)
        {
            return (default, default, default);
        }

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
        if (selectedFormat is null && _requiredQuality.HasValue)
        {
            throw new InvalidOperationException("当前清晰度已不可用，请重新选择清晰度。");
        }

        if (selectedFormat is null)
        {
            return (default, default, default);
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
            SettingsToolkit.WriteLocalSetting(SettingNames.LastSelectedPgcQuality, selectedFormat.Quality);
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
