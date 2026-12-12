// Copyright (c) Bili Copilot. All rights reserved.

using System.Net.Http.Headers;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 用户选择的安装包下载源.
/// </summary>
public enum UpdateDownloadMode
{
    Auto,
    GitHub,
    Mirrors,
}

/// <summary>
/// 一次加速源探测的结果.
/// </summary>
/// <param name="Url">被探测的地址.</param>
/// <param name="Succeeded">是否可用（HTTP 200/206 且拿到数据）.</param>
/// <param name="ElapsedMs">耗时，单位毫秒.</param>
/// <param name="SupportsRange">是否支持 Range 分段.</param>
/// <param name="TotalBytes">探测到的文件总大小；未知时为 0.</param>
public sealed record UpdateSourceProbe(
    string Url,
    bool Succeeded,
    long ElapsedMs,
    bool SupportsRange,
    long TotalBytes);

/// <summary>
/// 加速源候选链与选择策略.
/// </summary>
public static class UpdateSourcePolicy
{
    /// <summary>
    /// 确认 206 响应从本地文件末尾一直覆盖到远端文件末尾.
    /// </summary>
    public static bool IsCompleteResumeRange(long existing, ContentRangeHeaderValue? range)
        => existing > 0 && range is { Unit: "bytes", Length: > 0 }
            && range.From == existing && range.To == range.Length - 1;

    /// <summary>
    /// 选择下载模式允许的候选地址.
    /// </summary>
    public static IReadOnlyList<string> GetDownloadCandidates(
        string originalUrl,
        IEnumerable<string?> mirrorPrefixes,
        UpdateDownloadMode mode)
        => mode switch
        {
            UpdateDownloadMode.GitHub => (string[])[originalUrl],
            UpdateDownloadMode.Mirrors => BuildCandidates(originalUrl, mirrorPrefixes).Skip(1).ToArray(),
            _ => BuildCandidates(originalUrl, mirrorPrefixes),
        };

    /// <summary>按预计剩余耗时排序。同速时优先沿用上次成功的源，失败的源仅作兜底。</summary>
    public static IReadOnlyList<string> GetDownloadOrder(
        IReadOnlyList<UpdateSourceProbe> probes,
        string? rememberedUrl,
        string? originalUrl,
        Func<string, long>? partialLength = null)
        => Rank(probes, rememberedUrl, partialLength)
            .Append(originalUrl)
            .OfType<string>()
            .Concat(probes.Select(probe => probe.Url))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

    private static double RemainingCost(UpdateSourceProbe probe, Func<string, long>? partialLength)
    {
        var existing = probe.SupportsRange ? partialLength?.Invoke(probe.Url) ?? 0 : 0;
        return existing > 0 && existing < probe.TotalBytes
            ? probe.ElapsedMs * (1d - (double)existing / probe.TotalBytes)
            : probe.ElapsedMs;
    }

    /// <summary>仅在下载初期持续低于 128 KiB/s 时换源，避免放弃大段已下载内容。</summary>
    public static bool ShouldSwitchSource(TimeSpan elapsed, long existing, long written, long total)
        => elapsed >= TimeSpan.FromSeconds(10)
            && total > 0 && written < total / 20
            && written - existing < 128 * 1024 * elapsed.TotalSeconds;

    /// <summary>
    /// 构造候选地址链：直连在前，镜像按给定顺序依次拼接.
    /// </summary>
    /// <param name="originalUrl">GitHub 原始地址.</param>
    /// <param name="mirrorPrefixes">镜像前缀，gh-proxy 风格.</param>
    /// <returns>去重后的候选地址；原地址非法时返回空列表.</returns>
    public static IReadOnlyList<string> BuildCandidates(string? originalUrl, IEnumerable<string?>? mirrorPrefixes)
    {
        if (string.IsNullOrWhiteSpace(originalUrl))
        {
            return [];
        }

        var candidates = new List<string> { originalUrl };
        if (mirrorPrefixes is not null)
        {
            foreach (var prefix in mirrorPrefixes)
            {
                if (string.IsNullOrWhiteSpace(prefix))
                {
                    continue;
                }

                var normalized = prefix.Trim();
                if (!normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!normalized.EndsWith('/'))
                {
                    normalized += "/";
                }

                var candidate = normalized + originalUrl;
                if (!candidates.Contains(candidate, StringComparer.Ordinal))
                {
                    candidates.Add(candidate);
                }
            }
        }

        return candidates;
    }

    private static IEnumerable<string> Rank(
        IReadOnlyList<UpdateSourceProbe> probes, string? rememberedUrl, Func<string, long>? partialLength)
        => probes.Where(probe => probe.Succeeded)
            .OrderBy(probe => RemainingCost(probe, partialLength))
            .ThenByDescending(probe => probe.Url == rememberedUrl)
            .Select(probe => probe.Url);

    /// <summary>选出本次首选的可用源。</summary>
    public static string? Select(IReadOnlyList<UpdateSourceProbe>? probes, string? rememberedUrl)
        => probes is null ? null : Rank(probes, rememberedUrl, null).FirstOrDefault();
}
