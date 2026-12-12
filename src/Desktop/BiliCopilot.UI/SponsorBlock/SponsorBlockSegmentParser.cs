// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json;

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手接口响应解析器.
/// </summary>
public static class SponsorBlockSegmentParser
{
    // 同一哈希前缀会命中多个视频。社区响应必须同时匹配 BV 号和分 P，不能套用旧接口的缺省 cid 规则。
    internal static SponsorBlockParseResult ParseBucket(string json, string bvid, string cid)
    {
        try
        {
            var groups = JsonSerializer.Deserialize(json, SponsorBlockJsonContext.Default.ListSponsorBlockVideoGroup);
            if (groups is null || groups.Any(group => group?.Segments is null || string.IsNullOrWhiteSpace(group.VideoID)))
            {
                return SponsorBlockParseResult.Corrupt();
            }

            var matches = groups.Where(group => group.VideoID == bvid).SelectMany(group => group.Segments);
            return SponsorBlockParseResult.Success(CollectSegments(matches, cid, requireCid: true));
        }
        catch (JsonException)
        {
            return SponsorBlockParseResult.Corrupt();
        }
    }

    /// <summary>
    /// 解析接口返回的平铺片段数组，并区分「无数据」与「坏数据」.
    /// </summary>
    /// <param name="json">接口返回的 JSON 文本.</param>
    /// <param name="expectedCid">当前分 P 的 cid，用于过滤其他分 P 的片段.</param>
    /// <returns>解析结果：成功时含按开始时间排序的有效片段（可为空），失败时标记节点返回了坏数据.</returns>
    public static SponsorBlockParseResult ParseWithStatus(string? json, string? expectedCid = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            // 空响应体等同无数据（200+空体不应惩罚节点）.
            return SponsorBlockParseResult.Success(Array.Empty<SponsorBlockSegment>());
        }

        List<SponsorBlockSegmentDto>? items;
        try
        {
            items = JsonSerializer.Deserialize(json, SponsorBlockJsonContext.Default.ListSponsorBlockSegmentDto);
        }
        catch (JsonException)
        {
            // 200 但 JSON 畸形：节点返回了坏数据，与「该视频无片段」是两回事（#279）.
            return SponsorBlockParseResult.Corrupt();
        }

        if (items is null || items.Count == 0)
        {
            return SponsorBlockParseResult.Success(Array.Empty<SponsorBlockSegment>());
        }

        return SponsorBlockParseResult.Success(CollectSegments(items, expectedCid));
    }

    /// <summary>
    /// 解析接口返回的平铺片段数组.
    /// </summary>
    /// <param name="json">接口返回的 JSON 文本.</param>
    /// <param name="expectedCid">当前分 P 的 cid，用于过滤其他分 P 的片段.</param>
    /// <returns>按开始时间排序的有效可处理片段，解析失败时返回空列表.</returns>
    public static IReadOnlyList<SponsorBlockSegment> Parse(string? json, string? expectedCid = null)
        => ParseWithStatus(json, expectedCid).Segments;

    private static IReadOnlyList<SponsorBlockSegment> CollectSegments(IEnumerable<SponsorBlockSegmentDto> items, string? expectedCid, bool requireCid = false)
    {
        var segments = new List<SponsorBlockSegment>();
        foreach (var item in items)
        {
            if (item?.Segment is not { Length: >= 2 } range)
            {
                continue;
            }

            var start = range[0];
            var end = range[1];
            if (!SponsorBlockSegment.IsValidRange(start, end)
                || !IsSupportedActionType(item.ActionType)
                || !MatchesCid(item.Cid, expectedCid, requireCid))
            {
                continue;
            }

            segments.Add(new SponsorBlockSegment(
                SponsorBlockCategoryCatalog.FromApiName(item.Category),
                start,
                end,
                item.Uuid));
        }

        segments.Sort(static (left, right) =>
        {
            var result = left.Start.CompareTo(right.Start);
            return result != 0 ? result : left.End.CompareTo(right.End);
        });

        return segments;
    }

    /// <summary>
    /// 判断 actionType 是否属于自动处理范围.
    /// <para><c>poi</c> 表示高光时刻，需要保留；<c>full</c> 表示整段视频，应排除.</para>
    /// </summary>
    private static bool IsSupportedActionType(string? actionType)
    {
        if (string.IsNullOrWhiteSpace(actionType))
        {
            // 旧接口未返回 actionType 时按跳过处理.
            return true;
        }

        return actionType.Trim().ToLowerInvariant() switch
        {
            "skip" => true,
            "mute" => true,
            "poi" => true,
            _ => false,
        };
    }

    private static bool MatchesCid(JsonElement? cid, string? expectedCid, bool requireCid)
    {
        if (string.IsNullOrWhiteSpace(expectedCid) || cid is null)
        {
            return !requireCid;
        }

        var value = cid.Value.ValueKind switch
        {
            JsonValueKind.String => cid.Value.GetString(),
            JsonValueKind.Number => cid.Value.GetRawText(),
            _ => null,
        };

        return (!requireCid && string.IsNullOrEmpty(value))
            || string.Equals(value, expectedCid, StringComparison.Ordinal);
    }
}
