// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Richasy.BiliKernel.Models.Appearance;

namespace BiliCopilot.UI.Tests;

/// <summary>
/// The link-shape matrix of <see cref="TextLinkResolver"/> comments say: what the site describes,
/// what people type, and the bilibili:// protocol activations. <c>BV17x411w7KC</c> stands for av170001.
/// </summary>
public sealed class TextLinkResolverTests
{
    [Theory]
    [InlineData("https://www.bilibili.com/video/av170001", "170001")]
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC", "170001")]
    [InlineData("https://www.bilibili.com/BV17x411w7KC", "170001")]
    [InlineData("http://m.bilibili.com/video/BV17x411w7KC/", "170001")]
    public void VideoLinksOpenThePlayerByAvNumber(string address, string av)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(TextLinkDestinationKind.Video, destination?.Kind);
        Assert.Equal(av, destination?.Value);
    }

    [Theory]
    [InlineData("BV17x411w7KC", "170001")]
    [InlineData("av170001", "170001")]
    public void BareVideoIdsOpenThePlayer(string text, string av)
    {
        var destination = TextLinkResolver.ResolveAddress(text);
        Assert.Equal(TextLinkDestinationKind.Video, destination?.Kind);
        Assert.Equal(av, destination?.Value);
    }

    [Theory]
    // t is in seconds.
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?t=90", 90d)]
    // start_progress is in milliseconds and wins over t.
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?t=90&start_progress=30000", 30d)]
    // Fractional and zero positions keep their meaning; negatives and runaways are clamped.
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?t=1.5", 1.5d)]
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?t=-8", 0d)]
    public void VideoPositionParametersBecomeSeconds(string address, double seconds)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(TextLinkDestinationKind.Video, destination?.Kind);
        Assert.Equal(seconds, destination?.StartPosition);
    }

    [Theory]
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?p=3", null, 3)]
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?page=2", null, 2)]
    // An explicit cid wins over the page number.
    [InlineData("https://www.bilibili.com/video/BV17x411w7KC?p=3&cid=777", "777", 3)]
    public void VideoPartParametersAreCarriedAlong(string address, string? cid, int page)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(TextLinkDestinationKind.Video, destination?.Kind);
        Assert.Equal(cid, destination?.PartId);
        Assert.Equal(page, destination?.PartNumber);
    }

    [Fact]
    public void VideoWithoutParametersCarriesNothing()
    {
        var destination = TextLinkResolver.ResolveAddress("https://www.bilibili.com/video/av170001");
        Assert.Null(destination?.StartPosition);
        Assert.Null(destination?.PartId);
        Assert.Null(destination?.PartNumber);
    }

    [Theory]
    [InlineData("https://www.bilibili.com/bangumi/play/ep12345", "Episode", "12345")]
    [InlineData("https://www.bilibili.com/bangumi/play/ss67890", "Season", "67890")]
    [InlineData("https://www.bilibili.com/read/cv12345", "Article", "12345")]
    [InlineData("https://www.bilibili.com/read/mobile/12345", "Article", "12345")]
    [InlineData("https://www.bilibili.com/read/mobile?id=12345", "Article", "12345")]
    [InlineData("https://live.bilibili.com/12345", "Live", "12345")]
    [InlineData("https://live.bilibili.com/h5/12345", "Live", "12345")]
    [InlineData("https://live.bilibili.com/blanc/12345", "Live", "12345")]
    [InlineData("https://space.bilibili.com/12345", "User", "12345")]
    [InlineData("https://m.bilibili.com/space/12345", "User", "12345")]
    public void WellKnownPagesOpenInsideTheApp(string address, string kind, string id)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(kind, destination?.Kind.ToString());
        Assert.Equal(id, destination?.Value);
    }

    [Theory]
    [InlineData("https://search.bilibili.com/all?keyword=%E5%93%94%E5%93%A9", "哔哩")]
    [InlineData("https://search.bilibili.com/video?keyword=av170001", "av170001")]
    public void SearchAddressesOpenTheSearchPage(string address, string keyword)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(TextLinkDestinationKind.Search, destination?.Kind);
        Assert.Equal(keyword, destination?.Value);
    }

    [Theory]
    // Other bilibili pages, and the web at large, go to the browser.
    [InlineData("https://www.bilibili.com/v/popular/all")]
    [InlineData("https://t.bilibili.com/123456")]
    [InlineData("https://example.com/page")]
    // A search address without words is not a search.
    [InlineData("https://search.bilibili.com/all")]
    public void OrdinaryWebPagesGoToTheBrowser(string address)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(TextLinkDestinationKind.Browser, destination?.Kind);
        Assert.True(destination?.IsExternal);
        Assert.Equal(new Uri(address), destination?.WebUri);
    }

    [Theory]
    // Random codes are only known once the site is asked.
    [InlineData("https://b23.tv/Ab123Cd", "ShortLink", null)]
    // Spelled-out ids need no asking; their parameters count right away.
    [InlineData("https://b23.tv/BV17x411w7KC", "Video", "170001")]
    [InlineData("https://b23.tv/av170001", "Video", "170001")]
    [InlineData("https://b23.tv/ep12345", "Episode", "12345")]
    [InlineData("https://b23.tv/ss67890", "Season", "67890")]
    // cv spellings are not trusted: those pages do not redirect the same way.
    [InlineData("https://b23.tv/cv12345", "ShortLink", null)]
    [InlineData("http://bili22.cn/Ab123Cd", "ShortLink", null)]
    public void ShortLinksAreRecognizedOrSpelledOut(string address, string kind, string? id)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(kind, destination?.Kind.ToString());
        Assert.Equal(id, destination?.Value);
    }

    [Theory]
    [InlineData("https://b23.tv.evil.example/Ab123Cd")]
    [InlineData("https://fakeb23.tv/Ab123Cd")]
    [InlineData("https://b23.tv:8443/Ab123Cd")]
    public void LookAlikeHostsAreNotShortLinks(string address)
    {
        var destination = TextLinkResolver.ResolveAddress(address);
        Assert.Equal(TextLinkDestinationKind.Browser, destination?.Kind);
    }

    [Fact]
    public void UserInfoMakesAnAddressNotALink()
    {
        // "https://user@b23.tv/x" reads as one site and means another: it stays plain text.
        Assert.Null(TextLinkResolver.ResolveAddress("https://user@b23.tv/Ab123Cd"));
    }

    [Theory]
    [InlineData("bilibili://video/170001", "Video", "170001")]
    [InlineData("bilibili://video/av170001", "Video", "170001")]
    [InlineData("bilibili://video/BV17x411w7KC", "Video", "170001")]
    [InlineData("bilibili://article/12345", "Article", "12345")]
    [InlineData("bilibili://live/12345", "Live", "12345")]
    [InlineData("bilibili://space/12345", "User", "12345")]
    [InlineData("bilibili://bangumi/season/67890", "Season", "67890")]
    [InlineData("bilibili://pgc/season/ep/12345", "Episode", "12345")]
    [InlineData("bilibili://following/detail/cv12345", "Article", "12345")]
    public void NativeProtocolAddressesResolveInsideTheApp(string address, string kind, string id)
    {
        var resolution = TextLinkResolver.ResolveAppLink(address);
        Assert.True(resolution.IsValid);
        Assert.Equal(kind, resolution.Destination?.Kind.ToString());
        Assert.Equal(id, resolution.Destination?.Value);
    }

    [Fact]
    public void NativeVideoCarriesPositionAndPart()
    {
        var resolution = TextLinkResolver.ResolveAppLink("bilibili://video/170001?start_progress=30000&cid=777&p=2");
        Assert.True(resolution.IsValid);
        Assert.Equal(30d, resolution.Destination?.StartPosition);
        Assert.Equal("777", resolution.Destination?.PartId);
        Assert.Equal(2, resolution.Destination?.PartNumber);
    }

    [Theory]
    // Only https pages of the site itself may ride along.
    [InlineData("bilibili://browser?url=https%3A%2F%2Fwww.bilibili.com%2Fvideo%2Fav170001%3Ft%3D90", "Video", "170001")]
    [InlineData("bilibili://browser?url=https%3A%2F%2Ft.bilibili.com%2F123456", "Browser", null)]
    public void NativeBrowserWrapperRereadsTheInnerAddress(string address, string kind, string? id)
    {
        var resolution = TextLinkResolver.ResolveAppLink(address);
        Assert.True(resolution.IsValid);
        Assert.Equal(kind, resolution.Destination?.Kind.ToString());
        Assert.Equal(id, resolution.Destination?.Value);
    }

    [Theory]
    [InlineData("bilibili://browser?url=http%3A%2F%2Fwww.bilibili.com%2Fvideo%2Fav170001")]
    [InlineData("bilibili://browser?url=https%3A%2F%2Fexample.com%2F")]
    [InlineData("bilibili://browser?url=https%3A%2F%2Fuser%40www.bilibili.com%2F")]
    [InlineData("bilibili://browser")]
    public void UnsafeBrowserWrappersAreInvalidNotExternal(string address)
    {
        var resolution = TextLinkResolver.ResolveAppLink(address);
        Assert.False(resolution.IsValid);
        Assert.Equal("invalid", resolution.Kind);
    }

    [Theory]
    // Valid but unknown addresses are dropped with a notice, never handed back to the system.
    [InlineData("bilibili://unknown/path")]
    [InlineData("bilibili://video/notanumber")]
    [InlineData("bilibili://music/12345")]
    public void UnknownNativeAddressesAreValidWithoutDestination(string address)
    {
        var resolution = TextLinkResolver.ResolveAppLink(address);
        Assert.True(resolution.IsValid);
        Assert.Null(resolution.Destination);
        Assert.Equal("unsupported", resolution.Kind);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("https://www.bilibili.com/video/av170001")]
    [InlineData("bilibili://user@video/170001")]
    [InlineData("bilibili://video:8080/170001")]
    [InlineData("bilibili://video/170001?x=%zz")]
    [InlineData("bilibili://video/170001%ff")]
    public void MalformedActivationsAreInvalid(string? address)
    {
        var resolution = TextLinkResolver.ResolveAppLink(address);
        Assert.False(resolution.IsValid);
    }

    [Fact]
    public void ControlCharactersAreInvalid()
        => Assert.False(TextLinkResolver.ResolveAppLink("bilibili://video/170001\n").IsValid);

    [Fact]
    public void OverlongActivationsAreInvalid()
        => Assert.False(TextLinkResolver.ResolveAppLink("bilibili://video/170001?" + new string('a', 2100)).IsValid);

    [Fact]
    public void MentionResolvesToUserSpace()
    {
        var link = new TextLink(TextLinkKind.Mention, "@someone", "12345");
        var destination = TextLinkResolver.Resolve(link);
        Assert.Equal(TextLinkDestinationKind.User, destination?.Kind);
        Assert.Equal("12345", destination?.Value);
    }

    [Fact]
    public void TopicResolvesToSearch()
    {
        var link = new TextLink(TextLinkKind.Topic, "#sometopic#", "sometopic");
        var destination = TextLinkResolver.Resolve(link);
        Assert.Equal(TextLinkDestinationKind.Search, destination?.Kind);
        Assert.Equal("sometopic", destination?.Value);
    }

    [Fact]
    public void PlatformKeywordsStayPlainText()
    {
        var link = new TextLink(TextLinkKind.Keyword, "word", "word");
        Assert.Null(TextLinkResolver.Resolve(link));
    }

    [Fact]
    public void GoodsNeverOpenInsideTheApp()
    {
        var link = new TextLink(TextLinkKind.Goods, "shop", null, new[] { "bilibili://video/170001", "https://shop.example/item" });
        var destination = TextLinkResolver.Resolve(link);
        Assert.Equal(TextLinkDestinationKind.Browser, destination?.Kind);
    }

    [Fact]
    public void InAppAddressWinsOverWebFallback()
    {
        var link = new TextLink(TextLinkKind.Link, "https://b23.tv/Ab123Cd", null,
            new[] { "https://b23.tv/Ab123Cd", "bilibili://video/170001" });
        var destination = TextLinkResolver.Resolve(link);
        Assert.Equal(TextLinkDestinationKind.Video, destination?.Kind);
    }

    [Fact]
    public void LinkWithoutInAppAddressKeepsTheShortLinkQuestion()
    {
        var link = new TextLink(TextLinkKind.Link, "https://b23.tv/Ab123Cd", null, new[] { "https://b23.tv/Ab123Cd" });
        var destination = TextLinkResolver.Resolve(link);
        Assert.Equal(TextLinkDestinationKind.ShortLink, destination?.Kind);
    }

    [Theory]
    [InlineData("ftp://www.bilibili.com/video/av170001")]
    [InlineData("https://www.bilibili.com@evil.example/video/av170001")]
    [InlineData("javascript:alert(1)")]
    public void NonLinkAddressesLeadNowhere(string address)
        => Assert.Null(TextLinkResolver.ResolveAddress(address));

    [Theory]
    [InlineData("https://example.com/page", true)]
    [InlineData("http://example.com/page", true)]
    [InlineData("bilibili://video/av170001", false)]
    [InlineData("ftp://example.com/file", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("file:///c:/temp/x.html", false)]
    public void ResolveBrowserOnlyAcceptsPlainWebAddresses(string address, bool accepted)
    {
        var destination = TextLinkResolver.ResolveBrowser(address);
        Assert.Equal(accepted, destination is not null);
        if (accepted)
        {
            Assert.Equal(TextLinkDestinationKind.Browser, destination?.Kind);
        }
    }
}
