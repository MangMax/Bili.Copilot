using BiliCopilot.UI.Resolvers;
using Richasy.MpvKernel.Player.Models;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// 无感切换结果的处置矩阵（#264）：提交/忽略/稍后重试/补切换/降级重载。
/// </summary>
public sealed class SeamlessSwitchPolicyTests
{
    private static MpvSeamlessSwitchResult Result(MpvSeamlessSwitchStatus status, MpvSeamlessSwitchReason reason)
        => new(status, reason);

    [Fact]
    public void SwitchedResultCommits()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Switched, MpvSeamlessSwitchReason.None),
            video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Commit, action);
    }

    [Fact]
    public void StaleRequestIsIgnored()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Switched, MpvSeamlessSwitchReason.None),
            video: true, retries: 0, latest: false, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Ignore, action);
    }

    [Fact]
    public void DifferentFileIsIgnored()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Failed, MpvSeamlessSwitchReason.PreparationFailed),
            video: true, retries: 0, latest: true, sameFile: false, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Ignore, action);
    }

    [Fact]
    public void NotSupportedFallsBackToReload()
    {
        foreach (var reason in new[] { MpvSeamlessSwitchReason.RestrictedFormat, MpvSeamlessSwitchReason.MissingMetadata, MpvSeamlessSwitchReason.RelayUnavailable })
        {
            var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.NotSupported, reason),
                video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
            Assert.Equal(SeamlessSwitchAction.Reload, action);
        }
    }

    [Fact]
    public void PausedDefersInsteadOfReload()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.NotSupported, MpvSeamlessSwitchReason.Paused),
            video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Defer, action);
    }

    [Fact]
    public void SupersededCancellationIsIgnored()
    {
        foreach (var reason in new[] { MpvSeamlessSwitchReason.Superseded, MpvSeamlessSwitchReason.CallerCancelled, MpvSeamlessSwitchReason.Disposed })
        {
            var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Cancelled, reason),
                video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
            Assert.Equal(SeamlessSwitchAction.Ignore, action);
        }
    }

    [Fact]
    public void SeekInvalidationDefers()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Cancelled, MpvSeamlessSwitchReason.Seeked),
            video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Defer, action);
    }

    [Fact]
    public void MissedBoundaryRetriesVideoOnceWhenStable()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Failed, MpvSeamlessSwitchReason.MissedBoundary),
            video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.RetryVideo, action);
    }

    [Fact]
    public void MissedBoundarySecondFailureReloads()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Failed, MpvSeamlessSwitchReason.MissedBoundary),
            video: true, retries: 1, latest: true, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Reload, action);
    }

    [Fact]
    public void MissedBoundaryWithoutStablePlaybackReloads()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Failed, MpvSeamlessSwitchReason.MissedBoundary),
            video: true, retries: 0, latest: true, sameFile: true, stablePlayback: false);
        Assert.Equal(SeamlessSwitchAction.Reload, action);
    }

    [Fact]
    public void GenericFailureReloads()
    {
        var action = SeamlessSwitchPolicy.Decide(Result(MpvSeamlessSwitchStatus.Failed, MpvSeamlessSwitchReason.PreparationFailed),
            video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Reload, action);
    }

    [Fact]
    public void SilentUpgradeFailureDefersInsteadOfInterrupting()
    {
        var result = Result(MpvSeamlessSwitchStatus.Failed, MpvSeamlessSwitchReason.PreparationFailed);
        var action = SeamlessSwitchPolicy.Decide(result, video: true, retries: 0, latest: true, sameFile: true, stablePlayback: true);
        Assert.Equal(SeamlessSwitchAction.Reload, action);
        Assert.True(SeamlessSwitchPolicy.ShouldDeferUpgrade(result, action, silent: true, video: true, fromQuality: 64, toQuality: 116));
        Assert.False(SeamlessSwitchPolicy.ShouldDeferUpgrade(result, action, silent: true, video: true, fromQuality: 116, toQuality: 64));
    }

    [Fact]
    public void CanAttemptRequiresPlayingRelayedDescribedOnDemandMedia()
    {
        Assert.True(SeamlessSwitchPolicy.CanAttempt(onDemand: true, initialized: true, playing: true, paused: false, relayed: true, described: true));
        Assert.False(SeamlessSwitchPolicy.CanAttempt(onDemand: true, initialized: true, playing: true, paused: true, relayed: true, described: true));
        Assert.False(SeamlessSwitchPolicy.CanAttempt(onDemand: true, initialized: true, playing: true, paused: false, relayed: false, described: true));
        Assert.False(SeamlessSwitchPolicy.CanAttempt(onDemand: false, initialized: true, playing: true, paused: false, relayed: true, described: true));
        Assert.False(SeamlessSwitchPolicy.CanAttempt(onDemand: true, initialized: false, playing: true, paused: false, relayed: true, described: true));
    }

    [Fact]
    public void RequestSequenceTracksLatestIntent()
    {
        var sequence = new SeamlessRequestSequence();
        var first = sequence.Next();
        var second = sequence.Next();
        Assert.False(sequence.IsLatest(first));
        Assert.True(sequence.IsLatest(second));
    }
}
