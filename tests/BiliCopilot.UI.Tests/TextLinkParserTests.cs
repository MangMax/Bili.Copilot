// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Richasy.BiliKernel.Models.Appearance;

namespace BiliCopilot.UI.Tests;

public sealed class TextLinkParserTests
{
    private static BiliImage EmoteImage => new(new Uri("https://example.com/emote.png")) { Width = 20, Height = 20 };

    [Fact]
    public void PlainTextStaysOnePiece()
    {
        var segments = TextLinkParser.Parse("hello world", null, null);
        var segment = Assert.Single(segments);
        Assert.Equal(TextSegmentKind.Text, segment.Kind);
        Assert.Equal("hello world", segment.Text);
    }

    [Fact]
    public void EmptyTextHasNoPieces()
        => Assert.Empty(TextLinkParser.Parse(string.Empty, null, null));

    [Fact]
    public void EmotesArePickedOutInOrder()
    {
        var emotes = new Dictionary<string, BiliImage> { ["[doge]"] = EmoteImage };
        var segments = TextLinkParser.Parse("a [doge] b", emotes, null);
        Assert.Equal(3, segments.Count);
        Assert.Equal(TextSegmentKind.Text, segments[0].Kind);
        Assert.Equal(TextSegmentKind.Emote, segments[1].Kind);
        Assert.Equal("[doge]", segments[1].Text);
        Assert.Equal(TextSegmentKind.Text, segments[2].Kind);
    }

    [Fact]
    public void UnknownBracketTextIsNotAnEmote()
    {
        var emotes = new Dictionary<string, BiliImage> { ["[doge]"] = EmoteImage };
        var segments = TextLinkParser.Parse("a [cat] b", emotes, null);
        var segment = Assert.Single(segments);
        Assert.Equal(TextSegmentKind.Text, segment.Kind);
    }

    [Fact]
    public void MentionsBecomeLinksWithTheirUser()
    {
        var links = new[] { new TextLink(TextLinkKind.Mention, "@someone", "12345") };
        var segments = TextLinkParser.Parse("hi @someone bye", null, links);
        Assert.Equal(3, segments.Count);
        Assert.Equal(TextSegmentKind.Link, segments[1].Kind);
        Assert.Equal("@someone", segments[1].Text);
        Assert.Equal(TextLinkDestinationKind.User, segments[1].Destination?.Kind);
        Assert.Equal("12345", segments[1].Destination?.Value);
    }

    [Fact]
    public void MentionMatchingIsFirstOccurrenceOnlyWhenAsked()
    {
        var link = new TextLink(TextLinkKind.Mention, "@someone", "12345") { IsFirstOccurrenceOnly = true };
        var segments = TextLinkParser.Parse("@someone and @someone", null, new[] { link });
        Assert.Equal(1, segments.Count(s => s.Kind == TextSegmentKind.Link));
    }

    [Fact]
    public void RepeatedMentionsAllBecomeLinks()
    {
        var link = new TextLink(TextLinkKind.Mention, "@someone", "12345");
        var segments = TextLinkParser.Parse("@someone and @someone", null, new[] { link });
        Assert.Equal(2, segments.Count(s => s.Kind == TextSegmentKind.Link));
    }

    [Fact]
    public void TheLongerMentionWinsAtTheSamePlace()
    {
        var links = new[]
        {
            new TextLink(TextLinkKind.Mention, "@ab", "111"),
            new TextLink(TextLinkKind.Mention, "@abc", "222"),
        };
        var segments = TextLinkParser.Parse("@abc said hi", null, links);
        var mention = segments.First(s => s.Kind == TextSegmentKind.Link);
        Assert.Equal("@abc", mention.Text);
        Assert.Equal("222", mention.Destination?.Value);
    }

    [Fact]
    public void TypedAddressesBecomeLinksWhenTheyLeadSomewhere()
    {
        var segments = TextLinkParser.Parse("see https://www.bilibili.com/video/av170001 now", null, Array.Empty<TextLink>());
        var link = Assert.Single(segments, s => s.Kind == TextSegmentKind.Link);
        Assert.Equal(TextLinkDestinationKind.Video, link.Destination?.Kind);
        Assert.Equal("170001", link.Destination?.Value);
    }

    [Fact]
    public void TypedAddressesStayTextWhenTheyLeadNowhere()
    {
        var segments = TextLinkParser.Parse("see javascript:alert(1) now", null, Array.Empty<TextLink>());
        Assert.DoesNotContain(segments, s => s.Kind == TextSegmentKind.Link);
    }

    [Theory]
    [InlineData("look https://example.com/a.", "https://example.com/a")]
    [InlineData("look https://example.com/a!", "https://example.com/a")]
    [InlineData("look (https://example.com/a)", "https://example.com/a")]
    [InlineData("look https://example.com/a(b)", "https://example.com/a(b)")]
    public void SentencePunctuationDoesNotBelongToTheAddress(string text, string address)
    {
        var segments = TextLinkParser.Parse(text, null, Array.Empty<TextLink>());
        var link = Assert.Single(segments, s => s.Kind == TextSegmentKind.Link);
        Assert.Equal(address, link.Text);
    }

    [Fact]
    public void AttachedNoteLinksComeLastWithNoTextOfTheirOwn()
    {
        var note = new TextLink(TextLinkKind.Note, string.Empty, null, new[] { "https://www.bilibili.com/read/cv12345" });
        var segments = TextLinkParser.Parse("a comment", null, new[] { note });
        Assert.Equal(2, segments.Count);
        Assert.Equal(TextSegmentKind.Link, segments[1].Kind);
        Assert.True(segments[1].IsAttached);
        Assert.Equal(string.Empty, segments[1].Text);
    }

    [Fact]
    public void LinksAreNotPickedUpWithoutLinkInformation()
    {
        // Moments and chat carry no link data: even a video address stays plain text there.
        var segments = TextLinkParser.Parse("see https://www.bilibili.com/video/av170001", null, null);
        Assert.DoesNotContain(segments, s => s.Kind == TextSegmentKind.Link);
    }

    [Fact]
    public void DisplayTextPrefersTheServerTitle()
    {
        var link = new TextLink(TextLinkKind.Link, "https://b23.tv/x", null, new[] { "https://b23.tv/x" }) { Title = "A great\nvideo" };
        var segments = TextLinkParser.Parse("https://b23.tv/x", null, new[] { link });
        var segment = Assert.Single(segments, s => s.Kind == TextSegmentKind.Link);
        Assert.Equal("A great video", TextLinkParser.GetDisplayText(segment));
    }

    [Fact]
    public void LongLinkTextIsCutWithAnEllipsis()
    {
        var longAddress = "https://example.com/" + new string('a', 100);
        var segments = TextLinkParser.Parse(longAddress, null, Array.Empty<TextLink>());
        var segment = Assert.Single(segments, s => s.Kind == TextSegmentKind.Link);
        var shown = TextLinkParser.GetDisplayText(segment);
        Assert.EndsWith("…", shown, StringComparison.Ordinal);
        Assert.NotNull(TextLinkParser.GetFullText(segment));
    }

    [Fact]
    public void ShortenNeverCutsASurrogatePair()
    {
        var text = new string('a', 34) + "😀" + new string('b', 10);
        var shorted = TextLinkParser.Shorten(text, 36);
        Assert.EndsWith("…", shorted, StringComparison.Ordinal);
        Assert.DoesNotContain('�', shorted);
    }

    [Fact]
    public void MentionTextIsNotShortened()
    {
        var name = "@" + new string('很', 50);
        var link = new TextLink(TextLinkKind.Mention, name, "12345");
        var segments = TextLinkParser.Parse(name, null, new[] { link });
        var segment = Assert.Single(segments, s => s.Kind == TextSegmentKind.Link);
        Assert.Equal(name, TextLinkParser.GetDisplayText(segment));
    }
}
