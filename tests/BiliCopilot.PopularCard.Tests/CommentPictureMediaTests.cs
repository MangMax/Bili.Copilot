// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using Richasy.BiliKernel.Models.Appearance;

namespace BiliCopilot.UI.Tests;

public sealed class CommentPictureMediaTests
{
    [Fact]
    public void UsesOriginalGifEvenWhenThumbnailIsJpeg()
    {
        var image = new BiliImage(new Uri("http://i0.hdslb.com/bfs/new_dyn/e5e509be5be73a83127886995b5347a8693736771.gif"),
            342, 337, (w, h) => $"@{w}w_{h}h_1c.jpg");
        Assert.Equal(CommentPictureKind.Gif, CommentPictureMedia.Classify(image.SourceUri));
        Assert.Equal(CommentPictureKind.Still, CommentPictureMedia.Classify(image.Uri));
    }

    [Theory]
    [InlineData("https://example.org/live.MOV?token=abc", "Video")]
    [InlineData("https://example.org/live.mp4", "Video")]
    [InlineData("https://example.org/image.GIF?size=1", "Gif")]
    [InlineData("https://example.org/image.jpg?file=live.mp4", "Still")]
    [InlineData("http://i0.hdslb.com/bfs/new_dyn/bd9a5c6c83816ad1f6502033ee012966284551914.png", "Still")]
    [InlineData("file:///C:/live.mp4", "Still")]
    public void ClassifiesOnlyOriginalNetworkPaths(string url, string expected)
        => Assert.Equal(expected, CommentPictureMedia.Classify(new Uri(url)).ToString());

    [Theory]
    [InlineData(-50, -50, 1, 1, true)]
    [InlineData(119, 119, 300, 300, true)]
    [InlineData(120, 0, 300, 300, false)]
    [InlineData(0, -100, 200, 0, false)]
    [InlineData(10, 10, 10, 10, false)]
    public void OnlyVisiblePixelsTriggerPlayback(double left, double top, double right, double bottom, bool visible)
        => Assert.Equal(visible, CommentPictureMedia.Intersects(left, top, right, bottom, 120, 120));

    [Theory]
    [InlineData("https://example.org/live.MOV?token=123")]
    [InlineData("https://example.org/live.mp4#frame")]
    public void VideoNeverGoesToBitmapOrImageCommands(string url)
    {
        var picture = new BiliImage(new Uri(url));
        Assert.Null(CommentPictureMedia.BitmapUri(picture.SourceUri));
        Assert.Null(CommentPictureMedia.BitmapUri(picture.Uri));
        picture.Uri = new Uri("https://example.org/poster.jpg");
        Assert.Same(picture.Uri, CommentPictureMedia.BitmapUri(picture.Uri));
        Assert.Null(CommentPictureMedia.BitmapUri(picture.SourceUri));
    }

    [Theory]
    [InlineData("https://example.org/source.gif?token=123")]
    [InlineData("https://example.org/source.jpg?clip=live.mp4")]
    public void GalleryKeepsOriginalBitmapAddress(string url)
    {
        var source = new Uri(url);
        Assert.Same(source, CommentPictureMedia.BitmapUri(source));
        Assert.Null(CommentPictureMedia.BitmapUri(null));
        Assert.Null(CommentPictureMedia.BitmapUri(new Uri("relative.mov", UriKind.Relative)));
    }

    [Theory]
    [InlineData("NETSCAPE2.0")]
    [InlineData("ANIMEXTS1.0")]
    public void ClearsOnlyLoopCountAfterPaletteAndComment(string identifier)
    {
        byte[] original = [.. "GIF89a"u8, 1, 0, 1, 0, 0x80, 0, 0, 0, 0, 0, 255, 255, 255,
            0x21, 0xfe, 2, 1, 2, 0, 0x21, 0xff, 11, .. System.Text.Encoding.ASCII.GetBytes(identifier),
            3, 1, 1, 2, 0, 0x2c];
        var playback = original.ToArray();
        CommentPictureMedia.LoopGif(playback);
        Assert.Equal((byte)0, playback[^4]);
        Assert.Equal((byte)0, playback[^3]);
        Assert.Equal(original[..^4], playback[..^4]);
        Assert.Equal(original[^2..], playback[^2..]);
        var infinite = playback.ToArray();
        CommentPictureMedia.LoopGif(playback);
        Assert.Equal(infinite, playback);
    }

    [Fact]
    public void DoesNotPatchTruncatedBlocksOrFramePayload()
    {
        byte[] header = [.. "GIF89a"u8, 1, 0, 1, 0, 0, 0, 0];
        byte[] loop = [0x21, 0xff, 11, .. "NETSCAPE2.0"u8, 3, 1, 1, 0, 0];
        byte[] frame = [.. header, 0x2c, .. loop];
        byte[] truncated = [.. header, .. loop[..^1]];
        foreach (var original in new[] { frame, truncated, header, "not a gif"u8.ToArray() })
        {
            var playback = original.ToArray();
            CommentPictureMedia.LoopGif(playback);
            Assert.Equal(original, playback);
        }
    }
}
