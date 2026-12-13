// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningPresentationTests
{
    [Theory]
    [InlineData(90.11, 91, 91)]
    [InlineData(154.99, 156, 156)]
    [InlineData(0, 120, 0)]
    [InlineData(180, 0, 180)]
    [InlineData(30.5, 360, 30.5)]
    public void DisplayDuration_ReconcilesRoundingOnly(double actual, int listed, double expected)
        => Assert.Equal(expected, ListeningPresentation.DisplayDuration(actual, listed));

    [Theory]
    [InlineData(302, 154, false, true, false)]
    [InlineData(440, 214, true, false, false)]
    [InlineData(560, 600, true, true, false)]
    [InlineData(960 - 360, 600, false, true, false)]
    [InlineData(1040 - 360, 600, false, true, true)]
    [InlineData(1515 - 360, 933, false, true, true)]
    [InlineData(680, 397, false, false, true)]
    [InlineData(880, 600, true, true, true)]
    [InlineData(1230, 660, false, false, true)]
    [InlineData(750, 260, false, false, false)]
    public void CoverLeavesRoomForControls(double width, double height, bool workspace, bool album, bool visible)
    {
        var layout = ListeningPresentation.Measure(width, height, workspace, album);
        Assert.Equal(visible, layout.CoverWidth > 0);
        Assert.Equal(workspace ? 0 : 46, layout.Inset);
        Assert.True(layout.CoverWidth * (album ? 1.19 : 1) <= (width - 2 * layout.Margin - 34) / 2);
        Assert.True(!visible || layout.CoverWidth + (album ? 190 : 250) <= height - layout.Inset);
    }

    [Theory]
    [InlineData(12, 1, 30, true, 0, 12.03)]
    [InlineData(12, 2, 100, true, -1, 11.2)]
    [InlineData(12, 0.5, 120, true, 2, 14.06)]
    [InlineData(12, 1, 20_000, true, 0, 12.2)]
    [InlineData(12, 1, 500, false, 1.5, 13.5)]
    [InlineData(0, 1, 0, true, -1, -1)]
    public void LyricClockFollowsPlaybackAndBoundsExtrapolation(double sample, double rate, long age, bool playing, double offset, double expected)
        => Assert.Equal(expected, ListeningPresentation.LyricPosition(sample, rate, age, playing, offset), 5);

    [Theory]
    [InlineData(13.19998, 1)]
    [InlineData(13.199, 0)]
    public void PausedSeekWithOffset_UsesTheSameMillisecondPrecisionAsTheCue(double settledPosition, int expectedLine)
    {
        var lines = ListeningLyrics.Parse("[00:10.00]First\n[00:12.00]Second", 30);
        var position = ListeningPresentation.LyricPosition(settledPosition, 1.75, 700, false, -1.2);
        Assert.Equal(expectedLine, ListeningLyrics.FindIndex(lines, position));
    }
}
