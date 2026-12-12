// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.SponsorBlock;

/// <summary>
/// 空降助手片段缓存，按服务器、BV 号和分 P cid 隔离.
/// </summary>
public sealed class SponsorBlockSegmentCache
{
    private const int DefaultCapacity = 200;
    private readonly OrderedDictionary<(string Bvid, string Cid, string? Server), CacheEntry> _entries = new();
    private readonly Lock _lock = new();
    private readonly TimeSpan _timeToLive;
    private readonly int _capacity;

    /// <summary>
    /// Initializes a new instance of the <see cref="SponsorBlockSegmentCache"/> class.
    /// </summary>
    /// <param name="timeToLive">缓存有效期，默认五分钟.</param>
    /// <param name="capacity">最大缓存条目数.</param>
    public SponsorBlockSegmentCache(TimeSpan? timeToLive = null, int capacity = DefaultCapacity)
    {
        _timeToLive = timeToLive ?? TimeSpan.FromMinutes(5);
        _capacity = Math.Max(1, capacity);
    }

    /// <summary>
    /// 尝试读取仍然有效的缓存.
    /// </summary>
    /// <param name="bvid">视频 BV 号.</param>
    /// <param name="cid">分 P cid.</param>
    /// <param name="now">当前时间.</param>
    /// <param name="segments">命中的片段列表.</param>
    /// <param name="server">自定义服务器地址.</param>
    /// <returns>命中有效缓存时返回 <c>true</c>.</returns>
    public bool TryGet(string bvid, string cid, DateTimeOffset now, out IReadOnlyList<SponsorBlockSegment> segments, string? server = null)
    {
        segments = [];
        var key = (bvid, cid, server);

        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                return false;
            }

            if (now - entry.CreatedAt >= _timeToLive)
            {
                _entries.Remove(key);
                return false;
            }

            segments = entry.Segments;
            return true;
        }
    }

    /// <summary>
    /// 写入缓存.
    /// </summary>
    /// <param name="bvid">视频 BV 号.</param>
    /// <param name="cid">分 P cid.</param>
    /// <param name="segments">片段列表.</param>
    /// <param name="now">当前时间.</param>
    /// <param name="server">自定义服务器地址.</param>
    public void Set(string bvid, string cid, IReadOnlyList<SponsorBlockSegment> segments, DateTimeOffset now, string? server = null)
    {
        var key = (bvid, cid, server);

        lock (_lock)
        {
            // 覆盖已有分 P 时保留原插入顺序，只有新条目会触发淘汰。
            _entries[key] = new CacheEntry(segments, now);
            if (_entries.Count > _capacity)
            {
                _entries.RemoveAt(0);
            }
        }
    }

    /// <summary>清空缓存。</summary>
    public void Clear()
    {
        lock (_lock)
        {
            _entries.Clear();
        }
    }

    private readonly record struct CacheEntry(IReadOnlyList<SponsorBlockSegment> Segments, DateTimeOffset CreatedAt);
}
