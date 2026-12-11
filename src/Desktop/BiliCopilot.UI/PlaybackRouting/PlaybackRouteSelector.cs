// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.PlaybackRouting;

internal static class PlaybackRouteSelector
{
    /// <summary>
    /// 有序候选表：偏好匹配者在前，其余按风险与失败冷却降权，同位次保持 API 返回顺序。
    /// 中转层用它搭建候选表，使自动换节点的顺序与手动选择的第一候选一致。
    /// </summary>
    public static IReadOnlyList<StreamCandidate> SelectOrdered(string? baseUrl, IEnumerable<string>? backupUrls,
        PlaybackRoutePreference preference = PlaybackRoutePreference.Auto, bool withoutP2P = false, string? previousHost = null,
        CdnHostHealth? health = null, DateTimeOffset? now = null)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<(string Url, string HostKey, bool IsRisky, bool IsPrimary)>();
        foreach (var url in new[] { baseUrl }.Concat(backupUrls ?? []))
        {
            if (url is not null
                && Uri.TryCreate(url, UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                && seen.Add(url))
            {
                var hostKey = uri.Host.TrimEnd('.').ToLowerInvariant();
                entries.Add((url, hostKey, IsRiskyHost(hostKey), url == baseUrl));
            }
        }

        if (withoutP2P)
        {
            var lowerRisk = entries.Where(static entry => !entry.IsRisky).ToList();
            if (lowerRisk.Count > 0)
            {
                entries = lowerRisk;
            }
        }

        var preferredFlags = entries.Select(entry => preference switch
        {
            PlaybackRoutePreference.Primary => entry.IsPrimary,
            PlaybackRoutePreference.Backup => !entry.IsPrimary,
            _ => MatchesProvider(entry.HostKey, preference),
        }).ToList();
        var hasPreferred = preferredFlags.Contains(true);
        var healthNow = now ?? DateTimeOffset.UtcNow;
        var avoidPrevious = preference is not (PlaybackRoutePreference.Primary or PlaybackRoutePreference.Backup);
        var normalizedPreviousHost = previousHost?.TrimEnd('.');
        return entries
            .Select((entry, index) =>
            {
                var cooling = health?.IsCoolingDown(entry.HostKey, healthNow) == true;
                return (Entry: entry, Cooling: cooling,
                    // 失败冷却中的主机不算偏好命中：节点在冷却就是不可用，用户的运营商偏好不复活它。
                    Rank: hasPreferred && (!preferredFlags[index] || cooling) ? 1 : 0);
            })
            .OrderBy(item => item.Rank)
            .ThenBy(item => (item.Entry.IsRisky ? 1 : 0) + (item.Cooling ? 2 : 0))
            .ThenBy(item => avoidPrevious && item.Entry.HostKey.Equals(normalizedPreviousHost, StringComparison.OrdinalIgnoreCase))
            .Select(item => new StreamCandidate(item.Entry.Url, item.Entry.HostKey, CdnHost.Classify(item.Entry.Url)))
            .ToList();
    }

    private static bool IsRiskyHost(string host)
        => Uri.CheckHostName(host) is UriHostNameType.IPv4 or UriHostNameType.IPv6
            || IsDomain(host, "szbdyd.com")
            || IsDomain(host, "mountaintoys.cn")
            || IsDomain(host, "qrstuvwxyzab.com")
            || IsDomain(host, "zhenidc.cn")
            || IsDomain(host, "mcdn.bilivideo.cn")
            || IsDomain(host, "mcdn.bilivideo.com")
            || IsDomain(host, "pcdn.bilivideo.cn")
            || IsDomain(host, "pcdn.bilivideo.com")
            || IsDomain(host, "gotcha.bilivideo.cn")
            || IsDomain(host, "gotcha.bilivideo.com");

    // Known service hosts from BiliPai 20017b1. Exact matches deliberately avoid
    // assigning providers to arbitrary lookalike hosts. No URL rewriting.
    private static bool MatchesProvider(string host, PlaybackRoutePreference preference)
        => preference switch
        {
            PlaybackRoutePreference.Ali => host is "upos-sz-mirrorali.bilivideo.com"
                or "upos-sz-mirroralib.bilivideo.com" or "upos-sz-mirroralio1.bilivideo.com"
                or "upos-sz-mirroraliov.bilivideo.com",
            PlaybackRoutePreference.Tencent => host is "upos-sz-mirrorcos.bilivideo.com"
                or "upos-sz-mirrorcosb.bilivideo.com" or "upos-sz-mirrorcoso1.bilivideo.com"
                or "upos-tf-all-tx.bilivideo.com" or "upos-sz-mirrorcosov.bilivideo.com",
            PlaybackRoutePreference.Huawei => host is "upos-sz-mirrorhw.bilivideo.com"
                or "upos-sz-mirrorhwb.bilivideo.com" or "upos-sz-mirrorhwo1.bilivideo.com"
                or "upos-sz-mirror08c.bilivideo.com" or "upos-sz-mirror08h.bilivideo.com"
                or "upos-sz-mirror08ct.bilivideo.com" or "upos-tf-all-hw.bilivideo.com"
                or "upos-sz-mirrorhwov.bilivideo.com",
            PlaybackRoutePreference.Overseas => host is "upos-hz-mirrorakam.akamaized.net"
                or "upos-sz-mirroraliov.bilivideo.com" or "upos-sz-mirrorcosov.bilivideo.com"
                or "upos-sz-mirrorhwov.bilivideo.com" or "cn-hk-eq-bcache-01.bilivideo.com",
            _ => false,
        };

    private static bool IsDomain(string host, string domain)
        => host.Equals(domain, StringComparison.OrdinalIgnoreCase)
            || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}

// Stored numeric values are stable; append new choices rather than reordering.
internal enum PlaybackRoutePreference
{
    Auto = 0,
    Primary = 1,
    Backup = 2,
    Ali = 3,
    Tencent = 4,
    Huawei = 5,
    Overseas = 6,
}
