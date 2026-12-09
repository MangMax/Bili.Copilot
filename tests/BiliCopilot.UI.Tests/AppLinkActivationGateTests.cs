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

    [Fact]
    public void InvalidCaptureDoesNotDisplacePendingValidActivation()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var noise = gate.Capture("not a link at all");
        Assert.Equal("dropped", noise.Result);
        Assert.Null(noise.SupersededKind);
        Assert.True(gate.HasPending);
        var request = gate.TakePending();
        Assert.NotNull(request);
        Assert.Equal(TextLinkDestinationKind.Video, request!.Resolution.Destination?.Kind);
    }

    [Fact]
    public void InvalidCaptureDoesNotInvalidateInFlightRequest()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        Assert.True(gate.TryConsume(request));
        gate.Capture("javascript:alert(1)");
        Assert.True(gate.IsCurrent(request));
    }

    [Fact]
    public void ValidCaptureStillSupersedesInFlightRequest()
    {
        // Only a real new intent replaces the old one: the version bump is reserved for it.
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        Assert.True(gate.TryConsume(request));
        gate.Capture("bilibili://video/170002");
        Assert.False(gate.IsCurrent(request));
    }

    [Fact]
    public void CaptureAfterMailboxHandoutIsVisibleToTheNextDrain()
    {
        // The capture-write sits inside the gate lock, so a capture that lands after the
        // dispatcher drained the mailbox is guaranteed visible to the dispatcher's final
        // pending check: this is the mailbox half of the no-lost-window invariant (#272).
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        Assert.NotNull(gate.TakePending());
        Assert.False(gate.HasPending);
        gate.Capture("bilibili://video/170002");
        Assert.True(gate.HasPending);
        Assert.True(gate.CanDispatchPending);
        var next = gate.TakePending();
        Assert.NotNull(next);
        Assert.Equal(TextLinkDestinationKind.Video, next!.Resolution.Destination?.Kind);
    }

    [Fact]
    public void CaptureWhileUnreadyIsStillPendingWhenReadinessArrives()
    {
        // Activations captured while the shell is not ready are not at the mercy of a
        // dispatch attempt that finds nothing to do: they stay in the mailbox.
        var gate = new AppLinkActivationGate();
        gate.Capture("bilibili://video/170001");
        Assert.Null(gate.TakePending());
        var root = new object();
        gate.BeginRoot(root);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.CompleteNavigation(root);
        Assert.True(gate.CanDispatchPending);
        Assert.NotNull(gate.TakePending());
    }

    [Fact]
    public void RetiringTheUsurpingRootFallsBackToTheEarlierRoot()
    {
        // #275: a newer root taking over must not turn the mailbox into a dead letter
        // office when it retires — the previous root is still alive and completed.
        var gate = CreateReady(out var first);
        var second = new object();
        gate.BeginRoot(second);
        gate.CompleteNavigation(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.RetireRoot(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending();
        Assert.NotNull(request);
        Assert.Same(first, request!.Root);
    }

    [Fact]
    public void FallbackRestoresTheEarlierRootsOwnCompletion()
    {
        // Completion is tracked per root: the first root finished long ago, so falling
        // back to it must not wait for a completion event that will never fire again.
        var gate = CreateReady(out _);
        var second = new object();
        gate.BeginRoot(second);
        gate.RetireRoot(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.Capture("bilibili://video/170001");
        Assert.NotNull(gate.TakePending());
    }

    [Fact]
    public void UsurpedInFlightRequestDiesWhenTheRootChanges()
    {
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        Assert.True(gate.TryConsume(request));
        gate.BeginRoot(new object());
        Assert.False(gate.IsCurrent(request));
    }

    [Fact]
    public void RequestsOfTheRetiredRootStayDeadAfterFallback()
    {
        // The retiring root's own in-flight navigation must not resume: its window is
        // gone, so root-reference mismatch keeps those requests dead forever.
        var gate = CreateReady(out _);
        var second = new object();
        gate.BeginRoot(second);
        gate.CompleteNavigation(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        Assert.True(gate.TryConsume(request));
        gate.RetireRoot(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        Assert.False(gate.IsCurrent(request));
    }

    [Fact]
    public void InFlightRequestResumesWhenItsOwnRootBecomesCurrentAgain()
    {
        // A request captured under the older root only lost currency because a newer
        // root took over. The user's intent never changed, so when the usurper retires
        // and the original root becomes current again, the remaining navigation steps
        // of that same intent may continue.
        var gate = CreateReady(out _);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending()!;
        Assert.True(gate.TryConsume(request));
        var second = new object();
        gate.BeginRoot(second);
        Assert.False(gate.IsCurrent(request));
        gate.RetireRoot(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        Assert.True(gate.IsCurrent(request));
    }

    [Fact]
    public void PendingWaitsForTheUsurpersOwnNavigation()
    {
        // The earlier root completed, but the current one has not: dispatch must wait
        // for the root that will actually host the navigation.
        var gate = CreateReady(out _);
        gate.BeginRoot(new object());
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.Capture("bilibili://video/170001");
        Assert.Null(gate.TakePending());
    }

    [Fact]
    public void RetiredNonCurrentRootDoesNotAffectDispatch()
    {
        var gate = CreateReady(out var first);
        var second = new object();
        gate.BeginRoot(second);
        gate.CompleteNavigation(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.RetireRoot(first);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending();
        Assert.NotNull(request);
        Assert.Same(second, request!.Root);
    }

    [Fact]
    public void ReBeginPromotesAnEarlierRootWithoutLosingCompletion()
    {
        // A root re-announcing itself becomes current again (it is the freshest shell),
        // but a mere reload must not reset the navigation it already completed.
        var gate = CreateReady(out var first);
        var second = new object();
        gate.BeginRoot(second);
        gate.BeginRoot(first);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.Capture("bilibili://video/170001");
        var request = gate.TakePending();
        Assert.NotNull(request);
        Assert.Same(first, request!.Root);
    }

    [Fact]
    public void RetiringTheLastRootStopsDispatch()
    {
        var gate = CreateReady(out var root);
        var second = new object();
        gate.BeginRoot(second);
        gate.CompleteNavigation(second);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.RetireRoot(second);
        gate.RetireRoot(root);
        gate.UpdateReadiness(signedIn: true, initialLoading: false, closed: false, currentMainRoot: true);
        gate.Capture("bilibili://video/170001");
        Assert.Null(gate.TakePending());
    }
}
