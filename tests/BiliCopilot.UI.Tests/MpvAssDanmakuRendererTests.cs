using BiliCopilot.UI.Controls.Danmaku;
using Microsoft.Extensions.Logging.Abstractions;
using Richasy.MpvKernel.Core;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// Drives the real <see cref="MpvAssDanmakuRenderer"/> state machine against the fake mpv
/// client track model: sub-add/selection commits, visibility gating, media transitions,
/// realtime rebuilds and disposal. All native interaction is asynchronous inside the
/// renderer, so every assertion waits on observable fake-client state instead of timing.
/// </summary>
public sealed class MpvAssDanmakuRendererTests
{
    [Fact]
    public async Task VisibleReadyRendererCommitsSubAddAndSelection()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1, "hello-world")]);

        await WaitUntilAsync(() => client.Handle.Tracks.Count == 1, "the danmaku sub-add");

        var track = client.Handle.Tracks.Single();
        Assert.EndsWith(".ass", track.File, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(track.Id, client.Handle.StringProperties["secondary-sid"]);
        Assert.Equal("yes", client.Handle.StringProperties["secondary-sub-visibility"]);
        Assert.Equal("no", client.Handle.StringProperties["secondary-sub-ass-override"]);
        Assert.Contains("hello-world", File.ReadAllText(track.File));
    }

    [Fact]
    public async Task HiddenRendererNeverAddsTrack()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1)]);

        await Task.Delay(300);

        Assert.DoesNotContain(client.Handle.Commands, command => command[0] == "sub-add");
        Assert.Empty(client.Handle.Tracks);
    }

    [Fact]
    public async Task HidingKeepsTheTrackButBlocksRebuildsUntilShownAgain()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1)]);
        await WaitUntilAsync(() => client.Handle.Tracks.Count == 1, "the initial sub-add");

        renderer.SetVisible(false);
        await WaitUntilAsync(
            () => client.Handle.StringProperties.GetValueOrDefault("secondary-sub-visibility") == "no",
            "the visibility toggle");

        // Hiding only blanks the secondary subtitle; the committed track survives.
        Assert.Single(client.Handle.Tracks);
        var adds = CountSubAdds(client);
        renderer.SetItems([Rolling(1), Rolling(2)]);
        await Task.Delay(300);
        Assert.Equal(adds, CountSubAdds(client));

        renderer.SetVisible(true);
        await WaitUntilAsync(() => CountSubAdds(client) > adds, "the re-show rebuild");
    }

    [Fact]
    public async Task ClearRemovesTheCommittedTrackAndFile()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1)]);
        await WaitUntilAsync(() => client.Handle.Tracks.Count == 1, "the initial sub-add");
        var file = client.Handle.Tracks.Single().File;

        renderer.Clear();

        await WaitUntilAsync(() => client.Handle.Tracks.Count == 0, "the track removal");
        Assert.False(File.Exists(file));
        Assert.Equal("no", client.Handle.StringProperties["secondary-sid"]);
    }

    [Fact]
    public async Task MediaEndThenLoadedRebuildsTheTrack()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1)]);
        await WaitUntilAsync(() => CountSubAdds(client) == 1, "the first-file sub-add");

        client.End();
        client.Loading();
        client.Loaded();

        await WaitUntilAsync(() => CountSubAdds(client) == 2, "the second-file sub-add");
        Assert.Single(client.Handle.Tracks);
        Assert.Equal(client.Handle.Tracks.Single().Id, client.Handle.StringProperties["secondary-sid"]);
    }

    [Fact]
    public async Task SuspendDrainsAndTheNextFileCycleReopensAdmission()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: false);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1)]);

        // Nothing committed yet: the drain must complete instead of waiting on builds.
        await renderer.SuspendAsync();
        Assert.Empty(client.Handle.Tracks);

        client.Loading();
        client.Loaded();
        await WaitUntilAsync(() => client.Handle.Tracks.Count == 1, "the post-suspend sub-add");
    }

    [Fact]
    public async Task ReplacementDropsThePreviousTrackAndFile()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1, "first-generation")]);
        await WaitUntilAsync(() => CountSubAdds(client) == 1, "the first sub-add");
        var firstFile = client.Handle.Tracks.Single().File;

        renderer.SetItems([Rolling(1, "second-generation")]);

        await WaitUntilAsync(() => client.Handle.Tracks.Count == 1 && client.Handle.Tracks[0].File != firstFile, "the replacement commit");
        Assert.Contains("second-generation", File.ReadAllText(client.Handle.Tracks.Single().File));
        await WaitUntilAsync(() => !File.Exists(firstFile), "the previous file deletion");
    }

    [Fact]
    public async Task RealtimeItemsJoinTheRebuiltTrack()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1, "pool-item")]);
        await WaitUntilAsync(() => CountSubAdds(client) == 1, "the initial sub-add");

        renderer.AddRealtime(Rolling(0.3, "realtime-marker"));

        await WaitUntilAsync(() => CountSubAdds(client) == 2, "the realtime rebuild");
        var track = client.Handle.Tracks.Single();
        var document = File.ReadAllText(track.File);
        Assert.Contains("realtime-marker", document);
        Assert.Contains("pool-item", document);
    }

    [Fact]
    public async Task DisposalDeletesTheCacheAndIsIdempotent()
    {
        var client = new MpvClient();
        var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(), 0);
        renderer.SetItems([Rolling(1)]);
        await WaitUntilAsync(() => client.Handle.Tracks.Count == 1, "the initial sub-add");
        var file = client.Handle.Tracks.Single().File;
        var directory = Path.GetDirectoryName(file)!;

        await renderer.DisposeAsync();
        await renderer.DisposeAsync();

        Assert.True(renderer.IsDisposed);
        Assert.False(Directory.Exists(directory));
    }

    [Fact]
    public async Task ZeroSizedPanelNeverCommits()
    {
        var client = new MpvClient();
        await using var renderer = Create(client, ready: true);
        renderer.SetVisible(true);
        renderer.SetStyle(Style(width: 0, height: 720), 0);
        renderer.SetItems([Rolling(1)]);

        await Task.Delay(300);

        Assert.Empty(client.Handle.Tracks);
    }

    private static MpvAssDanmakuRenderer Create(MpvClient client, bool ready)
        => new(client, ready, NullLogger<MpvAssDanmakuRenderer>.Instance);

    private static MpvAssDanmakuStyle Style(double width = 1280, double height = 720) => new(
        FontFamily: "Microsoft YaHei",
        FontScale: 1,
        Bold: false,
        Opacity: 1,
        Outline: 1,
        Area: 1,
        SpeedScale: 1,
        Rolling: true,
        Top: true,
        Bottom: true,
        Limit: true,
        PanelWidth: width,
        PanelHeight: height,
        RasterizationScale: 1);

    private static MpvAssDanmakuItem Rolling(double start, string text = "danmaku") => new(start, 1, 25, text, 0xFFFFFF);

    private static int CountSubAdds(MpvClient client)
        => client.Handle.Commands.Count(command => command[0] == "sub-add");

    private static async Task WaitUntilAsync(Func<bool> condition, string description)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new Xunit.Sdk.XunitException("Timed out waiting for " + description + ".");
            }

            await Task.Delay(20);
        }
    }
}
