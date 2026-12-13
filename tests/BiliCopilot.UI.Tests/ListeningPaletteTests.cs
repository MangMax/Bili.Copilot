// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningPaletteTests
{
    [Fact]
    public void ColorsFollowCoverRegions()
    {
        var pixels = new byte[ListeningPalette.Width * ListeningPalette.Height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            var x = i / 4 % ListeningPalette.Width;
            var y = i / 4 / ListeningPalette.Width;
            pixels[i + (y < 9 ? 2 : x < 16 ? 1 : 0)] = 255;
            pixels[i + 3] = 255;
        }

        var colors = ListeningPalette.FromBgra(pixels);
        Assert.True(colors.Top.R > colors.Top.G && colors.Top.R > colors.Top.B);
        Assert.True(colors.Left.G > colors.Left.R && colors.Left.G > colors.Left.B);
        Assert.True(colors.Right.B > colors.Right.R && colors.Right.B > colors.Right.G);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(127)]
    [InlineData(255)]
    public void GrayscaleRemainsNeutralAndReadable(byte value)
    {
        var pixels = new byte[ListeningPalette.Width * ListeningPalette.Height * 4];
        Array.Fill(pixels, value);
        for (var i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        var tint = ListeningPalette.FromBgra(pixels).Left;
        Assert.Equal(tint.R, tint.G);
        Assert.Equal(tint.G, tint.B);
        Assert.InRange((int)tint.R, 46, 108);
    }

    [Fact]
    public void MissingOrTransparentCoverUsesNeutralColors()
    {
        Assert.Equal(ListeningPalette.Neutral, ListeningPalette.FromBgra([]));
        Assert.Equal(ListeningPalette.Neutral, ListeningPalette.FromBgra(new byte[ListeningPalette.Width * ListeningPalette.Height * 4]));
    }
}
