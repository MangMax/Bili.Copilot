using BiliCopilot.UI.Resolvers;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 按编码记忆的解码能力上限（#264）：过载记忆/清除/过期/序列化容错。
/// </summary>
public sealed class AdaptiveDeviceMemoryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly Guid Playback = Guid.NewGuid();

    private static void NoNotify(AdaptiveDeviceMemoryEvent _) { }

    [Fact]
    public void OverloadStaysPendingUntilConfirmedAcrossPlaybacks()
    {
        // 单次播放内的重复丢帧不写入记忆：需要跨媒体证据确认才生效，
        // 避免偶发卡顿把设备永久钉在低档位。
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        Assert.Equal(0, memory.Read("hevc", hardware: true, Now, NoNotify));

        memory.Overloaded("hevc", hardware: true, 1000, Guid.NewGuid(), Now, NoNotify);
        Assert.Equal(1000, memory.Read("hevc", hardware: true, Now, NoNotify));
        Assert.Equal(0, memory.Read("avc", hardware: true, Now, NoNotify));
        Assert.Equal(0, memory.Read("hevc", hardware: false, Now, NoNotify));
    }

    [Fact]
    public void FirstOverloadWithinSamePlaybackStaysPending()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        Assert.Equal(0, memory.Read("hevc", hardware: true, Now, NoNotify));
    }

    [Fact]
    public void StoredMemoryKeepsTheLowestObservedRate()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        memory.Overloaded("hevc", hardware: true, 800, Guid.NewGuid(), Now, NoNotify);
        Assert.Equal(800, memory.Read("hevc", hardware: true, Now, NoNotify));
        memory.Overloaded("hevc", hardware: true, 1500, Playback, Now, NoNotify);
        Assert.Equal(800, memory.Read("hevc", hardware: true, Now, NoNotify));
    }

    [Fact]
    public void OverloadFromAnotherPlaybackStoresImmediately()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        memory.Overloaded("hevc", hardware: true, 900, Guid.NewGuid(), Now, NoNotify);
        Assert.Equal(900, memory.Read("hevc", hardware: true, Now, NoNotify));
    }

    [Fact]
    public void MemoryExpiresAfterSevenDays()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        memory.Overloaded("hevc", hardware: true, 1000, Guid.NewGuid(), Now, NoNotify);
        Assert.Equal(1000, memory.Read("hevc", hardware: true, Now.AddDays(6), NoNotify));
        Assert.Equal(0, memory.Read("hevc", hardware: true, Now.AddDays(8), NoNotify));
    }

    [Fact]
    public void ClearRemovesMemory()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        memory.Overloaded("hevc", hardware: true, 1000, Guid.NewGuid(), Now, NoNotify);
        Assert.True(memory.Clear("hevc", hardware: true, NoNotify));
        Assert.Equal(0, memory.Read("hevc", hardware: true, Now, NoNotify));
    }

    [Fact]
    public void UnknownCodecIsIgnored()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("vp9", hardware: true, 1000, Playback, Now, NoNotify);
        Assert.Equal(0, memory.Read("vp9", hardware: true, Now, NoNotify));
    }

    [Fact]
    public void SerializeRoundTripsEntries()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        memory.Overloaded("hevc", hardware: true, 800, Guid.NewGuid(), Now, NoNotify);
        var parsed = AdaptiveDeviceMemory.Parse(memory.Serialize());
        Assert.Equal(800, parsed.Read("hevc", hardware: true, Now, NoNotify));
    }

    [Fact]
    public void ParseToleratesCorruptJson()
    {
        Assert.NotNull(AdaptiveDeviceMemory.Parse(null));
        Assert.NotNull(AdaptiveDeviceMemory.Parse(""));
        Assert.NotNull(AdaptiveDeviceMemory.Parse("{broken"));
        Assert.NotNull(AdaptiveDeviceMemory.Parse("{\"version\":2}"));
        Assert.Equal(0, AdaptiveDeviceMemory.Parse("{\"version\":2}").Read("avc", true, Now, NoNotify));
    }

    [Fact]
    public void SettingsChangeInvalidatesMemory()
    {
        var memory = new AdaptiveDeviceMemory();
        memory.SyncSettings(1, 1, NoNotify);
        memory.Overloaded("hevc", hardware: true, 1000, Playback, Now, NoNotify);
        memory.Overloaded("hevc", hardware: true, 1000, Guid.NewGuid(), Now, NoNotify);
        Assert.True(memory.SyncSettings(2, 1, NoNotify));
        Assert.Equal(0, memory.Read("hevc", hardware: true, Now, NoNotify));
    }

    [Fact]
    public void StablePlaybackClearsMemoryThroughStabilityTracker()
    {
        var stability = new AdaptiveDeviceStability();
        var cleared = false;
        for (var i = 0; i < 80 && !cleared; i++)
        {
            cleared = stability.OnSample(TimeSpan.FromSeconds(i), "hevc", true, 1200, 1000, valid: true, overloaded: false);
        }

        Assert.True(cleared);
    }

    [Fact]
    public void StabilityTrackerResetsOnOverload()
    {
        var stability = new AdaptiveDeviceStability();
        for (var i = 0; i < 50; i++)
        {
            stability.OnSample(TimeSpan.FromSeconds(i), "hevc", true, 1200, 1000, valid: true, overloaded: false);
        }

        Assert.False(stability.OnSample(TimeSpan.FromSeconds(50), "hevc", true, 1200, 1000, valid: true, overloaded: true));
        Assert.False(stability.OnSample(TimeSpan.FromSeconds(51), "hevc", true, 1200, 1000, valid: true, overloaded: false));
    }

    [Fact]
    public void StabilityDoesNotClearWhenPixelRateBelowMemory()
    {
        var stability = new AdaptiveDeviceStability();
        var cleared = false;
        for (var i = 0; i < 80 && !cleared; i++)
        {
            cleared = stability.OnSample(TimeSpan.FromSeconds(i), "hevc", true, 800, 1000, valid: true, overloaded: false);
        }

        Assert.False(cleared);
    }
}
