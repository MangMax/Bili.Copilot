// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.PlaybackRouting;
using BiliCopilot.UI.Resolvers;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Components;
using Richasy.BiliKernel.Models.Media;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 自适应清晰度（#264）的取流侧集成测试：四维决策挂接、钉档重载、
/// 候选权益过滤与无缝切换目标构建/采纳，均用假取流服务驱动真实 resolver。
/// </summary>
public sealed class AdaptiveResolverIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdaptiveStart_ProviderPicksInitialQuality_AndSkipsLastSelectedWrite(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [Segment("80", "https://v.example/high"), Segment("64", "https://v.example/mid"), Segment("32", "https://v.example/low")],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false), new(32, "480P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);
        var requested = false;
        adaptive.AdaptiveStartQualityProvider = (candidates, audioBandwidth, speed) =>
        {
            requested = true;
            Assert.True(audioBandwidth > 0);
            Assert.Equal([80, 64, 32], candidates.Select(c => c.Quality).ToArray());
            return 64;
        };

        var source = await resolver.GetSourceAsync();

        Assert.True(requested);
        Assert.Equal("https://v.example/mid", source.Url);
        Assert.Equal(64, resolver.CurrentStreams?.Quality);
        Assert.DoesNotContain(NavigationTestServices.Settings.Value.Keys,
            key => key is SettingNames.LastSelectedVideoQuality or SettingNames.LastSelectedPgcQuality);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdaptiveStart_NoProviderOrManualPreference_KeepsLegacySelection(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [Segment("80", "https://v.example/high"), Segment("64", "https://v.example/mid")],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);

        // 无宿主挂接：行为与既有偏好完全一致，取最高可用。
        var plain = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        Assert.Equal("https://v.example/high", (await plain.GetSourceAsync()).Url);

        // 手动指定清晰度的快照不询问四维决策。
        var manual = PlaybackRoutingResolverTests.CreateResolver(pgc, service, preferQuality: 64);
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(manual);
        adaptive.AdaptiveStartQualityProvider = (_, _, _) => 32;
        Assert.Equal("https://v.example/mid", (await manual.GetSourceAsync()).Url);

        // 非「自动」偏好不询问四维决策。
        NavigationTestServices.Settings.Value = new() { [SettingNames.PreferQuality] = (int)PreferQualityType.High };
        var high = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        var adaptiveHigh = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(high);
        var asked = false;
        adaptiveHigh.AdaptiveStartQualityProvider = (_, _, _) => { asked = true; return 64; };
        Assert.Equal("https://v.example/high", (await high.GetSourceAsync()).Url);
        Assert.False(asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdaptiveCandidates_ExcludeHdrDolbyEightK_AndVipLocked(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [Segment("127", "https://v.example/uhd8k", width: 7680, height: 4320), Segment("126", "https://v.example/dv"), Segment("125", "https://v.example/hdr"),
                Segment("116", "https://v.example/vip"), Segment("80", "https://v.example/high"), Segment("64", "https://v.example/mid")],
            [Segment("30280", "https://a.example/audio")],
            [new(127, "8K", false, false), new(126, "DV", false, false), new(125, "HDR", false, false),
                new(116, "1080P+", true, false), new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        await resolver.GetSourceAsync();

        var candidates = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver).GetAdaptiveCandidates();

        // HDR/杜比视界/8K 结构性排除；非会员账号拿不到会员档。
        Assert.Equal([80, 64], candidates.Select(c => c.Quality).ToArray());
        Assert.All(candidates, candidate => Assert.True(candidate.IsEligible));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Refresh_PinsAdaptiveTargetQuality(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [Segment("80", "https://v.example/high"), Segment("64", "https://v.example/mid")],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);
        adaptive.AdaptiveStartQualityProvider = (_, _, _) => 80;
        Assert.Equal("https://v.example/high", (await resolver.GetSourceAsync()).Url);

        // 自适应降档钉住目标：刷新取源必须按目标档位出流，而不是当前播放的 80。
        resolver.SetAdaptiveTargetQuality(64);
        var refreshed = await resolver.RefreshSourceAsync(CancellationToken.None);

        Assert.Equal("https://v.example/mid", refreshed.Url);
        Assert.Equal(64, resolver.CurrentStreams?.Quality);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuildSeamlessTarget_OrderedUpstreams_AndRestrictions(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [IndexedSegment("80", "https://v.example/high", ["https://backup.example/high"]), IndexedSegment("64", "https://v.example/mid", [])],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        await resolver.GetSourceAsync();
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);

        var target = adaptive.BuildSeamlessVideoTarget(64);

        Assert.NotNull(target);
        Assert.Equal(Richasy.MpvKernel.Player.Models.MpvSeamlessRestrictions.None, target!.Restrictions);
        Assert.NotNull(target.Initialization);
        Assert.NotNull(target.IndexRange);
        Assert.Equal("https://v.example/mid", target.Upstreams[0].Url);
        Assert.Equal(0, target.Current);
        Assert.NotNull(target.Headers);
        Assert.Equal("https://www.bilibili.com", target.Headers["Referer"]);

        // 目标档含主备地址时按尝试顺序全量入表。
        var high = adaptive.BuildSeamlessVideoTarget(80);
        Assert.Equal(2, high!.Upstreams.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdoptSeamlessVideoStream_SwitchesSnapshotAndPinsQuality(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [IndexedSegment("80", "https://v.example/high", []), IndexedSegment("64", "https://v.example/mid", ["https://backup.example/mid"])],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        await resolver.GetSourceAsync();
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);
        Assert.Equal(80, resolver.CurrentStreams?.Quality);

        Assert.NotNull(adaptive.BuildSeamlessVideoTarget(64));
        adaptive.AdoptSeamlessVideoStream(64);

        var streams = resolver.CurrentStreams;
        Assert.Equal(64, streams?.Quality);
        Assert.Equal("https://v.example/mid", streams?.Video?.Url);
        Assert.Equal(1, streams?.VideoRemaining);
        Assert.Equal(64, resolver.GetAdaptiveTargetQuality());

        // 采纳后的刷新钉住新档位（URL 是 64 档的备份而非 80 档地址——
        // 刷新按既有规则避开在用主机，档位不出错即钉档生效），不回退到采纳前的 80。
        var refreshed = await resolver.RefreshSourceAsync(CancellationToken.None);
        Assert.Equal("https://backup.example/mid", refreshed.Url);
        Assert.Equal(64, resolver.CurrentStreams?.Quality);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BuildSeamlessTarget_MissingIndexOrUnsupportedAddress_ReturnsNull(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [Segment("80", "https://v.example/high", []), IndexedSegment("64", "https://v.example/mid", [])],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        await resolver.GetSourceAsync();
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);

        // 80 档的分片索引缺失（helper 不填 initialization/indexRange），内核无从预取，目标落空。
        Assert.Null(adaptive.BuildSeamlessVideoTarget(80));
        Assert.NotNull(adaptive.BuildSeamlessVideoTarget(64));
        // 不存在的档位落空。
        Assert.Null(adaptive.BuildSeamlessVideoTarget(32));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdoptSeamlessVideoStream_KernelSelectedUrlTakesPriority(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [IndexedSegment("80", "https://v.example/high", []), IndexedSegment("64", "https://v.example/mid", ["https://backup.example/mid"])],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        await resolver.GetSourceAsync();
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);
        Assert.NotNull(adaptive.BuildSeamlessVideoTarget(64));

        // 内核预取阶段首个节点失败、轮换到备份节点：提交时目标流注册在备份上，
        // 选择快照必须跟随内核事实而非候选表首个未试项。
        adaptive.AdoptSeamlessVideoStream(64, "https://backup.example/mid");

        var streams = resolver.CurrentStreams;
        Assert.Equal("https://backup.example/mid", streams?.Video?.Url);
        Assert.Equal(64, streams?.Quality);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdoptSeamlessVideoStream_UnknownOrMissingKernelUrl_FallsBackToUntriedGuess(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [IndexedSegment("80", "https://v.example/high", []), IndexedSegment("64", "https://v.example/mid", ["https://backup.example/mid"])],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service);
        await resolver.GetSourceAsync();
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);
        Assert.NotNull(adaptive.BuildSeamlessVideoTarget(64));

        // 中继统计不可用（null）或地址不属于本候选表：回退既有猜测，对账循环兜底。
        adaptive.AdoptSeamlessVideoStream(64, "https://stranger.example/not-in-table");
        Assert.Equal("https://v.example/mid", resolver.CurrentStreams?.Video?.Url);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AdoptSeamlessVideoStream_OnlyKernelCanReselectRejectedUrl(bool pgc, bool kernelConfirmed)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        const string first = "https://reselection.example/first";
        const string backup = "https://reselection.example/backup";
        var service = PlaybackRoutingResolverTests.CreateService(
            [IndexedSegment("80", first, [backup]), IndexedSegment("64", "https://lower.example/v", [])],
            [Segment("30280", "https://a.example/audio")],
            [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service, preferQuality: 80);
        Assert.Equal(first, (await resolver.GetSourceAsync()).Url);
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);
        Assert.Equal(backup, resolver.MoveToNextStream(PlaybackStreamKind.Video)?.Url);
        adaptive.AdoptSeamlessVideoStream(64);
        Assert.Equal(1, adaptive.BuildSeamlessVideoTarget(80)!.Current);

        adaptive.AdoptSeamlessVideoStream(80, kernelConfirmed ? first : null);

        Assert.Equal(kernelConfirmed ? first : backup, resolver.CurrentStreams?.Video?.Url);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyAudioList_AllowsVideoPlaybackAndSeamlessTarget(bool pgc)
    {
        NavigationTestServices.Settings.Value = new();
        NavigationTestServices.Current.Value = new() { [typeof(AccountViewModel)] = new AccountViewModel() };
        var service = PlaybackRoutingResolverTests.CreateService(
            [IndexedSegment("80", "https://video.example/high", []), IndexedSegment("64", "https://video.example/mid", [])],
            [], [new(80, "1080P", false, false), new(64, "720P", false, false)]);
        var resolver = PlaybackRoutingResolverTests.CreateResolver(pgc, service, preferQuality: 80);
        var source = await resolver.GetSourceAsync();

        Assert.Equal("https://video.example/high", source.Url);
        Assert.Null(source.Relay!.Audio);
        Assert.Null(resolver.CurrentStreams!.Audio);
        var adaptive = Assert.IsAssignableFrom<IAdaptiveQualityResolver>(resolver);
        Assert.Equal("https://video.example/mid", Assert.Single(adaptive.BuildSeamlessVideoTarget(64)!.Upstreams).Url);
    }

    private static DashSegmentInformation Segment(string id, string url, IList<string>? backups = null, int width = 1920, int height = 1080)
        => new(id, url, 1000, "video/mp4", "avc1.640028", width, height, "", "", backups ?? [], frameRate: "30");

    private static DashSegmentInformation IndexedSegment(string id, string url, IList<string> backups)
        => new(id, url, 1000, "video/mp4", "avc1.640028", 1920, 1080, "0-800", "801-1600", backups, frameRate: "30");
}
