// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Player;

namespace BiliCopilot.UI.Tests;

public sealed class PlayerWindowListeningKeysTests
{
    private readonly PlayerWindowListeningKeys<ConsoleKey> _keys = new(ConsoleKey.Escape);

    [Fact]
    public void EscapeDismissesOneLayerPerReleaseBeforeReturningToThePlayer()
    {
        var layers = new Stack<string>(["clean", "queue"]);
        bool TryDismiss() => layers.TryPop(out _);

        Assert.True(_keys.DeferKeyDown(ConsoleKey.Escape, ListeningKeyTarget.Drawer, repeat: false));
        Assert.True(_keys.DeferKeyDown(ConsoleKey.Escape, ListeningKeyTarget.Drawer, repeat: true));
        Assert.Equal(2, layers.Count);
        Assert.True(_keys.DeferKeyUp(ConsoleKey.Escape, ListeningKeyTarget.Drawer, TryDismiss));
        Assert.Equal("clean", Assert.Single(layers));

        Assert.False(_keys.DeferKeyDown(ConsoleKey.Escape, ListeningKeyTarget.Player, repeat: false));
        Assert.True(_keys.DeferKeyUp(ConsoleKey.Escape, ListeningKeyTarget.Player, TryDismiss));
        Assert.Empty(layers);
        Assert.False(_keys.DeferKeyUp(ConsoleKey.Escape, ListeningKeyTarget.Player, TryDismiss));
    }

    [Fact]
    public void DismissingPopupOrDrawerOnKeyDownDoesNotDismissTheNextLayerOnKeyUp()
    {
        Assert.True(_keys.DeferKeyDown(ConsoleKey.Escape, ListeningKeyTarget.Control, repeat: false));
        Assert.True(_keys.DeferKeyDown(ConsoleKey.Escape, ListeningKeyTarget.Drawer, repeat: true));
        Assert.True(_keys.DeferKeyUp(ConsoleKey.Escape, ListeningKeyTarget.Drawer, UnexpectedDismiss));

        Assert.True(_keys.DeferKeyDown(ConsoleKey.Escape, ListeningKeyTarget.Drawer, repeat: false));
        Assert.True(_keys.DeferKeyUp(ConsoleKey.Escape, ListeningKeyTarget.Player, UnexpectedDismiss));
    }

    [Theory]
    [InlineData(ConsoleKey.Spacebar)]
    [InlineData(ConsoleKey.RightArrow)]
    [InlineData(ConsoleKey.PageDown)]
    public void FocusChangesDuringAKeyPressCannotTriggerPlaybackShortcuts(ConsoleKey key)
    {
        Assert.True(_keys.DeferKeyDown(key, ListeningKeyTarget.Control, repeat: false));
        Assert.True(_keys.DeferKeyDown(key, ListeningKeyTarget.Player, repeat: true));
        Assert.True(_keys.DeferKeyUp(key, ListeningKeyTarget.Player, UnexpectedDismiss));

        Assert.False(_keys.DeferKeyDown(key, ListeningKeyTarget.Player, repeat: false));
        Assert.True(_keys.DeferKeyUp(key, ListeningKeyTarget.Drawer, UnexpectedDismiss));
    }

    [Fact]
    public void MissingKeyUpDoesNotAffectOtherWindowsOrANewPress()
    {
        var other = new PlayerWindowListeningKeys<ConsoleKey>(ConsoleKey.Escape);
        Assert.True(_keys.DeferKeyDown(ConsoleKey.Spacebar, ListeningKeyTarget.Drawer, repeat: false));
        Assert.False(other.DeferKeyUp(ConsoleKey.Spacebar, ListeningKeyTarget.Player, UnexpectedDismiss));
        Assert.False(_keys.DeferKeyUp(ConsoleKey.LeftArrow, ListeningKeyTarget.Player, UnexpectedDismiss));
        Assert.False(_keys.DeferKeyDown(ConsoleKey.Spacebar, ListeningKeyTarget.Player, repeat: false));
        Assert.False(_keys.DeferKeyUp(ConsoleKey.Spacebar, ListeningKeyTarget.Player, UnexpectedDismiss));
    }

    private static bool UnexpectedDismiss() => throw new InvalidOperationException();
}
