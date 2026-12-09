// RelayUpstream moved into Richasy.MpvKernel with the kernel consolidation; the test project
// fakes kernel types instead of referencing the kernel, so the relay plan links against this
// minimal copy of the kernel contract (same constructor validation, URL never logged).

namespace Richasy.MpvKernel.Relay
{
    public sealed class RelayUpstream
    {
        public RelayUpstream(string url, string label)
        {
            if (!IsSupported(url))
            {
                throw new ArgumentException("The upstream address must be an absolute http or https URL.", nameof(url));
            }

            Url = url;
            Label = label ?? string.Empty;
        }

        public string Url { get; }

        public string Label { get; }

        public static bool IsSupported(string? url)
            => Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

        public override string ToString() => Label;
    }

    // 中转吞吐观测：与内核 RelayThroughputObservation 形状一致的最小副本，
    // 测试只关心字节速率/时长/网络受限标记与递增序号。
    public sealed record RelayThroughputObservation(
        double BytesPerSecond,
        long Bytes,
        TimeSpan Duration,
        TimeSpan UpstreamWait,
        bool IsNetworkLimited,
        long Sequence,
        DateTimeOffset UpdatedAt)
    {
        public long SegmentId { get; init; }
    }
}

namespace Richasy.MpvKernel.Dash
{
    // 与内核 DashByteRange 形状一致的最小副本：闭区间，非法范围拒绝构造。
    public readonly record struct DashByteRange
    {
        public DashByteRange(long first, long last)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(first);
            ArgumentOutOfRangeException.ThrowIfLessThan(last, first);
            ArgumentOutOfRangeException.ThrowIfEqual(last, long.MaxValue);
            First = first;
            Last = last;
        }

        public long First { get; }

        public long Last { get; }

        public long Length => Last - First + 1;

        public static bool TryParse(string? value, out DashByteRange range)
        {
            range = default;
            if (value is null) return false;
            var dash = value.IndexOf('-');
            if (dash <= 0
                || !long.TryParse(value.AsSpan(0, dash), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var first)
                || !long.TryParse(value.AsSpan(dash + 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var last)
                || first < 0 || last < first || last == long.MaxValue) return false;
            range = new(first, last);
            return true;
        }
    }
}

namespace Richasy.MpvKernel.Player.Models
{
    [Flags]
    public enum MpvSeamlessRestrictions
    {
        None = 0,
        Live = 1,
        Hdr = 2,
        Dolby = 4,
        Lossless = 8,
    }

    public enum MpvSeamlessSwitchStatus
    {
        Switched,
        NotSupported,
        Failed,
        Cancelled,
    }

    public enum MpvSeamlessSwitchReason
    {
        None,
        Paused,
        MissingMetadata,
        RestrictedFormat,
        RelayUnavailable,
        PlaybackUnavailable,
        NoKeyFrame,
        PreparationTimeout,
        WaitTimeout,
        PlaybackChanged,
        Superseded,
        Seeked,
        SpeedChanged,
        CallerCancelled,
        Disposed,
        PreparationFailed,
        TrackOperationFailed,
        MissedBoundary,
    }

    // 与内核 MpvSeamlessSwitchResult 形状一致的最小副本：策略只读状态/原因。
    public sealed record MpvSeamlessSwitchResult(
        MpvSeamlessSwitchStatus Status,
        MpvSeamlessSwitchReason Reason,
        int? TrackId = null,
        double? SwitchTimeSeconds = null,
        double? SelectionPositionSeconds = null,
        TimeSpan Preparation = default,
        TimeSpan BoundaryWait = default,
        int PreparationFailovers = 0)
    {
        public bool IsSuccess => Status == MpvSeamlessSwitchStatus.Switched;

        public long PreloadedBytes { get; init; }

        public long AudioOpeningGapBytes { get; init; }

        public long AdditionalOpeningBytes { get; init; }

        public TimeSpan OpeningPreparation { get; init; }
    }

    // 与内核 MpvSeamlessTarget 形状一致的最小副本：只承载切换所需的字段。
    public sealed class MpvSeamlessTarget
    {
        public required IReadOnlyList<Richasy.MpvKernel.Relay.RelayUpstream> Upstreams { get; init; }

        public int Current { get; init; }

        public IReadOnlyDictionary<string, string>? Headers { get; init; }

        public Richasy.MpvKernel.Dash.DashByteRange? Initialization { get; init; }

        public Richasy.MpvKernel.Dash.DashByteRange? IndexRange { get; init; }

        public string? Title { get; init; }

        public MpvSeamlessRestrictions Restrictions { get; init; }
    }
}
