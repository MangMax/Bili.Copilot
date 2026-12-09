// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Services.AppLinks;

namespace BiliCopilot.UI.Tests;

public sealed class AppLinkDefaultAppTests
{
    private const string OwnId = "Mang.BiliCopilot_abc123!App";

    [Fact]
    public void OwnIdAsDefaultMeansThisApp()
    {
        var status = AppLinkDefaultApp.Evaluate(OwnId, new AppLinkAssociation(OwnId.ToUpperInvariant(), null), null);
        Assert.Equal(AppLinkDefaultState.ThisApp, status.State);
    }

    [Fact]
    public void AnotherPackagedAppIsNamedByItsRegistration()
    {
        var handlers = new[] { new AppLinkRegistration("Other!App", "Other Player") };
        var status = AppLinkDefaultApp.Evaluate(OwnId, new AppLinkAssociation("other!app", "shell name"), handlers);
        Assert.Equal(AppLinkDefaultState.OtherApp, status.State);
        Assert.Equal("Other Player", status.OtherAppName);
    }

    [Fact]
    public void UnpackagedDefaultFallsBackToTheShellName()
    {
        var status = AppLinkDefaultApp.Evaluate(OwnId, new AppLinkAssociation("desktop.exe", "Desktop Player"), Array.Empty<AppLinkRegistration>());
        Assert.Equal(AppLinkDefaultState.OtherApp, status.State);
        Assert.Equal("Desktop Player", status.OtherAppName);
    }

    [Fact]
    public void DefaultWithoutAnyNameIsStillAnotherApp()
    {
        var status = AppLinkDefaultApp.Evaluate(OwnId, new AppLinkAssociation("mystery.exe", null), Array.Empty<AppLinkRegistration>());
        Assert.Equal(AppLinkDefaultState.OtherApp, status.State);
        Assert.Null(status.OtherAppName);
    }

    [Fact]
    public void RegisteredButNotDefaultIsItsOwnState()
    {
        var handlers = new[] { new AppLinkRegistration(OwnId, "This App") };
        var status = AppLinkDefaultApp.Evaluate(OwnId, null, handlers);
        Assert.Equal(AppLinkDefaultState.RegisteredOnly, status.State);
    }

    [Fact]
    public void NothingKnownIsUnknown()
    {
        Assert.Equal(AppLinkDefaultState.Unknown, AppLinkDefaultApp.Evaluate(OwnId, null, Array.Empty<AppLinkRegistration>()).State);
        Assert.Equal(AppLinkDefaultState.Unknown, AppLinkDefaultApp.Evaluate(null, null, null).State);
        Assert.Equal(AppLinkDefaultState.Unknown, AppLinkDefaultApp.Evaluate("  ", null, null).State);
    }

    [Fact]
    public void FriendlyNameAloneProvesNothing()
    {
        // With no default chosen the Shell still answers a name: the app picker's. It is not the default.
        var handlers = new[] { new AppLinkRegistration(OwnId, "This App") };
        var status = AppLinkDefaultApp.Evaluate(OwnId, new AppLinkAssociation(null, "shell picker"), handlers);
        Assert.Equal(AppLinkDefaultState.RegisteredOnly, status.State);
    }

    [Fact]
    public void OverlongNamesAreCutWholeCharacters()
    {
        var name = new string('很', 100);
        var handlers = new[] { new AppLinkRegistration("Other!App", name) };
        var status = AppLinkDefaultApp.Evaluate(OwnId, new AppLinkAssociation("other!app", null), handlers);
        Assert.EndsWith("…", status.OtherAppName, StringComparison.Ordinal);
        Assert.True(status.OtherAppName!.Length <= 64);
    }

    [Fact]
    public void OldWindowsOnlyGetsTheGeneralPage()
    {
        var addresses = AppLinkDefaultApp.BuildSettingsUris(OwnId, new Version(10, 0, 22000));
        var address = Assert.Single(addresses);
        Assert.Equal("ms-settings:defaultapps", address.AbsoluteUri);
    }

    [Fact]
    public void NewWindowsTriesTheAppPageFirst()
    {
        var addresses = AppLinkDefaultApp.BuildSettingsUris(OwnId, new Version(10, 0, 22631));
        Assert.Equal(2, addresses.Length);
        Assert.Contains("registeredAUMID", addresses[0].AbsoluteUri, StringComparison.Ordinal);
        Assert.Contains(Uri.EscapeDataString(OwnId), addresses[0].AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal("ms-settings:defaultapps", addresses[1].AbsoluteUri);
    }

    [Fact]
    public void NoOwnIdMeansNoAppPage()
    {
        var addresses = AppLinkDefaultApp.BuildSettingsUris(null, new Version(10, 0, 22631));
        Assert.Single(addresses);
    }

    [Fact]
    public async Task RefusedAddressesFallThroughToTheNext()
    {
        var first = new Uri("ms-settings:defaultapps?registeredAUMID=x");
        var second = new Uri("ms-settings:defaultapps");
        var opened = await AppLinkDefaultApp.OpenSettingsAsync(new[] { first, second }, address => Task.FromResult(address == second));
        Assert.Equal(second, opened);
    }

    [Fact]
    public async Task LaunchFailuresAreTriedAndReported()
    {
        var first = new Uri("ms-settings:a");
        var opened = await AppLinkDefaultApp.OpenSettingsAsync(
            new[] { first },
            _ => throw new InvalidOperationException("no handler"));
        Assert.Null(opened);
    }

    [Fact]
    public async Task AllRefusedMeansNoAddressOpened()
    {
        var opened = await AppLinkDefaultApp.OpenSettingsAsync(
            new[] { new Uri("ms-settings:a"), new Uri("ms-settings:b") },
            _ => Task.FromResult(false));
        Assert.Null(opened);
    }

    [Fact]
    public async Task QueryNeverThrowsOnSourceFailures()
    {
        var status = await AppLinkDefaultApp.QueryAsync(new FailingSource());
        Assert.Equal(AppLinkDefaultState.Unknown, status.State);
    }

    [Fact]
    public async Task QueryAnswersFromTheSource()
    {
        var source = new StubSource(OwnId, new AppLinkAssociation(OwnId, null), Array.Empty<AppLinkRegistration>());
        var status = await AppLinkDefaultApp.QueryAsync(source);
        Assert.Equal(AppLinkDefaultState.ThisApp, status.State);
    }

    private sealed class FailingSource : IAppLinkAssociationSource
    {
        public string? GetOwnAppUserModelId() => throw new InvalidOperationException();

        public AppLinkAssociation? QueryDefault(string scheme) => throw new InvalidOperationException();

        public Task<IReadOnlyList<AppLinkRegistration>> FindPackagedHandlersAsync(string scheme) => throw new InvalidOperationException();
    }

    private sealed class StubSource(string? own, AppLinkAssociation? association, IReadOnlyList<AppLinkRegistration> handlers) : IAppLinkAssociationSource
    {
        public string? GetOwnAppUserModelId() => own;

        public AppLinkAssociation? QueryDefault(string scheme) => association;

        public Task<IReadOnlyList<AppLinkRegistration>> FindPackagedHandlersAsync(string scheme) => Task.FromResult(handlers);
    }
}
