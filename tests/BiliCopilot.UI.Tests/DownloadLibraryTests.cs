// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Danmaku;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadLibraryTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory();

    private string HistoryPath => Path.Combine(_directory.FullName, "history.json");

    private DownloadHistoryStore Open() => new(HistoryPath, NullLogger.Instance);

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public void OnlyAMissingHistoryImportsOldOutputIndexAndKeepsNewestIdentity()
    {
        var video = Path.Combine(_directory.FullName, "P01.mp4");
        File.WriteAllText(video, "video");
        File.WriteAllLines(Path.Combine(_directory.FullName, "BBDownT.outputs"),
            [$"1:1\t{video}", "broken", $"1:2\t{video}", $"1:3\t{video}.xml"]);

        var store = Open();
        var imported = Assert.Single(store.Read("video"));
        Assert.Equal(DownloadHistoryState.Missing, store.State);
        Assert.Equal("2", Assert.Single(imported.Media!).PartId);
        Assert.Equal([video], imported.Paths);

        Assert.True(store.Save([]));
        Assert.Empty(store.Read("video"));
        Assert.Equal(DownloadHistoryState.Loaded, store.State);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"Title":"Missing paths","Folder":"D","Detail":"video"}""")]
    [InlineData("""{"Title":"Null","Folder":"D","Detail":"video","Paths":[null]}""")]
    [InlineData("""{"Title":"Bad type","Folder":"D","Detail":"video","Paths":123}""")]
    [InlineData("""{"Title":"Bad path","Folder":"D","Detail":"video","Paths":["bad\u0000path"]}""")]
    public void BadEntriesDoNotHideTheirNeighborsAndOriginalSurvivesNextSave(string invalid)
    {
        var original = $$$"""
            [{"Title":"First","Folder":"D","Detail":"video","Paths":["a.mp4"]},
            {{{invalid}}},
            {"Title":"Last","Folder":"D","Detail":"video","Paths":["b.mp4"]}]
            """;
        File.WriteAllText(HistoryPath, original);
        var store = Open();
        var records = store.Read("video");
        Assert.Equal(["First", "Last"], records.Select(record => record.Title));
        Assert.Equal(DownloadHistoryState.Recovered, store.State);
        Assert.True(store.Save([.. records]));
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(_directory.FullName, "*.bak"))));
        Assert.Equal(2, Open().Read("video").Count);
    }

    [Theory]
    [InlineData("null", 0)]
    [InlineData("", 0)]
    [InlineData("""[{"Title":"Broken","Paths":["ab.mp4"]""", 0)]
    [InlineData("""[{"Title":"A","Detail":"B","Folder":"D","Paths":["ab.mp4"]}""", 1)]
    public void TruncatedHistoryPreservesCompleteEntriesAndBacksUpBeforeNewDownload(string original, int count)
    {
        File.WriteAllText(HistoryPath, original);
        var store = Open();
        var records = store.Read("video");
        Assert.Equal(count, records.Count);
        Assert.Equal(DownloadHistoryState.Recovered, store.State);
        Assert.True(store.Save([.. records, new("New", null, null, "B", "D", ["new.mp4"])]));
        Assert.Equal(original, File.ReadAllText(Assert.Single(Directory.GetFiles(_directory.FullName, "*.bak"))));
        Assert.Contains(Open().Read("video"), entry => entry.Title == "New");
    }

    [Fact]
    public void ReadingFailedIsDifferentFromMissingEvenWhenFileBecomesWritable()
    {
        const string original = """[{"Title":"A","Detail":"B","Folder":"D","Paths":["ab.mp4"]}]""";
        File.WriteAllText(HistoryPath, original);
        var store = Open();
        using (File.Open(HistoryPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Empty(store.Read("video"));
            Assert.Equal(DownloadHistoryState.Unavailable, store.State);
        }

        Assert.False(store.Save([]));
        Assert.Equal(original, File.ReadAllText(HistoryPath));
        Assert.Equal("A", Assert.Single(store.Read("video")).Title);
        Assert.Equal(DownloadHistoryState.Loaded, store.State);
    }

    [Fact]
    public void RegisteredPartsSurviveMissingIndexAndBadMediaRows()
    {
        var video = new DownloadPlaybackFile("P03.mp4", "Part", "1", "2", "4", "HD", "Original", 3);
        File.WriteAllText(HistoryPath, JsonSerializer.Serialize(new[]
        {
            new DownloadHistoryEntry("Series", null, null, "video", "D", [video.Path],
                [null!, video, new("unregistered.mp4", "", "5", "6")], "ss:1"),
        }));
        var store = Open();
        var restored = Assert.Single(store.Read("video"));
        Assert.Equal("ss:1", restored.GroupKey);
        Assert.Equal(video, Assert.Single(restored.Media!));
        Assert.True(store.Save([restored]));
        Assert.Equal(video, Assert.Single(Assert.Single(Open().Read("video")).Media!));
    }

    [Theory]
    [InlineData("<personal-project/>")]
    [InlineData("""<i><d p="1,1,20,255">mine</d></i>""")]
    public async Task DiscoveredXmlIsReadOnlyDuringCleanupAndRefresh(string personalContent)
    {
        var video = Path.Combine(_directory.FullName, "Project.mp4");
        var xml = Path.ChangeExtension(video, ".xml");
        File.WriteAllText(video, "video");
        File.WriteAllText(xml, personalContent);
        DownloadPlaybackFile[] files = [new(video, "Project", "1", "2")];
        var index = new DownloadArtifactIndex([video], files);

        Assert.Equal([video], index.Paths);
        Assert.Empty(index.DeletionPaths(xml));
        Assert.Equal([video], index.EpisodeFiles([video, xml], index.EpisodeKey(video, false)));
        if (personalContent.StartsWith("<i>", StringComparison.Ordinal))
        {
            Assert.Single(DownloadedDanmaku.Load(video));
            Assert.Single(DownloadedDanmaku.Load(video, xml));
        }

        var saved = await DownloadedDanmaku.SaveAsync(video, index, "<i/>"u8.ToArray(), CancellationToken.None);
        Assert.NotEqual(xml, saved);
        Assert.Equal("<i/>", File.ReadAllText(saved));
        var restored = new DownloadArtifactIndex([video, saved], files, [saved]);
        Assert.Equal(saved, restored.FindOwnedDanmaku(video));
        Assert.Equal(saved, await DownloadedDanmaku.SaveAsync(video, restored, "<i></i>"u8.ToArray(), CancellationToken.None));
        Assert.Equal("<i></i>", File.ReadAllText(saved));
        Assert.Equal([video, saved], restored.EpisodeFiles([video, xml, saved], restored.EpisodeKey(video, false)));
        Assert.Equal([saved], restored.DeletionPaths(saved));
        Assert.Equal(personalContent, File.ReadAllText(xml));
    }

    [Fact]
    public async Task ManagedQualityCopiesShareOnlyTheirOwnEpisode()
    {
        var low = Path.Combine(_directory.FullName, "P01 [q16].mp4");
        var high = Path.Combine(_directory.FullName, "P01 [q80].mp4");
        var next = Path.Combine(_directory.FullName, "P02.mp4");
        DownloadPlaybackFile[] media = [new(low, "", "1", "2"), new(high, "", "1", "2"), new(next, "", "1", "3")];
        var lowXml = await DownloadedDanmaku.SaveAsync(low, new([low], media), "<i/>"u8.ToArray(), CancellationToken.None);
        Assert.Equal(Path.ChangeExtension(low, ".xml"), lowXml);
        var highXml = Path.ChangeExtension(high, ".xml");
        File.WriteAllText(highXml, "<i/>");
        var nextXml = Path.ChangeExtension(next, ".xml");
        File.WriteAllText(nextXml, "<i/>");
        var index = new DownloadArtifactIndex([low, high, lowXml, highXml, next], media, [lowXml, highXml]);
        Assert.Equal([lowXml, highXml], index.DeletionPaths(highXml));
        Assert.Equal([low, high, lowXml, highXml], index.EpisodeFiles(index.Paths, index.EpisodeKey(high, false)));
        Assert.Equal([next], index.EpisodeFiles(index.Paths, index.EpisodeKey(next, false)));
        Assert.DoesNotContain(nextXml, index.Paths);
    }

    [Fact]
    public async Task LegacyPathsCannotAuthorizeRefreshingOrDeletingExternalXml()
    {
        var video = Path.Combine(_directory.FullName, "Project.mp4");
        var xml = Path.ChangeExtension(video, ".xml");
        const string original = """<i><d p="1,1,20,255">mine</d></i>""";
        File.WriteAllText(xml, original);
        File.WriteAllText(HistoryPath, JsonSerializer.Serialize(new[]
        {
            new { Title = "Project", Detail = "video", Folder = _directory.FullName, Paths = new[] { video, xml } },
        }));
        var outputs = Path.Combine(_directory.FullName, "BBDownT.outputs");
        File.WriteAllLines(outputs, [$"1:2\t{video}", $"2:3\t{xml}"]);

        var store = Open();
        var entry = Assert.Single(store.Read("video"));
        var index = new DownloadArtifactIndex(entry.Paths, entry.Media!, entry.OwnedDanmakuPaths);
        Assert.Equal([video], index.Paths);
        Assert.Equal([video], index.EpisodeFiles(entry.Paths, index.EpisodeKey(video, false)));
        Assert.Empty(index.DeletionPaths(xml));
        Assert.Equal(xml, index.FindPlaybackDanmaku(video));
        Assert.Null(index.FindOwnedDanmaku(video));

        var saved = await DownloadedDanmaku.SaveAsync(video, index, "<i/>"u8.ToArray(), CancellationToken.None);
        Assert.NotEqual(xml, saved);
        Assert.Equal(original, File.ReadAllText(xml));
        Assert.True(store.Save([entry with { Paths = [video, xml, saved], OwnedDanmakuPaths = [saved] }]));
        File.AppendAllText(outputs, $"1:2\t{xml}\n");
        var restored = Assert.Single(Open().Read("video"));
        var reopened = new DownloadArtifactIndex(restored.Paths, restored.Media!, restored.OwnedDanmakuPaths);
        Assert.Equal([saved], reopened.DeletionPaths(saved));
        Assert.Equal(saved, reopened.FindPlaybackDanmaku(video));
        Assert.Equal([xml], reopened.ReadOnlyDanmaku);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void StandaloneLegacyXmlRemainsReadableAndNeedsIndependentOwnership(bool indexed)
    {
        var xml = Path.Combine(_directory.FullName, "Legacy.xml");
        File.WriteAllText(xml, "<i/>");
        File.WriteAllText(HistoryPath, JsonSerializer.Serialize(new[]
        {
            new { Title = "Legacy", Detail = "danmaku", Folder = _directory.FullName, Paths = new[] { xml } },
        }));
        var outputs = Path.Combine(_directory.FullName, "BBDownT.outputs");
        if (indexed)
            File.WriteAllText(outputs, $"1:2\t{xml}\n");

        var store = Open();
        var entry = Assert.Single(store.Read("video"));
        Assert.Equal([xml], entry.Paths);
        Assert.Empty(entry.Media!);
        Assert.True(store.Save([entry]));
        File.Delete(outputs);
        var restored = Assert.Single(Open().Read("video"));
        var index = new DownloadArtifactIndex(restored.Paths, restored.Media!, restored.OwnedDanmakuPaths);
        Assert.Equal(!indexed, index.ReadOnlyDanmaku.Contains(xml));
        Assert.Equal(indexed, index.DeletionPaths(xml).Contains(xml));
    }
}
