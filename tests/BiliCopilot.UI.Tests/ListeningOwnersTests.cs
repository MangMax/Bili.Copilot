// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningOwnersTests
{
    [Theory]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, true)]
    public void SwitchRetiresHiddenListenersAndPreservesVisibleIntegratedPlayers(
        bool integrated, bool visible, bool shouldClose)
    {
        object firstLogin = 42;
        object secondLogin = 42;
        var listener = new PlaybackWindowAccess(visible, IsListening: true, Integrated: integrated);
        Assert.Equal(shouldClose, listener.ShouldCloseOnAccountSwitch(firstLogin, firstLogin));
        Assert.False(listener.ShouldCloseOnAccountSwitch(firstLogin, new object()));
        Assert.False(listener.ShouldCloseOnAccountSwitch(firstLogin, secondLogin));
    }

    [Fact]
    public void OneStopAfterThreeListensDoesNotRestorePreviousPlayers()
    {
        var owners = new ListeningOwners<object>();
        var account = new object();
        var first = new object();
        var second = new object();
        var third = new object();
        Assert.Null(owners.Replace(account, first));
        Assert.Same(first, owners.Replace(account, second));
        Assert.Same(second, owners.Replace(account, third));
        Assert.False(owners.Remove(account, second));
        Assert.Same(third, owners.Find(account));
        Assert.True(owners.Remove(account, third));
        Assert.False(owners.Remove(account, first));
        Assert.Null(owners.Find(account));
    }

    [Fact]
    public void RepeatedActivationAndOldCloseCannotDismissCurrentPlayer()
    {
        var owners = new ListeningOwners<object>();
        var player = new object();
        Assert.Null(owners.Replace(null, player));
        Assert.Null(owners.Replace(null, player));
        Assert.True(owners.Remove(null, player));
        var next = new object();
        Assert.Null(owners.Replace(null, next));
        Assert.False(owners.Remove(null, player));
        Assert.Same(next, owners.Find(null));
    }

    [Fact]
    public void IndependentAccountSessionsAndNonListenersAreUnaffected()
    {
        var owners = new ListeningOwners<object>();
        object a = 42;
        object b = 42;
        var first = new object();
        var second = new object();
        owners.Replace(a, first);
        owners.Replace(b, second);
        Assert.False(owners.Remove(a, new object()));
        Assert.Same(first, owners.Replace(a, new object()));
        Assert.Same(second, owners.Find(b));
        Assert.Null(owners.Find(null));
    }
}
