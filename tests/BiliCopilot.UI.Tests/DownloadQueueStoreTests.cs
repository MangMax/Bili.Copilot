using BBDownT;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using System.Text.Json.Nodes;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadQueueStoreTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

    [Fact]
    public void ReopeningRestoresOnlyTheOwnersJobWithoutCredentialsOrExecutablePaths()
    {
        var store = new DownloadQueueStore(_root.FullName);
        var item = CreateItem(42);
        store.Save(item);
        var reopened = new DownloadQueueStore(_root.FullName);

        Assert.Empty(reopened.Read(51, _ => Assert.Fail()));
        var recovered = Assert.Single(reopened.Read(42, _ => Assert.Fail()));
        var request = recovered.CreateRequest("new-ffmpeg", "new-agent");
        Assert.Equal(item.Id, recovered.Id);
        Assert.Equal("1,3", request.Pages);
        Assert.Equal("80", request.RequiredQuality);
        Assert.Equal("avc", request.Encoding);
        Assert.Equal(DownloadNamingProfile.Creator, request.NamingProfile);
        Assert.Equal(Path.Combine(_root.FullName, ".bbdownt-work", item.Id.ToString("N")), request.WorkingDirectory);
        Assert.Equal("new-ffmpeg", request.FFmpegPath);
        Assert.Equal("new-agent", request.UserAgent);
        Assert.Empty(request.AccessToken);
        Assert.Empty(request.Cookie);
        var json = File.ReadAllText(Assert.Single(_root.GetFiles("*.json", SearchOption.AllDirectories)).FullName);
        Assert.DoesNotContain("private-", json);
    }

    [Fact]
    public void OlderQueueFilesWithoutPartSnapshotsStillOpen()
    {
        var store = new DownloadQueueStore(_root.FullName);
        store.Save(CreateItem(42) with { RemovedParts = [3] });
        var path = Assert.Single(_root.GetFiles("*.json", SearchOption.AllDirectories)).FullName;
        var legacy = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        legacy.Remove("CanceledParts");
        legacy.Remove("CompletedParts");
        legacy.Remove("PartCids");
        File.WriteAllText(path, legacy.ToJsonString());

        var restored = Assert.Single(store.Read(42, _ => Assert.Fail()));
        Assert.Equal([3], restored.RemovedParts);
        Assert.Empty(restored.CompletedParts);
        Assert.Empty(restored.CanceledParts);
        Assert.Empty(restored.PartCids);
    }

    [Fact]
    public void PartsFollowTheirCidsWhenThePublisherChangesTheOrder()
    {
        var item = CreateItem(42) with
        {
            Pages = "ALL",
            PartCids = new() { [1] = "11", [2] = "12", [3] = "13", [4] = "14" },
            Durations = new() { [1] = 120, [3] = 180 },
            CompletedParts = new() { [1] = new("1", "11", ["原文件.mp4"]) },
            CanceledParts = [2],
            RemovedParts = [4],
        };
        var store = new DownloadQueueStore(_root.FullName);
        store.Save(item);

        var restored = Assert.Single(store.Read(42, _ => Assert.Fail()));
        Assert.True(restored.NeedsPartLookup);
        var reordered = restored.MatchParts(new() { [1] = "13", [2] = "11", [3] = "14", [4] = "12" });
        Assert.Equal(2, Assert.Single(reordered.CompletedParts).Key);
        Assert.Equal([4], reordered.CanceledParts);
        Assert.Equal([3], reordered.RemovedParts);
        Assert.Equal(180, reordered.Durations[1]);
        Assert.Equal(120, reordered.Durations[2]);

        var replaced = restored.MatchParts(new() { [1] = "13", [2] = "15", [3] = "16", [4] = "17" });
        Assert.Empty(replaced.CompletedParts);
        Assert.Empty(replaced.RemovedParts);
        Assert.Empty(replaced.CanceledParts);
    }

    [Fact]
    public void UnconfirmedCidsNeverSuppressDownloadsByPreviousNumber()
    {
        var fresh = CreateItem(42) with { PartCids = new() { [1] = "11", [3] = "13" } };
        Assert.False(fresh.NeedsPartLookup);
        var restored = fresh with { CompletedParts = new() { [1] = new("1", "11", ["原文件.mp4"]) }, CanceledParts = [3] };
        Assert.False((restored with { Pages = "1" }).NeedsPartLookup);
        Assert.Empty(restored.MatchParts(new() { [1] = "11", [2] = "11" }).CompletedParts);
        var unavailable = restored.MatchParts(null);
        Assert.Empty(unavailable.CompletedParts);
        Assert.Equal([3], unavailable.CanceledParts);
    }

    [Fact]
    public void ReopenedQueueSkipsVerifiedFilesAndCanceledPartsUntilExplicitRetry()
    {
        var store = new DownloadQueueStore(_root.FullName);
        var video = Path.Combine(_root.FullName, "旧标题.mp4");
        var danmaku = Path.ChangeExtension(video, ".xml");
        File.WriteAllText(video, "video");
        File.WriteAllText(danmaku, "<i/>");
        var index = new Dictionary<string, DownloadPlaybackFile>
        {
            [video] = new(video, "新标题", "1", "11"),
            [danmaku] = new(danmaku, "新标题", "1", "11"),
        };
        var item = CreateItem(42) with { CompletedParts = new() { [1] = new("1", "11", [video, danmaku]) } };
        store.Save(item.WithPartState(3, DownloadPartStage.Canceled));

        var restored = Assert.Single(store.Read(42, _ => Assert.Fail()));
        Assert.Equal([3], restored.CanceledParts);
        Assert.Equal([video, danmaku], restored.VerifiedParts(index)[1].Paths);
        var retry = restored.WithPartState(3, null);
        Assert.Empty(retry.CanceledParts);
        Assert.Single(retry.VerifiedParts(index));
        var removed = restored.WithPartState(3, DownloadPartStage.Removed);
        Assert.Equal([3], removed.RemovedParts);
        Assert.Empty(removed.CanceledParts);
        Assert.Empty(removed.WithPartState(1, DownloadPartStage.Removed).VerifiedParts(index));

        index[video] = index[video] with { PartId = "12" };
        Assert.Empty(restored.VerifiedParts(index));
        index[video] = index[video] with { PartId = "11" };
        index[danmaku] = index[danmaku] with { VideoId = "2" };
        Assert.Empty(restored.VerifiedParts(index));
        index.Remove(danmaku);
        Assert.Empty(restored.VerifiedParts(index));
    }

    [Fact]
    public void MissingEmptyAndTemporaryFilesCannotSuppressDownloads()
    {
        var output = _root.CreateSubdirectory("output");
        var item = CreateItem(42) with { OutputDirectory = output.FullName };
        var work = Directory.CreateDirectory(item.CreateRequest("", "").WorkingDirectory!);
        var outside = Path.Combine(_root.FullName, "outside.mp4");
        var temporary = Path.Combine(work.FullName, "temporary.mp4");
        var missing = Path.Combine(output.FullName, "missing.mp4");
        var empty = Path.Combine(output.FullName, "empty.mp4");
        File.WriteAllText(outside, "video");
        File.WriteAllText(temporary, "video");
        File.WriteAllText(empty, "");
        foreach (var path in new[] { outside, temporary, missing, empty })
        {
            var restored = item with { CompletedParts = new() { [1] = new("1", "11", [path]) } };
            var index = new Dictionary<string, DownloadPlaybackFile> { [path] = new(path, "标题", "1", "11") };
            Assert.Empty(restored.VerifiedParts(index));
        }
    }

    [Fact]
    public void LegacyNamesUseOwnershipChecksWhenTheEngineWillWriteDanmaku()
    {
        var legacy = CreateItem(42) with { NamingProfile = DownloadNamingProfile.Legacy };
        Assert.Equal(DownloadNamingProfile.Legacy, legacy.CreateRequest("ffmpeg", "agent").NamingProfile);
        var video = legacy with { IncludeDanmaku = true };
        var danmaku = legacy with { Kind = DownloadKind.Danmaku };
        Assert.Equal(DownloadNamingProfile.Standard, video.CreateRequest("ffmpeg", "agent").NamingProfile);
        Assert.Equal(DownloadNamingProfile.Standard, danmaku.CreateRequest("ffmpeg", "agent").NamingProfile);
        var library = video with { NamingProfile = DownloadNamingProfile.MediaLibrary };
        Assert.Equal(DownloadNamingProfile.MediaLibrary, library.CreateRequest("ffmpeg", "agent").NamingProfile);
    }

    [Fact]
    public void RemovingATaskKeepsTheWorkspaceUntilItsQueueFileCanBeRemoved()
    {
        var store = new DownloadQueueStore(_root.FullName);
        var item = CreateItem(42);
        store.Save(item);
        var queueFile = Assert.Single(_root.GetFiles("*.json", SearchOption.AllDirectories));
        var workspace = Directory.CreateDirectory(item.CreateRequest("ffmpeg", "agent").WorkingDirectory!);
        bool DeleteWorkspace()
        {
            workspace.Delete();
            return true;
        }

        using (queueFile.Open(FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<IOException>(() => store.RemoveTask(item, DeleteWorkspace));

        Assert.True(Directory.Exists(workspace.FullName));
        Assert.Equal(item.Id, Assert.Single(store.Read(42, _ => Assert.Fail())).Id);
        Assert.True(store.RemoveTask(item, DeleteWorkspace));
        Assert.False(Directory.Exists(workspace.FullName));
        Assert.Empty(store.Read(42, _ => Assert.Fail()));
    }

    [Fact]
    public void FailureToCleanWorkspaceKeepsTaskRecoverable()
    {
        var store = new DownloadQueueStore(_root.FullName);
        var item = CreateItem(42);
        store.Save(item);
        Assert.False(store.RemoveTask(item, () => false));
        Assert.Equal(item.Id, Assert.Single(store.Read(42, _ => Assert.Fail())).Id);
    }

    [Fact]
    public void ResavingReplacesOneJobAndRemovingItKeepsTheOther()
    {
        var store = new DownloadQueueStore(_root.FullName);
        var first = CreateItem(42);
        var second = CreateItem(42);
        store.Save(first);
        store.Save(second);
        store.Save(first with { RemovedParts = [2] });
        var jobs = store.Read(42, _ => Assert.Fail());
        Assert.Equal(2, jobs.Count);
        Assert.Equal([2], jobs.Single(job => job.Id == first.Id).RemovedParts);
        store.Remove(first);
        store.Remove(first);
        Assert.Equal(second.Id, Assert.Single(store.Read(42, _ => Assert.Fail())).Id);
    }

    [Fact]
    public void CorruptOrMismatchedJobsCannotDisplaceValidEntries()
    {
        var store = new DownloadQueueStore(_root.FullName);
        var valid = CreateItem(42);
        store.Save(valid);
        var source = Assert.Single(_root.GetFiles("*.json", SearchOption.AllDirectories));
        File.WriteAllText(Path.Combine(source.DirectoryName!, $"{Guid.NewGuid():N}.json"), "{");
        File.Copy(source.FullName, Path.Combine(source.DirectoryName!, $"{Guid.NewGuid():N}.json"));
        var failures = new List<Exception>();
        Assert.Equal(valid.Id, Assert.Single(store.Read(42, failures.Add)).Id);
        Assert.Equal(2, failures.Count);
        Assert.Equal(3, _root.GetFiles("*.json", SearchOption.AllDirectories).Length);
    }

    private DownloadQueueItem CreateItem(long uid)
    {
        var request = new DownloadRequest("https://www.bilibili.com/video/av1", _root.FullName, "private-ffmpeg")
        {
            Cookie = "private-cookie",
            AccessToken = "private-token",
            UserAgent = "private-agent",
            Pages = "1,3",
            Encoding = "avc",
            RequiredQuality = "80",
            NamingProfile = DownloadNamingProfile.Creator,
        };
        return DownloadQueueItem.Create(uid, request, "标题", null, "作者", "av:1", "1080P", null, null);
    }

    public void Dispose() => _root.Delete(recursive: true);
}
