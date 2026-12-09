// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.PlaybackRouting;
using Microsoft.Extensions.Logging;
using Richasy.BiliKernel.Models.Media;
using Richasy.MpvKernel.Player;
using Richasy.MpvKernel.Player.Models;
using Richasy.MpvKernel.Relay;

namespace BiliCopilot.UI.Resolvers;

internal abstract class MediaSourceResolverBase : IMpvMediaSourceResolver
{
    private readonly object _streamSync = new();

    // 本媒体已使用过的地址：原地换节点与重载都绕开它们，直到候选耗尽后回头再用。
    private readonly HashSet<string> _triedStreamUrls = new(StringComparer.Ordinal);
    private IReadOnlyList<StreamCandidate> _videoCandidates = [];
    private IReadOnlyList<StreamCandidate> _audioCandidates = [];
    private PlaybackStreamSelection? _streams;

    // 全新答案的截止期限已经太近：本机时钟不可信，该媒体不再按期限重签。
    private bool _ignoreDeadline;
    private bool _freshPlayDetail = true;

    public Func<double, double, Task>? PublishDisplayDimensionsAsync { get; set; }

    public IntPtr WindowHandle { get; set; }

    /// <summary>
    /// 最近一次取源服务的地址选择与剩余候选；未取源前为 null。可在任意线程读取。
    /// 供播放监视器做可用性统计与自动换节点。
    /// </summary>
    internal PlaybackStreamSelection? CurrentStreams => Volatile.Read(ref _streams);

    public abstract Task<MpvMediaSource> GetSourceAsync();

    public virtual Task<MpvMediaSource> RefreshSourceAsync(CancellationToken cancellationToken)
        => throw new NotSupportedException();

    public abstract IMpvMediaSourceResolver Clone();

    // 自适应清晰度（#264）的目标档位：起播四维决策与无感切换/降级重载共用，
    // 换集或手动选择清晰度时清空。与手动指定互斥——快照 PreferQuality 始终优先。
    private int? _adaptiveTargetQuality;

    /// <summary>
    /// 记录自适应决策的目标档位：其后取源/重载都按该档位出流，
    /// 但不写入「上次清晰度」设置，也不构成用户手动偏好。
    /// </summary>
    internal void SetAdaptiveTargetQuality(int? quality)
    {
        lock (_streamSync)
        {
            _adaptiveTargetQuality = quality;
        }
    }

    /// <summary>读取自适应目标档位（不修改状态）。</summary>
    internal int? GetAdaptiveTargetQuality()
    {
        lock (_streamSync)
        {
            return _adaptiveTargetQuality;
        }
    }

    /// <summary>把自适应目标档位迁移给刷新克隆（同一媒体的重载不丢档位）。</summary>
    protected void CopyAdaptiveTargetTo(MediaSourceResolverBase target)
    {
        lock (_streamSync)
        {
            lock (target._streamSync)
            {
                target._adaptiveTargetQuality = _adaptiveTargetQuality;
            }
        }
    }

    /// <summary>
    /// 换新媒体时重置候选状态：已试地址表清空，候选表与选择快照归零。
    /// 子类在 Initialize 时调用；刷新（RefreshSourceAsync）属于同一媒体，不重置。
    /// </summary>
    protected void ResetStreamSelection()
    {
        lock (_streamSync)
        {
            _triedStreamUrls.Clear();
            _videoCandidates = [];
            _audioCandidates = [];
            _ignoreDeadline = false;
            _freshPlayDetail = true;
            _adaptiveTargetQuality = null;
            Volatile.Write(ref _streams, null);
        }
    }

    /// <summary>
    /// 刷新克隆继承本实例的已试地址表：同一媒体的重载不该再落回已经失败的地址，
    /// 克隆的排序从一开始就绕开它们。
    /// </summary>
    protected void CopyTriedStreamUrlsTo(MediaSourceResolverBase target)
    {
        lock (_streamSync)
        {
            lock (target._streamSync)
            {
                target._triedStreamUrls.UnionWith(_triedStreamUrls);
            }
        }
    }

    /// <summary>
    /// 接纳刷新克隆的选择状态：候选表、选择快照与截止期限判定整体迁移，
    /// 已试地址表并入（不清空，同一媒体的重载继续绕开失败地址）。
    /// </summary>
    protected void AdoptStreamSelectionFrom(MediaSourceResolverBase fresh)
    {
        lock (_streamSync)
        {
            lock (fresh._streamSync)
            {
                _videoCandidates = fresh._videoCandidates;
                _audioCandidates = fresh._audioCandidates;
                _triedStreamUrls.UnionWith(fresh._triedStreamUrls);
                _ignoreDeadline = fresh._ignoreDeadline;
                Volatile.Write(ref _streams, fresh._streams);
            }
        }
    }

    /// <summary>
    /// 与手动单选一致的排序规则产出有序候选表（偏好匹配在前、冷却与 P2P 降权），
    /// 当前项取第一个未试过的地址；全部试过则回头用第一个。
    /// 同时登记候选表供中转与故障切换使用。调用方按流分别调用一次。
    /// </summary>
    protected string? SelectStreamUrl(PlaybackStreamKind kind, string? baseUrl, IEnumerable<string>? backupUrls,
        PlaybackRoutePreference preference, bool withoutP2P, string? previousHost)
    {
        var ordered = PlaybackRouteSelector.SelectOrdered(baseUrl, backupUrls, preference, withoutP2P, previousHost, CdnHostHealth.Session);
        lock (_streamSync)
        {
            if (kind == PlaybackStreamKind.Video)
            {
                _videoCandidates = ordered;
            }
            else
            {
                _audioCandidates = ordered;
            }

            var picked = ordered.FirstOrDefault(candidate => !_triedStreamUrls.Contains(candidate.Url)) ?? ordered.FirstOrDefault();
            return picked?.Url;
        }
    }

    /// <summary>
    /// 两路流都选完后发布选择快照：当前地址、未试剩余数、清晰度/码率与签名期限。
    /// 剩余数按未试过的地址计，故障切换策略依此判断是否还有可换节点。
    /// </summary>
    protected void PublishStreamSelection(int quality, int videoBandwidth, int audioBandwidth)
    {
        lock (_streamSync)
        {
            var video = CurrentOf(_videoCandidates);
            var audio = CurrentOf(_audioCandidates);
            CheckFreshDeadline(video, audio);
            Volatile.Write(ref _streams, new(
                video,
                audio,
                CountUntried(_videoCandidates, video),
                CountUntried(_audioCandidates, audio),
                quality,
                videoBandwidth,
                audioBandwidth,
                GetDeadline(video, audio)));
        }

        StreamCandidate? CurrentOf(IReadOnlyList<StreamCandidate> candidates)
            => candidates.FirstOrDefault(candidate => !_triedStreamUrls.Contains(candidate.Url)) ?? candidates.FirstOrDefault();
    }

    /// <summary>
    /// 放弃某流当前在用的地址：记入已试表并报告主机失败冷却，
    /// 下一次取源/换节点不再选它。用于降级重载前的当前节点放弃。
    /// </summary>
    internal void RejectCurrentStream(PlaybackStreamKind kind)
    {
        lock (_streamSync)
        {
            var candidate = kind == PlaybackStreamKind.Video ? _streams?.Video : _streams?.Audio;
            if (candidate is null)
            {
                return;
            }

            _triedStreamUrls.Add(candidate.Url);
            CdnHostHealth.Session.ReportFailure(candidate.HostKey, DateTimeOffset.UtcNow);
        }
    }

    /// <summary>
    /// 放弃某流当前在用的地址并把下一个未试地址设为当前项（不重新取源）：
    /// 中转原地换节点成功后调用，让选择快照跟随中转实际在用的节点。
    /// 没有未试地址时返回 null，当前地址照样放弃。
    /// </summary>
    internal StreamCandidate? MoveToNextStream(PlaybackStreamKind kind)
    {
        lock (_streamSync)
        {
            var candidate = kind == PlaybackStreamKind.Video ? _streams?.Video : _streams?.Audio;
            if (candidate is null)
            {
                return null;
            }

            _triedStreamUrls.Add(candidate.Url);
            CdnHostHealth.Session.ReportFailure(candidate.HostKey, DateTimeOffset.UtcNow);
            var candidates = kind == PlaybackStreamKind.Video ? _videoCandidates : _audioCandidates;
            var next = candidates.FirstOrDefault(item => !_triedStreamUrls.Contains(item.Url));
            if (next is not null)
            {
                SetCurrentStream(kind, next);
            }

            return next;
        }
    }

    /// <summary>
    /// 记录中转自行换节点：把选择快照的当前项对齐到中转实际在用的地址。
    /// blame 为 true 时把失败地址记入已试表并报告主机冷却；
    /// 过期地址在每个节点上都会同样失败，不算节点的错（blame: false）。
    /// 地址不属于最近一次取源的候选表时返回 false（串台的旧媒体事件）。
    /// </summary>
    internal bool NoteRelayFailover(PlaybackStreamKind kind, string failedUrl, string currentUrl, bool blame)
    {
        lock (_streamSync)
        {
            var candidates = kind == PlaybackStreamKind.Video ? _videoCandidates : _audioCandidates;
            var failed = candidates.FirstOrDefault(item => string.Equals(item.Url, failedUrl, StringComparison.Ordinal));
            var current = candidates.FirstOrDefault(item => string.Equals(item.Url, currentUrl, StringComparison.Ordinal));
            if (failed is null || current is null || Volatile.Read(ref _streams) is null)
            {
                return false;
            }

            if (blame)
            {
                _triedStreamUrls.Add(failed.Url);
                CdnHostHealth.Session.ReportFailure(failed.HostKey, DateTimeOffset.UtcNow);
            }

            SetCurrentStream(kind, current);
            return true;
        }
    }

    /// <summary>
    /// 为目标清晰度流的地址表构造无缝切换候选：排序规则与手动单选一致，
    /// 起始下标指向第一个未试过的地址；不支持中转的地址排除在外，
    /// 全部不支持或目标流缺失时返回 null（调用方走传统重载）。
    /// 候选与上游表一一对应，供内核目标与切换后的状态迁移共用。
    /// </summary>
    protected (IReadOnlyList<StreamCandidate> Candidates, IReadOnlyList<RelayUpstream> Upstreams, int Current)? SelectSeamlessCandidates(
        DashSegmentInformation segment, PlaybackRoutePreference preference, bool withoutP2P)
    {
        var ordered = PlaybackRouteSelector.SelectOrdered(segment.BaseUrl, segment.BackupUrls, preference, withoutP2P, null, CdnHostHealth.Session);
        lock (_streamSync)
        {
            var candidates = new List<StreamCandidate>(ordered.Count);
            foreach (var candidate in ordered)
            {
                if (RelayUpstream.IsSupported(candidate.Url))
                {
                    candidates.Add(candidate);
                }
            }

            if (candidates.Count == 0)
            {
                return null;
            }

            var upstreams = new List<RelayUpstream>(candidates.Count);
            foreach (var candidate in candidates)
            {
                upstreams.Add(new(candidate.Url, candidate.Category));
            }

            var current = 0;
            for (var i = 0; i < candidates.Count; i++)
            {
                if (!_triedStreamUrls.Contains(candidates[i].Url))
                {
                    current = i;
                    break;
                }
            }

            return (candidates, upstreams, current);
        }
    }

    /// <summary>
    /// 无缝切换内核提交后迁移取流侧状态：视频候选表换成目标流的地址表，
    /// 当前项指向第一个未试过的地址；选择快照的清晰度与码率同步，
    /// 自适应目标档位记录为已生效档位。返回新当前候选。
    /// </summary>
    protected StreamCandidate? AdoptSeamlessVideoSelection(
        DashSegmentInformation segment, IReadOnlyList<StreamCandidate> candidates, int quality)
    {
        lock (_streamSync)
        {
            if (Volatile.Read(ref _streams) is not { } streams || candidates.Count == 0)
            {
                return null;
            }

            _videoCandidates = candidates;
            var current = candidates.FirstOrDefault(candidate => !_triedStreamUrls.Contains(candidate.Url)) ?? candidates[0];
            Volatile.Write(ref _streams, streams with
            {
                Video = current,
                Quality = quality,
                VideoBandwidth = segment.Bandwidth,
                VideoRemaining = CountUntried(candidates, current),
            });
            _adaptiveTargetQuality = quality;
            return current;
        }
    }

    /// <summary>
    /// 用当前候选表构造内核中转所需的流描述：每路流全部地址按尝试顺序排列，
    /// 起始下标指向当前选中项；头部与播放器直连时会发送的一致（含 UA 与 Cookie）。
    /// 任一地址不支持中转（非 http/https）时返回 null，该源回退直放。
    /// </summary>
    protected MpvRelaySource? CreateRelaySource(string userAgent, IReadOnlyDictionary<string, string> headers, ILogger? logger = null)
    {
        lock (_streamSync)
        {
            if (Volatile.Read(ref _streams) is not { } streams || (streams.Video is null && streams.Audio is null))
            {
                return null;
            }

            var video = Describe(_videoCandidates, streams.Video);
            var audio = Describe(_audioCandidates, streams.Audio);
            if ((streams.Video is not null && video is null) || (streams.Audio is not null && audio is null))
            {
                logger?.LogInformation("Playback | relay off for this source reason=unsupported-address");
                return null;
            }

            var upstreamHeaders = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = userAgent,
            };
            return new() { Video = video, Audio = audio, Headers = upstreamHeaders };
        }

        static MpvRelayAddresses? Describe(IReadOnlyList<StreamCandidate> candidates, StreamCandidate? current)
        {
            if (current is null)
            {
                return null;
            }

            var upstreams = new List<RelayUpstream>(candidates.Count);
            var index = -1;
            foreach (var candidate in candidates)
            {
                if (!RelayUpstream.IsSupported(candidate.Url))
                {
                    return null;
                }

                if (ReferenceEquals(candidate, current))
                {
                    index = upstreams.Count;
                }

                // 标签只承载节点类别：签名 URL 永不进日志。
                upstreams.Add(new(candidate.Url, candidate.Category));
            }

            return index < 0 ? null : new(upstreams, index);
        }
    }

    private void SetCurrentStream(PlaybackStreamKind kind, StreamCandidate candidate)
    {
        // 调用方持有 _streamSync。
        if (Volatile.Read(ref _streams) is not { } streams)
        {
            return;
        }

        var video = kind == PlaybackStreamKind.Video ? candidate : streams.Video;
        var audio = kind == PlaybackStreamKind.Audio ? candidate : streams.Audio;
        Volatile.Write(ref _streams, streams with
        {
            Video = video,
            Audio = audio,
            VideoRemaining = CountUntried(_videoCandidates, video),
            AudioRemaining = CountUntried(_audioCandidates, audio),
            Deadline = GetDeadline(video, audio),
        });
    }

    private int CountUntried(IReadOnlyList<StreamCandidate> candidates, StreamCandidate? current)
        => candidates.Count(candidate => !ReferenceEquals(candidate, current) && !_triedStreamUrls.Contains(candidate.Url));

    private void CheckFreshDeadline(StreamCandidate? video, StreamCandidate? audio)
    {
        // 调用方持有 _streamSync。只对全新答案判定一次：重签拿到的地址本来就临近到期。
        if (!_freshPlayDetail)
        {
            return;
        }

        _freshPlayDetail = false;
        var deadline = GetDeadline(video, audio);
        if (deadline is not null && deadline - DateTimeOffset.UtcNow < PlaybackNetworkPolicy.MinimumUrlLifetime)
        {
            _ignoreDeadline = true;
        }
    }

    private DateTimeOffset? GetDeadline(StreamCandidate? video, StreamCandidate? audio)
    {
        if (_ignoreDeadline)
        {
            return null;
        }

        var videoDeadline = CdnHost.GetDeadline(video?.Url);
        var audioDeadline = CdnHost.GetDeadline(audio?.Url);
        if (videoDeadline is null)
        {
            return audioDeadline;
        }

        if (audioDeadline is null)
        {
            return videoDeadline;
        }

        return audioDeadline < videoDeadline ? audioDeadline : videoDeadline;
    }
}
