// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadFileNameTests
{
    [Theory]
    [InlineData("[P02]海边.mp4", "海边", "P02", 2, 0)]
    [InlineData("作者/视频/旅行 [BV123]/P02 - 海边 [q80 AVC].mp4", "海边", "P02", 2, 0)]
    [InlineData("合集/游记 [123]/02 - 旅行 [BV123] - P03 - 海边.mp4", "旅行 - P03 - 海边", "02", 2, 3)]
    [InlineData("02 - 旅行 [BV123].mp4", "旅行", "02", 2, 0)]
    [InlineData("番剧/剧名/02 - 集名.mp4", "集名", "02", 2, 0)]
    [InlineData("作者/TV Shows/剧名/Season 01/剧名 - S01E02 - 集名 [q16 AVC].mp4", "集名", "S01E02", 2, 0)]
    [InlineData("游记 - S01E02 - 旅行 - P10 - 海边.mp4", "旅行 - P10 - 海边", "S01E02", 2, 10)]
    [InlineData("视频/旅行 [BV123]/旅行 [BV123].mp4", "旅行", null, int.MaxValue, 0)]
    [InlineData("Movies/旅行/旅行.mp4", "旅行", null, int.MaxValue, 0)]
    public void ParsesEpisode(string path, string title, string? label, int number, int part)
    {
        Assert.Equal(title, DownloadFileName.Title(path, "旅行", null));
        Assert.Equal(label, DownloadFileName.PartLabel(path));
        Assert.Equal((number, part), DownloadFileName.Order(path));
    }

    [Fact]
    public void CollectionMetadataKeepsPartName()
        => Assert.Equal("旅行原名 - P02 - 海边", DownloadFileName.Title("02 - 旅行 [BV123] - P02 - 海边.mp4", "游记", "旅行原名"));

    [Fact]
    public void OnlyOneEpisodeOwnsEachSubtitleRegardlessOfArrivalOrder()
    {
        string[] paths = ["a/Foo.Bar.ai-zh.srt", "a/Foo [q16 AVC].mp4", "a/Foo.Bar [q80 AVC].mp4", "a/Foo.Bar [q16 AVC].mp4"];
        DownloadPlaybackFile[] files = [new(paths[1], "", "1", "1"), new(paths[2], "", "2", "2"), new(paths[3], "", "2", "2")];
        foreach (var outputs in new[] { paths, paths.Reverse().ToArray() })
        {
            var index = new DownloadArtifactIndex(outputs.Where(p => p.EndsWith(".mp4")), files);
            var groups = outputs.GroupBy(p => index.Key(p, p.EndsWith(".srt"))).ToDictionary(g => g.Key, g => g.ToArray());
            Assert.Equal(2, groups.Count);
            Assert.Equal([paths[1]], groups["1:1"]);
            Assert.Equal(3, groups["2:2"].Length);
            Assert.Contains(paths[0], groups["2:2"]);
        }
    }

    [Theory]
    [InlineData("a/Foo.Bar.srt", false)]
    [InlineData("a/Foo.Bar.ai-zh.srt", false)]
    [InlineData("b/Foo.ai-zh.srt", false)]
    [InlineData("a/Other.zh.srt", false)]
    [InlineData("a/Foo.zh-Hans.123.2.ass", true)]
    [InlineData("a/foo [q16 AVC].ai-zh.srt", true)]
    [InlineData("a/Foo.vtt", true)]
    public void RequiresSameDirectoryAndExactStem(string subtitle, bool matches)
    {
        const string video = "a/Foo [q16 AVC].mp4";
        var index = new DownloadArtifactIndex([video], []);
        Assert.Equal(matches, index.Matches(video, false, subtitle, true));
    }

    [Fact]
    public void ExactTitleWinsOverLanguageAndAmbiguousQualityRemainsSeparate()
    {
        string[] paths = ["Foo [q16 AVC].mp4", "Foo [q80 AVC].mp4", "Foo.en.mp4"];
        var index = new DownloadArtifactIndex(paths, paths.Select((p, i) => new DownloadPlaybackFile(p, "", "1", i.ToString())));
        Assert.Equal("1:2", index.Key("Foo.en.srt", true));
        Assert.Equal("1:0", index.Key("Foo [q16 AVC].ai-zh.srt", true));
        Assert.Equal("Foo.ai-zh.srt", index.Key("Foo.ai-zh.srt", true));
        Assert.Equal("Foo.ai-zh.srt", new DownloadArtifactIndex([], []).Key("Foo.ai-zh.srt", true));
    }

    [Fact]
    public void WorkFolderAndEpisodeFolderHaveDifferentScopes()
    {
        var show = Path.Combine("root", "TV Shows", "游记");
        var season = Path.Combine(show, "Season 02");
        var video = Path.Combine(season, "游记 - S02E03 - 旅行.mp4");
        Assert.Equal(show, DownloadFileName.Folder(video, false));
        Assert.Equal(season, DownloadFileName.Folder(video, true));
        Assert.Equal("S02E03", DownloadFileName.PartLabel(video));
        var work = Path.Combine("root", "作者", "视频", "旅行 [BV123]");
        Assert.Equal(work, DownloadFileName.Folder(Path.Combine(work, "P02 - 海边.mp4"), false));
        Assert.Null(DownloadFileName.Folder(null, false));
    }

    [Fact]
    public void IndexedVideoAndUnindexedAudioShareOneSubtitle()
    {
        const string video = "Foo [q80 AVC].mp4";
        var index = new DownloadArtifactIndex(["Foo.m4a", video], [new(video, "", "1", "2")]);
        Assert.Equal("1:2", index.Key("Foo.m4a", false));
        Assert.Equal("1:2", index.Key("Foo.ai-zh.srt", true));
    }

    [Fact]
    public void LibrarySubtitlesWithAndWithoutQualityShareOneCardAndPreferExactVersion()
    {
        const string stem = "TV Shows/剧名/Season 01/剧名 - S01E02 - 测试";
        const string low = stem + " [q16 AVC].mp4";
        const string high = stem + " [q80 AVC].mp4";
        const string standalone = stem + ".ai-zh.srt";
        const string versioned = stem + " [q16 AVC].ai-zh.srt";
        var index = new DownloadArtifactIndex([low, high], [new(low, "", "1", "2"), new(high, "", "1", "2")]);
        Assert.Equal("1:2", index.Key(standalone, true));
        Assert.Equal("1:2", index.Key(versioned, true));
        Assert.Equal(versioned, index.FindSubtitle(low, [standalone, versioned]));
        Assert.Equal(standalone, index.FindSubtitle(high, [versioned, standalone]));
    }

    [Theory]
    [InlineData("AVC", "")]
    [InlineData("avc", "")]
    [InlineData("HEVC", "")]
    [InlineData("AV1", "")]
    [InlineData("q80", "80")]
    [InlineData("q16 AVC", "16")]
    public void VersionMatchesExtrasWithoutTreatingCodecAsQuality(string suffix, string quality)
    {
        var video = $"Foo [{suffix}].mp4";
        var index = new DownloadArtifactIndex([video], [new(video, "", "1", "2")]);
        Assert.Equal(quality, DownloadFileName.FormatSuffix().Match(Path.GetFileNameWithoutExtension(video)).Groups[1].Value);
        Assert.Equal("1:2", index.Key("Foo.xml", false));
        Assert.Equal("1:2", index.Key("Foo.ai-zh.srt", true));
        Assert.Equal("Foo [BV123]", DownloadFileName.Stem("Foo [BV123].mp4"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DifferentOrMissingPartNeverSharesDanmakuOrAmbiguousSubtitle(bool indexed)
    {
        const string low = "a/Foo [q16 AVC].mp4";
        const string high = "a/Foo [q80 AVC].mp4";
        string[] copies = ["a/Foo [q16 AVC].xml", "a/Foo [q80 AVC].xml", "a/Foo.xml"];
        List<DownloadPlaybackFile> files = [new(low, "", "1", "2")];
        if (indexed)
            files.Add(new(high, "", "1", "3"));

        var index = new DownloadArtifactIndex([high, low, "a/Foo.m4a"], files);
        Assert.NotEqual(index.EpisodeKey(low, false), index.EpisodeKey(high, false));
        Assert.Equal(index.Key(high, false), index.Key("a/Foo [q80 AVC].zh.srt", true));
        Assert.Equal("a/Foo.zh.srt", index.Key("a/Foo.zh.srt", true));
        Assert.Equal("a/Foo.m4a", index.Key("a/Foo.m4a", false));
        Assert.Equal(3, index.DanmakuGroups(copies).Count());
        foreach (var selected in copies)
            Assert.Equal([selected], index.DanmakuDeletionPaths(copies, selected));
    }

    [Fact]
    public void OnlyConfirmedCopiesInOneDirectoryShareDisplayAndDeletion()
    {
        string[] videos = ["a/Foo [AVC].mp4", "a/Foo [AV1].mp4", "b/Foo [AVC].mp4"];
        string[] copies = ["a/Foo [AVC].xml", "a/Foo [AV1].xml", "a/Foo.xml", "b/Foo [AVC].xml", "a/Foo [HEVC].xml"];
        var index = new DownloadArtifactIndex(videos, videos.Select(path => new DownloadPlaybackFile(path, "", "1", "2")));
        Assert.NotEqual(index.EpisodeKey(videos[0], false), index.EpisodeKey(videos[2], false));
        Assert.Equal(3, index.DanmakuGroups(copies).Count());
        Assert.Equal(copies[..3], index.DanmakuDeletionPaths(copies, copies[1]));
        Assert.Equal([copies[3]], index.DanmakuDeletionPaths(copies, copies[3]));
        Assert.Equal([copies[4]], index.DanmakuDeletionPaths(copies, copies[4]));
    }

    [Fact]
    public void MissingIdentityCannotAuthorizeDeletingSiblingXml()
    {
        string[] copies = ["Foo [AVC].xml", "Foo.xml"];
        var index = new DownloadArtifactIndex(["Foo [AVC].mp4"], []);
        Assert.Equal(2, index.DanmakuGroups(copies).Count());
        Assert.Equal([copies[0]], index.DanmakuDeletionPaths(copies, copies[0]));
    }
}
