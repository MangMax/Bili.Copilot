// Copyright (c) Bili Copilot. All rights reserved.

using Richasy.BiliKernel.Models.Media;
using Richasy.MpvKernel.Dash;
using Richasy.MpvKernel.Player.Models;
using Richasy.MpvKernel.Relay;
using System.Globalization;

namespace BiliCopilot.UI.Resolvers;

/// <summary>
/// 清晰度自适应的取流侧接口：解析器按统一契约向播放视图模型暴露
/// 候选档位与无感切换所需的流描述，自己仍不感知播放器。
/// </summary>
internal interface IAdaptiveQualityResolver
{
    /// <summary>
    /// 按账号权益过滤后的候选档位（分辨率/带宽/帧率/编码齐全）。
    /// 取流信息未就绪时为空表。
    /// </summary>
    IReadOnlyList<AdaptiveQualityCandidate> GetAdaptiveCandidates();

    /// <summary>
    /// 自适应初始档位选择：由播放宿主提供四维决策（带宽证据+显示/设备封顶）。
    /// 未挂接宿主时按既有规则选择，行为不变。
    /// </summary>
    Func<IReadOnlyList<AdaptiveQualityCandidate>, int, double, int?>? AdaptiveStartQualityProvider { get; set; }

    /// <summary>
    /// 为目标清晰度构造无感切换所需的流描述：候选地址按中转尝试顺序排列、
    /// 起始下标指向第一个未试过的地址，分片索引与受限标记齐全。
    /// 清晰度或分片索引不可用、地址全部不支持中转时返回 null。
    /// </summary>
    MpvSeamlessTarget? BuildSeamlessVideoTarget(int quality);

    /// <summary>
    /// 无感切换内核提交后把取流侧状态对齐到目标流：
    /// 候选表与选择快照换新清晰度的地址，清晰度/编码/主机字段同步，
    /// 此后的刷新与原地换节点都按新档位进行。
    /// selectedUrl 为内核中继实际选中的地址（预取阶段故障轮换后与候选表首个未试项可能不同）；
    /// 提供时优先以它为当前项——内核状态是事实，即使该地址在应用侧已试表中；
    /// 为空或不在候选表时回退既有猜测，由采样循环的中继对账兜底校正。
    /// </summary>
    void AdoptSeamlessVideoStream(int quality, string? selectedUrl = null);
}

/// <summary>
/// 从播放接口数据构建自适应候选档位的纯逻辑：
/// 复用取流侧「清晰度 → 首选编码流」的映射，产出码率/分辨率/帧率/编码齐全的候选表。
/// </summary>
internal static class AdaptiveQualitySelection
{
    /// <summary>
    /// 与手动选择一致的方式为每个清晰度取视频流（首选编码优先），
    /// 权益过滤后的清晰度逐一产出候选；无对应流的清晰度不参与。
    /// </summary>
    public static IReadOnlyList<AdaptiveQualityCandidate> BuildCandidates(
        IEnumerable<PlayerFormatInformation> playable,
        IEnumerable<DashSegmentInformation>? videoSegments,
        string? preferCodec)
    {
        var segments = videoSegments?.ToList() ?? [];
        var candidates = new List<AdaptiveQualityCandidate>();
        foreach (var format in playable)
        {
            var stream = SelectVideoSegment(segments, format.Quality, preferCodec);
            if (stream is null)
            {
                continue;
            }

            var candidate = new AdaptiveQualityCandidate(
                format.Quality,
                stream.Bandwidth,
                format.Quality == AdaptiveQualityThresholds.HdrQuality,
                format.Quality == AdaptiveQualityThresholds.DolbyVisionQuality
                    || stream.Codecs.Contains("dvh1", StringComparison.OrdinalIgnoreCase)
                    || stream.Codecs.Contains("dvhe", StringComparison.OrdinalIgnoreCase),
                stream.Width >= AdaptiveQualityThresholds.EightKWidth || stream.Height >= AdaptiveQualityThresholds.EightKHeight,
                stream.Width,
                stream.Height,
                ParseFrameRate(stream.FrameRate),
                NormalizeCodec(stream.Codecs));
            if (candidate.IsEligible)
            {
                candidates.Add(candidate);
            }
        }

        return candidates;
    }

    /// <summary>
    /// 清晰度取流规则（首选编码优先，取不到回退同清晰度的任意编码）；
    /// 与取流器手动选择路径同一判定，保证无感切换的目标流就是重载会选的流。
    /// </summary>
    public static DashSegmentInformation? SelectVideoSegment(
        IEnumerable<DashSegmentInformation>? segments, int quality, string? preferCodec)
    {
        if (segments is null)
        {
            return null;
        }

        var id = quality.ToString(CultureInfo.InvariantCulture);
        var list = segments as IReadOnlyList<DashSegmentInformation> ?? segments.ToList();
        DashSegmentInformation? fallback = null;
        foreach (var segment in list)
        {
            if (segment.Id != id)
            {
                continue;
            }

            if (preferCodec is not null && segment.Codecs.Contains(preferCodec, StringComparison.OrdinalIgnoreCase))
            {
                return segment;
            }

            fallback ??= segment;
        }

        return fallback;
    }

    /// <summary>解析「30.303」或「16000/672」形式的帧率，解析失败为 0。</summary>
    public static double ParseFrameRate(string? value)
    {
        var parts = value?.Split('/');
        if (parts is null || parts.Length > 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator))
        {
            return 0;
        }

        var denominator = 1d;
        if (parts.Length == 2 && !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out denominator))
        {
            return 0;
        }

        var rate = numerator / denominator;
        return double.IsFinite(rate) && rate > 0 ? rate : 0;
    }

    /// <summary>把编码串或编码 Id 归一为 avc/hevc/av1，识别不了为空串。</summary>
    public static string NormalizeCodec(string? value)
        => value == "13" || value?.Contains("av01", StringComparison.OrdinalIgnoreCase) == true || value?.Contains("av1", StringComparison.OrdinalIgnoreCase) == true ? "av1"
        : value?.Contains("hev", StringComparison.OrdinalIgnoreCase) == true || value?.Contains("hvc", StringComparison.OrdinalIgnoreCase) == true
            || value == "12" || value?.Contains("265", StringComparison.OrdinalIgnoreCase) == true ? "hevc"
        : value == "7" || value?.Contains("avc", StringComparison.OrdinalIgnoreCase) == true || value?.Contains("264", StringComparison.OrdinalIgnoreCase) == true ? "avc" : "";

    /// <summary>杜比音频流的 DASH Id（30250 杜比全景声/30255 杜比）；标准码率表不含这些。</summary>
    public static bool IsDolbyAudioId(int id) => id is 30250 or 30255;

    /// <summary>Hi-Res 无损音频流的 DASH Id（30251）。</summary>
    public static bool IsHiResAudioId(int id) => id == 30251;

    /// <summary>
    /// 由流的候选地址表构造无感切换目标：地址与中转一致按尝试顺序排列，
    /// 起始下标指向当前在用项；分片索引缺失或地址不支持中转的目标在内核侧自然落空。
    /// HDR/杜比/Hi-Res 标记为受限，内核将直接拒绝无缝切换，由应用走传统重载。
    /// </summary>
    public static MpvSeamlessTarget? BuildSeamlessTarget(
        DashSegmentInformation segment,
        IReadOnlyList<RelayUpstream> upstreams,
        int current,
        IReadOnlyDictionary<string, string> headers,
        string? title,
        MpvSeamlessRestrictions restrictions)
    {
        if (upstreams.Count == 0)
        {
            return null;
        }

        return new()
        {
            Upstreams = upstreams,
            Current = current,
            Headers = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase),
            Initialization = DashByteRange.TryParse(segment.Initialization, out var initialization) ? initialization : null,
            IndexRange = DashByteRange.TryParse(segment.IndexRange, out var indexRange) ? indexRange : null,
            Title = title,
            Restrictions = restrictions,
        };
    }

    /// <summary>
    /// 无感切换的格式限制：HDR（含 qn125）/杜比视界与杜比音效（qn126、dvh1/dvhe、杜比音轨）
    /// /Hi-Res 无损音轨不在无感范围。点播接口以 qn 标出 HDR 与杜比视界，不看 EOTF。
    /// </summary>
    public static MpvSeamlessRestrictions GetRestrictions(int quality, bool isHdr, bool isDolbyAudio, bool isHiResAudio, string? codecs)
    {
        var restrictions = MpvSeamlessRestrictions.None;
        if (isHdr || quality == AdaptiveQualityThresholds.HdrQuality)
        {
            restrictions |= MpvSeamlessRestrictions.Hdr;
        }

        if (quality == AdaptiveQualityThresholds.DolbyVisionQuality || isDolbyAudio
            || codecs?.Contains("dvh1", StringComparison.OrdinalIgnoreCase) == true
            || codecs?.Contains("dvhe", StringComparison.OrdinalIgnoreCase) == true)
        {
            restrictions |= MpvSeamlessRestrictions.Dolby;
        }

        if (isHiResAudio)
        {
            restrictions |= MpvSeamlessRestrictions.Lossless;
        }

        return restrictions;
    }
}
