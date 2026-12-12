using BiliCopilot.UI.ViewModels.Core;
using System.Text.Json;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadPartIdentityTests
{
    private static readonly DownloadPlaybackFile Video = new("[P99] misleading.mp4", "合集", "990001", "101");

    [Fact]
    public void OnlyMatchingPathAndCidIdentifyTheOriginalPart()
    {
        var cache = new Dictionary<string, (string, int)>(StringComparer.OrdinalIgnoreCase)
        {
            [Video.Path.ToUpperInvariant()] = ("101", 4),
        };
        Assert.Equal(4, Video.WithPartNumber(cache).PartNumber);
        Assert.Null((Video with { PartId = "102" }).WithPartNumber(cache).PartNumber);
        Assert.Null((Video with { Path = "other.mp4" }).WithPartNumber(cache).PartNumber);
        Assert.Null(Video.WithPartNumber(new Dictionary<string, (string, int)>()).PartNumber);
    }

    [Fact]
    public void LegacyHistoryAndUnindexedFilesDoNotInventPartNumbers()
    {
        var legacy = JsonSerializer.Deserialize<DownloadPlaybackFile>(
            """{"Path":"[P1] demo.mp4","Title":"P1","VideoId":"990001","PartId":"101"}""")!;
        Assert.Null(DownloadPlaybackFile.SingleNumber([legacy], [legacy.Path]));
        Assert.Null(DownloadPlaybackFile.SingleNumber([], [Video.Path]));
    }

    [Fact]
    public void RepeatedArchiveAndRestartKeepNumberAndQualityInEitherOrder()
    {
        var numbered = Video with { PartNumber = 1 };
        var quality = Video with { Quality = "1080P" };
        foreach (var merged in new[] { numbered.MergeMetadata(quality), quality.MergeMetadata(numbered) })
        {
            var restored = JsonSerializer.Deserialize<DownloadPlaybackFile>(JsonSerializer.Serialize(merged))!;
            Assert.Equal(1, DownloadPlaybackFile.SingleNumber([restored, quality], [restored.Path]));
            Assert.Equal("1080P", restored.Quality);
            Assert.Equal(restored, restored.MergeMetadata(numbered));
            Assert.Null(restored.MergeMetadata(Video with { PartId = "102" }).PartNumber);
        }
    }

    [Fact]
    public void OnlyOneRemainingIdentityCanBeLabeled()
    {
        var first = Video with { PartNumber = 1 };
        var last = Video with { Path = "last.mp4", PartId = "104", PartNumber = 4 };
        Assert.Null(DownloadPlaybackFile.SingleNumber([first, last], [first.Path, last.Path]));
        Assert.Null(DownloadPlaybackFile.SingleNumber([first, first with { PartNumber = 2 }], [first.Path]));
        Assert.Equal(4, DownloadPlaybackFile.SingleNumber([first, last], [last.Path]));
        Assert.Null(DownloadPlaybackFile.SingleNumber([first], [first.Path, last.Path]));
        Assert.Null(DownloadPlaybackFile.SingleNumber([first], []));
    }
}
