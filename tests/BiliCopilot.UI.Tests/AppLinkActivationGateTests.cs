// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Services.AppLinks;
using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class AppLinkActivationGateTests
{
    private static AppLinkActivationGate CreateReady(out object root)
    {
        var gate = new AppLinkActivationGate();
        root = new object();
        gate.BeginRoot(root);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.CompleteNavigation(root);
        return gate;
    }

    [Fact]
    public void ValidCaptureWaitsAsPending()
    {
        var gate = new AppLinkActivationGate();
        var capture = gate.Capture("bilibili://video/170001");
        Assert.Equal("video", capture.Kind);
        Assert.Equal("pending", capture.Result);
        Assert.True(gate.HasPending);
    }

    [Fact]
    public void InvalidCaptureIsDroppedWithoutPending()
    {
        var gate = new AppLinkActivationGate();
        var capture = gate.Capture("not a link at all");
        Assert.Equal("invalid", capture.Kind);
        Assert.Equal("dropped", capture.Result);
        Assert.False(gate.HasPending);
    }

    [Fact]
    public void UnsupportedCaptureStillWaitsAsPending()
    {
        // A valid but unknown address is held, so the user can be told it leads nowhere.
        var gate = new AppLinkActivationGate();
        var capture = gate.Capture("bilibili://music/1");
        Assert.Equal("unsupported", capture.Kind);
        Assert.Equal("pending", capture.Result);
    }

    [Fact]
    public void PendingDoesNotLeaveBeforeTheAppIsReady()
    {
        var gate = new AppLinkActivationGate();
        gate.Capture("bilibili://video/170001");
        Assert.Null(gate.TakePending());
    }

    [Fact]
    public void ReadyGateHandsOutThePendingRequest()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending();
        Assert.NotNull(request);
        Assert.Equal(TextLinkDestinationKind.Video, request!.Resolution.Destination?.Kind);
        Assert.False(gate.HasPending);
    }

    [Fact]
    public void LatestCaptureReplacesTheOlderOne()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var second = gate.Capture("bilibili://live/12345");
        Assert.Equal("video", second.SupersededKind);
        var request = gate.TakePending();
        Assert.Equal(TextLinkDestinationKind.Live, request!.Resolution.Destination?.Kind);
    }

    [Fact]
    public void ConsumedRequestStaysCurrentUntilAnotherCapture()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        Assert.True(gate.TryConsume(request));
        Assert.True(gate.IsCurrent(request));
        gate.Capture("bilibili://video/170002");
        Assert.False(gate.IsCurrent(request));
    }

    [Fact]
    public void ConsumeIsOneShot()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        Assert.True(gate.TryConsume(request));
        Assert.False(gate.TryConsume(request));
    }

    [Fact]
    public void ReadinessNeedsSignInAndLoadedShell()
    {
        var gate = new AppLinkActivationGate();
        var root = new object();
        gate.BeginRoot(root);
        gate.CompleteNavigation(root);
        gate.Capture("bilibili://video/170001");
        gate.UpdateReadiness(signedIn: false, initialLoading: false, closed: false, currentMainRoot: true);
        Assert.Null(gate.TakePending());
        gate.UpdateReadiness(signedIn: true, initialLoading: true, closed: false, currentMainRoot: true);
        Assert.Null(gate.TakePending());
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: false);
        Assert.Null(gate.TakePending());
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        Assert.NotNull(gate.TakePending());
    }

    [Fact]
    public void NavigationMustCompleteBeforeDispatch()
    {
        var gate = new AppLinkActivationGate();
        var root = new object();
        gate.BeginRoot(root);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.Capture("bilibili://video/170001");
        Assert.Null(gate.TakePending());
        gate.CompleteNavigation(root);
        Assert.NotNull(gate.TakePending());
    }

    [Fact]
    public void RetiredRootStopsDispatch()
    {
        var gate = CreateReady(out var root);
        gate.Capture("bilibili://video/170001");
        gate.RetireRoot(root);
        Assert.Null(gate.TakePending());
    }

    [Fact]
    public void RetireIgnoresForeignOwners()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        gate.RetireRoot(new object());
        Assert.NotNull(gate.TakePending());
    }

    [Fact]
    public void ClosedDropsPendingAndFutureCaptures()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: true, currentMainRoot: true);
        Assert.False(gate.HasPending);
        var capture = gate.Capture("bilibili://video/170001");
        Assert.Equal("dropped", capture.Result);
    }

    [Fact]
    public void DropPendingInvalidatesInFlightRequests()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        gate.DropPending();
        Assert.False(gate.TryConsume(request));
    }

    [Fact]
    public void ReBeginOfTheSameRootIsIdempotent()
    {
        var gate = CreateReady(out var root);
        gate.BeginRoot(root); // A reload must not reset the completed navigation.
        gate.Capture("bilibili://video/170001");
        Assert.NotNull(gate.TakePending());
    }
}
