// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.PlaybackRouting;
using BiliCopilot.UI.Resolvers;
using Richasy.MpvKernel.Player;
using Richasy.MpvKernel.Player.Models;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 解析器候选选择基质（MediaSourceResolverBase）的行为验证：
/// 有序候选与手动单选一致、已试地址被绕开、中转自行换节点后的快照对账、
/// 过期地址不归咎、内核中转源的起始下标与头部合成。
/// 主机名逐用例唯一，避免共享的会话级失败冷却串扰。
/// </summary>
public sealed class ResolverStreamSelectionTests
{
    private static int _hostSerial;

    private static string Host()
        => "h" + Interlocked.Increment(ref _hostSerial).ToString(System.Globalization.CultureInfo.InvariantCulture) + ".bilivideo.com";

    private static string KeyOf(string url) => new Uri(url).Host.TrimEnd('.').ToLowerInvariant();

    private static string Url(string host, int index = 0)
        => $"https://{host}/video/{index}?deadline=4102444800";

    private sealed class TestResolver : MediaSourceResolverBase
    {
        public override Task<MpvMediaSource> GetSourceAsync() => throw new NotImplementedException();
        public override IMpvMediaSourceResolver Clone() => throw new NotImplementedException();

        public string? Select(PlaybackStreamKind kind, string? baseUrl, IEnumerable<string>? backups,
            PlaybackRoutePreference preference = PlaybackRoutePreference.Auto, string? previousHost = null)
            => SelectStreamUrl(kind, baseUrl, backups, preference, withoutP2P: false, previousHost);

        public void Publish(int quality = 80, int videoBandwidth = 0, int audioBandwidth = 0)
            => PublishStreamSelection(quality, videoBandwidth, audioBandwidth, standardAudioBandwidth: 0);

        public void ResetSelection() => ResetStreamSelection();

        public void CopyTriedTo(TestResolver target) => CopyTriedStreamUrlsTo(target);

        public void AdoptFrom(TestResolver fresh) => AdoptStreamSelectionFrom(fresh);

        public MpvRelaySource? RelaySource(string userAgent, IReadOnlyDictionary<string, string> headers)
            => CreateRelaySource(userAgent, headers);
    }

    [Fact]
    public void Select_FirstCandidateMatchesManualOrdering()
    {
        var resolver = new TestResolver();
        var host = Host();
        var primary = Url(host);
        var backup = "https://upos-sz-mirrorali.bilivideo.com/video/1?deadline=4102444800";
        var selected = resolver.Select(PlaybackStreamKind.Video, primary, [backup], PlaybackRoutePreference.Ali);
        Assert.Equal(backup, selected);
    }

    [Fact]
    public void Publish_ReportsUntriedRemainingCounts()
    {
        var resolver = new TestResolver();
        var v1 = Url(Host(), 1);
        var v2 = Url(Host(), 2);
        var a1 = Url(Host(), 1);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Select(PlaybackStreamKind.Audio, a1, null);
        resolver.Publish();
        var streams = resolver.CurrentStreams;
        Assert.NotNull(streams);
        Assert.Equal(v1, streams!.Video?.Url);
        Assert.Equal(1, streams.VideoRemaining);
        Assert.Equal(0, streams.AudioRemaining);
    }

    [Fact]
    public void MoveToNextStream_AdvancesAndCoolsFailedHost()
    {
        var resolver = new TestResolver();
        var host = Host();
        var v1 = Url(host, 1);
        var v2 = Url(host, 2);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Publish();
        var next = resolver.MoveToNextStream(PlaybackStreamKind.Video);
        Assert.NotNull(next);
        Assert.Equal(v2, next!.Url);
        Assert.Equal(v2, resolver.CurrentStreams?.Video?.Url);
        Assert.Equal(0, resolver.CurrentStreams?.VideoRemaining);
        // 被放弃的主机进入会话级冷却。
        Assert.True(CdnHostHealth.Session.IsCoolingDown(KeyOf(v1), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void MoveToNextStream_NoUntriedLeft_ReturnsNullButStillRejects()
    {
        var resolver = new TestResolver();
        var host = Host();
        var v1 = Url(host, 1);
        resolver.Select(PlaybackStreamKind.Video, v1, null);
        resolver.Publish();
        var next = resolver.MoveToNextStream(PlaybackStreamKind.Video);
        Assert.Null(next);
        Assert.True(CdnHostHealth.Session.IsCoolingDown(KeyOf(v1), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void TriedUrls_AreSkippedOnLaterSelects()
    {
        var resolver = new TestResolver();
        var host1 = Host();
        var host2 = Host();
        var v1 = Url(host1, 1);
        var v2 = Url(host2, 2);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Publish();
        resolver.MoveToNextStream(PlaybackStreamKind.Video);
        // 同媒体再次取源（候选表重建）：已试的 v1 被绕开，即使它本来排在前面。
        var reselected = resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        Assert.Equal(v2, reselected);
    }

    [Fact]
    public void NoteRelayFailover_ReconcilesCurrentAndBlamesFailed()
    {
        var resolver = new TestResolver();
        var host1 = Host();
        var host2 = Host();
        var v1 = Url(host1, 1);
        var v2 = Url(host2, 2);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Publish();
        var reconciled = resolver.NoteRelayFailover(PlaybackStreamKind.Video, v1, v2, blame: true);
        Assert.True(reconciled);
        Assert.Equal(v2, resolver.CurrentStreams?.Video?.Url);
        Assert.True(CdnHostHealth.Session.IsCoolingDown(KeyOf(v1), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void NoteRelayFailover_WithoutBlame_DoesNotCoolHost()
    {
        var resolver = new TestResolver();
        var host1 = Host();
        var host2 = Host();
        var v1 = Url(host1, 1);
        var v2 = Url(host2, 2);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Publish();
        // 过期地址不算节点的错：只跟随，不冷却。
        var reconciled = resolver.NoteRelayFailover(PlaybackStreamKind.Video, v1, v2, blame: false);
        Assert.True(reconciled);
        Assert.False(CdnHostHealth.Session.IsCoolingDown(KeyOf(v1), DateTimeOffset.UtcNow));
    }

    [Fact]
    public void NoteRelayFailover_UnknownUrl_IsRejected()
    {
        var resolver = new TestResolver();
        var v1 = Url(Host(), 1);
        resolver.Select(PlaybackStreamKind.Video, v1, null);
        resolver.Publish();
        Assert.False(resolver.NoteRelayFailover(PlaybackStreamKind.Video, "https://foreign.example/x", "https://foreign.example/y", blame: true));
    }

    [Fact]
    public void RelaySource_StartsAtCurrentCandidateWithHeaders()
    {
        var resolver = new TestResolver();
        var v1 = Url(Host(), 1);
        var v2 = Url(Host(), 2);
        var a1 = Url(Host(), 1);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Select(PlaybackStreamKind.Audio, a1, null);
        resolver.Publish();
        var relay = resolver.RelaySource("TestAgent/1.0", new Dictionary<string, string> { ["Referer"] = "https://www.bilibili.com" });
        Assert.NotNull(relay);
        Assert.NotNull(relay!.Video);
        Assert.Equal(0, relay.Video!.Current);
        Assert.Equal(2, relay.Video.Upstreams.Count);
        Assert.Equal(v1, relay.Video.Upstreams[0].Url);
        Assert.Equal(v2, relay.Video.Upstreams[1].Url);
        Assert.NotNull(relay.Audio);
        Assert.Single(relay.Audio!.Upstreams);
        Assert.Equal("TestAgent/1.0", relay.Headers?["User-Agent"]);
        Assert.Equal("https://www.bilibili.com", relay.Headers?["Referer"]);
    }

    [Fact]
    public void RelaySource_AfterMove_StartsAtAdvancedIndex()
    {
        var resolver = new TestResolver();
        var v1 = Url(Host(), 1);
        var v2 = Url(Host(), 2);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Publish();
        resolver.MoveToNextStream(PlaybackStreamKind.Video);
        var relay = resolver.RelaySource("ua", new Dictionary<string, string>());
        Assert.NotNull(relay?.Video);
        // 起始下标指向推进后的当前候选，中转从新节点直接起播。
        Assert.Equal(1, relay!.Video!.Current);
    }

    [Fact]
    public void RelaySource_UnsupportedAddress_ReturnsNull()
    {
        var resolver = new TestResolver();
        // ftp 不在中转支持范围：整个源回退直放，绝不半成品中转。
        resolver.Select(PlaybackStreamKind.Video, "ftp://cdn.example/v", null);
        resolver.Publish();
        Assert.Null(resolver.RelaySource("ua", new Dictionary<string, string>()));
    }

    [Fact]
    public void ResetSelection_ClearsTriedUrls()
    {
        var resolver = new TestResolver();
        var host = Host();
        var v1 = Url(host, 1);
        resolver.Select(PlaybackStreamKind.Video, v1, null);
        resolver.Publish();
        resolver.MoveToNextStream(PlaybackStreamKind.Video);
        resolver.ResetSelection();
        // 换新媒体后同一地址可以重新成为首选。
        var reselected = resolver.Select(PlaybackStreamKind.Video, v1, null);
        Assert.Equal(v1, reselected);
        Assert.Null(resolver.CurrentStreams);
    }

    [Fact]
    public void CopyTriedUrls_CloneSkipsFailedAddressesFromStart()
    {
        var resolver = new TestResolver();
        var host = Host();
        var v1 = Url(host, 1);
        var v2 = Url(host, 2);
        resolver.Select(PlaybackStreamKind.Video, v1, [v2]);
        resolver.Publish();
        resolver.MoveToNextStream(PlaybackStreamKind.Video);
        var fresh = new TestResolver();
        resolver.CopyTriedTo(fresh);
        // 刷新克隆从一开始就不落回已失败的 v1。
        var selected = fresh.Select(PlaybackStreamKind.Video, v1, [v2]);
        Assert.Equal(v2, selected);
    }

    [Fact]
    public void AdoptSelection_MigratesCandidatesAndSnapshot()
    {
        var main = new TestResolver();
        var fresh = new TestResolver();
        var v1 = Url(Host(), 1);
        var a1 = Url(Host(), 1);
        fresh.Select(PlaybackStreamKind.Video, v1, null);
        fresh.Select(PlaybackStreamKind.Audio, a1, null);
        fresh.Publish(quality: 116);
        main.AdoptFrom(fresh);
        var streams = main.CurrentStreams;
        Assert.NotNull(streams);
        Assert.Equal(v1, streams!.Video?.Url);
        Assert.Equal(a1, streams.Audio?.Url);
        Assert.Equal(116, streams.Quality);
    }

    [Fact]
    public void Deadline_ComesFromEarlierOfBothStreams()
    {
        var resolver = new TestResolver();
        var early = "https://" + Host() + "/v?deadline=4102440000";
        var late = "https://" + Host() + "/v?deadline=4102444800";
        resolver.Select(PlaybackStreamKind.Video, late, null);
        resolver.Select(PlaybackStreamKind.Audio, early, null);
        resolver.Publish();
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(4102440000), resolver.CurrentStreams?.Deadline);
    }
}
