// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Services.AI;
using BiliCopilot.UI.Toolkits;
using Richasy.WinUIKernel.Share.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed partial class ModelWorkspaceTests
{
    [Fact]
    public void ListeningConsentRequiresAnAccountAndIgnoresTheLegacyGlobalSwitch()
    {
        var settings = new ListeningSettings();
        settings.WriteLocalSetting(nameof(SettingNames.AutoIdentifyListeningSong), true);
        long? uid = null;
        var consent = new ListeningSongConsent(settings, () => uid);
        Assert.False(consent.CanConfigure);
        consent.Enabled = true;
        Assert.False(consent.Enabled);
        uid = 42;
        Assert.True(consent.CanConfigure);
        Assert.False(consent.Enabled);
        consent.Enabled = true;
        Assert.True(new ListeningSongConsent(settings, () => 42).Enabled);
        Assert.False(new ListeningSongConsent(settings, () => 84).Enabled);
        uid = null;
        Assert.False(consent.Enabled);
    }

    [Fact]
    public async Task ListeningConsentFollowsTheOwningAccountWhileBothModelWorkspacesAreAlive()
    {
        var settings = new ListeningSettings();
        var a = new ListeningSongConsent(settings, () => 42) { Enabled = true };
        var b = new ListeningSongConsent(settings, () => 84);
        using var first = new ModelWorkspace(new Storage(), null!);
        using var second = new ModelWorkspace(new Storage(), null!);
        var requests = new List<string>();
        WorkspaceChatClient Client(ModelWorkspace workspace, string name)
            => new(workspace, new VideoTaskAgent(() => new Handler((_, _) =>
            {
                requests.Add(name);
                return Task.FromResult(Response("UNKNOWN"));
            })), () => false);

        var clientA = Client(first, "A");
        var clientB = Client(second, "B");
        var snapshotA = await clientA.ReadAsync(await ChooseAsync(first));
        var snapshotB = await clientB.ReadAsync(await ChooseAsync(second));
        await clientA.CompleteAsync(snapshotA, "title A", null, () => a.Enabled, default);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            clientB.CompleteAsync(snapshotB, "title B", null, () => b.Enabled, default));
        Assert.Equal(["A"], requests);

        await clientB.CompleteAsync(snapshotB, "manual request", null);
        Assert.False(b.Enabled);
        b.Enabled = true;
        new ListeningSongConsent(settings, () => 42).Enabled = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            clientA.CompleteAsync(snapshotA, "next title A", null, () => a.Enabled, default));
        await clientB.CompleteAsync(snapshotB, "next title B", null, () => b.Enabled, default);
        Assert.Equal(["A", "B", "B"], requests);
    }

    [Fact]
    public async Task ListeningConsentRevokedBeforeTransportStopsThePendingRequest()
    {
        var consent = new ListeningSongConsent(new ListeningSettings(), () => 42) { Enabled = true };
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var requests = 0;
        var client = new WorkspaceChatClient(workspace, new VideoTaskAgent(() =>
        {
            consent.Enabled = false;
            return new Handler((_, _) =>
            {
                requests++;
                return Task.FromResult(Response("UNKNOWN"));
            });
        }), () => false);
        var snapshot = await client.ReadAsync(await ChooseAsync(workspace));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.CompleteAsync(snapshot, "title", null, () => consent.Enabled, default));

        Assert.False(consent.Enabled);
        Assert.Equal(0, requests);
    }

    private sealed class ListeningSettings : SharedSettingsToolkit
    {
        private readonly Microsoft.Windows.Storage.ApplicationDataContainer _container = new();

        protected override Microsoft.Windows.Storage.ApplicationDataContainer GetSettingContainer() => _container;
    }
}
