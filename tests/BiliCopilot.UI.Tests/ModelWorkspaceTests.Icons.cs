// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Services.AI;
using System.Net;
using System.Text;
using System.Xml;

namespace BiliCopilot.UI.Tests;

public sealed partial class ModelWorkspaceTests
{
    private const string Png = "iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAACXBIWXMAAAABAAAAAQBPJcTWAAAAE0lEQVR4nGNkqGdgYGBgAREMDAAGLACFc1mjtQAAAABJRU5ErkJggg==";

    [Fact]
    public async Task IconSurvivesSaveAndRefreshAndCanBeClearedWithoutChangingTheApprovedRoute()
    {
        var store = new Storage();
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json("""{"data":[{"id":"fake-text"}]}"""))));
        using var workspace = new ModelWorkspace(store, new(http));
        var route = await ChooseAsync(workspace);
        Assert.DoesNotContain("IconData", store.Data);

        Task<ModelState> Save(string? icon = null, bool discover = false)
            => workspace.SaveAsync(route.ConnectionId, route.Name, ModelProtocol.OpenAI, route.Endpoint, null, discover, iconData: icon);

        await Save(Png);
        await Save();
        await workspace.RefreshAsync(route.ConnectionId);
        Assert.Equal(Png, Assert.Single((await workspace.LoadAsync()).Connections).IconData);
        Assert.True(workspace.IsCurrent(route));
        var original = store.Data;
        await Assert.ThrowsAsync<InvalidOperationException>(() => Save("https://example.org/?key=private"));
        Assert.Equal(original, store.Data);
        await Save("", true);
        Assert.Null(Assert.Single((await workspace.LoadAsync()).Connections).IconData);
        Assert.Equal(Secret, (await workspace.ResolveAsync(default))!.Value.Key);
    }

    [Fact]
    public async Task IconSavedWithNewConnectionOnlyCommitsWhenDiscoverySucceeds()
    {
        var store = new Storage();
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json("""{"data":[]}"""))));
        using var workspace = new ModelWorkspace(store, new(http));
        var saved = await workspace.SaveAsync(null, "demo", ModelProtocol.Magpie, "http://127.0.0.1:3425", null, false, iconData: Png);
        var item = Assert.Single(saved.Connections);
        Assert.Equal(Png, item.IconData);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            workspace.SaveAsync(item.Id, "changed", item.Protocol, item.Endpoint, Secret, true, iconData: ""));
        Assert.Equal(item.IconData, Assert.Single((await workspace.LoadAsync()).Connections).IconData);
        Assert.DoesNotContain(Secret, store.Data);
        await workspace.RemoveAsync(item.Id);
        Assert.DoesNotContain(Png, store.Data);
    }

    [Fact]
    public async Task IconWebsiteUsesOnlyTheOriginAndResolvesSameOriginLinksAfterRedirects()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Headers.Referrer);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Equal("site.example", request.RequestUri!.Host);
            calls.Add(request.RequestUri.AbsoluteUri);
            return Task.FromResult(request.RequestUri.AbsolutePath switch
            {
                "/" => Redirect("/home/"),
                "/home/" => Ok("""
                    <html><head><link href="//external.example/evil.png" rel="icon">
                    <link rel="icon" href="https://site.example:8443/evil.png">
                    <link rel="icon" href="http://127.0.0.1:3425/evil">
                    <link rel="icon" href="https://user:pass@site.example/evil">
                    <link rel="stylesheet" href="ignore.css">
                    <link href="logo.png?a=1&amp;b=2" REL="shortcut ICON"></head></html>
                    """),
                "/home/logo.png" => Ok(Png),
                _ => throw new InvalidOperationException(),
            });
        }));

        var result = await new ModelIconClient(http).FetchAsync("site.example/v1/?key=hidden", true, Normalize, default);
        Assert.Equal(Png, result);
        Assert.Equal(["https://site.example/", "https://site.example/home/", "https://site.example/home/logo.png?a=1&b=2"], calls);
    }

    [Fact]
    public async Task IconWebsiteSkipsUnsafeRedirectsAndBrokenPicturesBeforeLocalFallback()
    {
        var calls = new List<string>();
        using var http = new HttpClient(new Handler((request, _) =>
        {
            calls.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(request.RequestUri.AbsolutePath switch
            {
                "/" => Ok("<link href=/bad rel=apple-touch-icon><link href='/invalid.svg' rel='icon'>"),
                "/bad" => Redirect("http://127.0.0.1:8080/admin"),
                "/invalid.svg" => Ok("not an icon"),
                "/favicon.ico" => Ok(Png),
                _ => throw new InvalidOperationException(),
            });
        }));
        const string local = "http://127.0.0.1:3425/";
        Assert.Equal(Png, await new ModelIconClient(http).FetchAsync(local, true, Normalize, default));
        Assert.Equal([local, local + "bad", local + "invalid.svg", local + "favicon.ico"], calls);
    }

    [Fact]
    public async Task IconDirectLinkHonorsSizeAndCancellationLimits()
    {
        var calls = 0;
        using var http = new HttpClient(new Handler((request, _) =>
        {
            calls++;
            Assert.Equal("https://site.example/image?v=2", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(calls == 1 ? Ok(Png) : Ok(new string('x', ModelIcon.MaxBytes + 1)));
        }));
        var client = new ModelIconClient(http);
        const string uri = "https://site.example/image?v=2";
        Assert.Equal(Png, await client.FetchAsync(uri, false, Normalize, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchAsync(uri, false,
            (_, _) => throw new Xunit.Sdk.XunitException("Oversized content must not be decoded."), default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.FetchAsync(uri, true, Normalize, new CancellationToken(true)));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("file:///C:/icon.png")]
    [InlineData("http://public.example/icon.png")]
    [InlineData("https://user:secret@site.example/")]
    [InlineData("https://10.0.0.1")]
    [InlineData("https://169.254.169.254")]
    [InlineData("https://[::ffff:192.168.1.1]")]
    [InlineData("https://[fd00::1234]")]
    public async Task IconUnsafeAddressesDoNotMakeRequests(string input)
    {
        var calls = 0;
        using var http = new HttpClient(new Handler((_, _) => { calls++; return Task.FromResult(Ok(Png)); }));
        await Assert.ThrowsAsync<InvalidOperationException>(() => new ModelIconClient(http).FetchAsync(input, true, Normalize, default));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void IconResolvedAddressesExcludeLocalNetworksAndLoopback()
    {
        Assert.True(ModelIconClient.IsPublic(IPAddress.Parse("1.1.1.1")));
        Assert.True(ModelIconClient.IsPublic(IPAddress.Parse("2606:4700:4700::1111")));
        Assert.False(ModelIconClient.IsPublic(IPAddress.Loopback));
        Assert.False(ModelIconClient.IsPublic(IPAddress.IPv6Loopback));
        Assert.False(ModelIconClient.IsPublic(IPAddress.Parse("::ffff:172.16.0.1")));
        Assert.False(ModelIconClient.IsPublic(IPAddress.Parse("fe80::1")));
    }

    [Fact]
    public void IconSvgSupportsStaticShapesAndRejectsActiveOrRemoteContent()
    {
        static string Parse(string svg) => ModelIcon.ReadSvg(Encoding.UTF8.GetBytes(svg));
        Assert.Contains("viewBox=\"0 0 32 24\"", Parse("<svg width='32px' height='24'><circle cx='8' cy='8' r='8'/></svg>"));
        Assert.Throws<InvalidDataException>(() => Parse("<svg><image href='https://other.example/image'/></svg>"));
        Assert.Throws<InvalidDataException>(() => Parse("<svg><path fill='url(https://other.example/)'/></svg>"));
        Assert.Throws<InvalidDataException>(() => Parse("<svg><script/></svg>"));
        Assert.Throws<InvalidDataException>(() => Parse("<svg onload='run()'/>"));
        Assert.Throws<XmlException>(() => Parse("<!DOCTYPE svg SYSTEM 'https://other.example/'><svg/>"));
    }

    private static Task<string> Normalize(byte[] content, CancellationToken token)
        => content.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(Png)) ? Task.FromResult(Png) : throw new InvalidDataException();

    private static HttpResponseMessage Ok(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private static HttpResponseMessage Redirect(string target)
        => new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(target, UriKind.RelativeOrAbsolute) } };
}
