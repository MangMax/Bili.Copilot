// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningPresentationTests
{
    [Theory]
    [InlineData(1280, 144, true, true, false)]
    [InlineData(948, 144, true, true, false)]
    [InlineData(920, 144, false, true, false)]
    [InlineData(794, 144, false, true, false)]
    [InlineData(672, 144, false, false, false)]
    [InlineData(671, 144, true, false, true)]
    [InlineData(480, 144, true, false, true)]
    [InlineData(430, 0, true, false, true)]
    public void HeaderKeepsWindowCommandsClearOfSystemButtons(
        double width, double caption, bool centered, bool labels, bool stacked)
    {
        var header = ListeningPresentation.Header(width, 0, caption);
        Assert.Equal(centered, header.Left == header.Right);
        Assert.Equal(labels, header.Labels);
        Assert.Equal(stacked, header.Stacked);
        Assert.True(header.Right + header.ToolsInset >= caption);
        var tabs = stacked ? 0 : labels ? 216 : 156;
        var tools = labels ? 200 : 142;
        Assert.True(width - header.Left - header.Right - header.ToolsInset >= (tools * 2) + tabs);
    }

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
    [InlineData(760, 546, false, true)]
    [InlineData(759, 720, true, false)]
    [InlineData(980, 545, false, false)]
    [InlineData(980, 500, true, true)]
    [InlineData(1080 - 360, 720, false, false)]
    [InlineData(1280 - 360, 720, false, true)]
    public void DockReservesRoomForControlsAndWindowChrome(double width, double height, bool workspace, bool expected)
    {
        var layout = ListeningPresentation.Measure(width, height, workspace, album: false);
        Assert.Equal(expected, layout.CanDock(width, height));
        if (expected)
        {
            Assert.True(Math.Max(330, layout.CoverWidth) <= (width - 2 * layout.Margin - 34) / 2);
            Assert.True(layout.CoverWidth + 250 <= height - layout.Inset);
        }
    }

    [Theory]
    [InlineData(290, 200)]
    [InlineData(360, 600)]
    [InlineData(680, 910)]
    [InlineData(1280, 2160)]
    public void BilingualCuesGetExtraRoomWithoutChangingTheScrollStridePerLine(double width, double height)
    {
        var plain = ListeningPresentation.LyricRowHeight(width, height, multiline: false);
        var bilingual = ListeningPresentation.LyricRowHeight(width, height, multiline: true);
        Assert.InRange(plain, 48, 96);
        Assert.InRange(bilingual, 64, 116);
        Assert.True(bilingual > plain);
        Assert.Equal(Math.Round(bilingual), bilingual);
    }

    [Theory]
    [InlineData(933, 116)]
    [InlineData(512, 70)]
    [InlineData(100, 64)]
    public void RollKeepsCenterBrightAndHidesClippedEdges(double height, double rowHeight)
    {
        Assert.Equal(1, ListeningPresentation.LineOpacity(0, height, rowHeight));
        Assert.Equal(0, ListeningPresentation.LineOpacity(height / 2 + rowHeight, height, rowHeight));
        if (height > 3 * rowHeight)
        {
            Assert.Equal(0, ListeningPresentation.LineOpacity(height / 2 - rowHeight * 0.3, height, rowHeight));
            Assert.InRange(ListeningPresentation.LineOpacity(height / 2 - rowHeight, height, rowHeight), 0.3, 0.7);
        }
    }

    [Theory]
    [InlineData(4, 1, 680)]
    [InlineData(0.6, 1, 480)]
    [InlineData(0.6, 2, 240)]
    [InlineData(0.3, 2, 0)]
    [InlineData(0, 1, 0)]
    public void LineTravelSettlesBeforeTheNextCue(double remaining, double speed, double expected)
        => Assert.Equal(expected, ListeningPresentation.LineTravelMs(remaining, speed), 5);

    [Theory]
    [InlineData(0, 0)]
    [InlineData(250, 250)]
    [InlineData(1200, 800)]
    public void UserTravelLimitStillRespectsPlaybackSpeed(double limit, double expected)
        => Assert.Equal(expected, ListeningPresentation.LineTravelMs(2, 2, limit), 5);

    [Theory]
    [InlineData(120, true, false, false)]
    [InlineData(121, false, false, false)]
    [InlineData(121, true, true, false)]
    [InlineData(121, true, false, true)]
    [InlineData(0, true, false, true)]
    public void StartCompletesOnlyWhenThePlayingClockMoves(double position, bool playing, bool buffering, bool expected)
        => Assert.Equal(expected, new ListeningStart(120).HasProgress(position, playing, buffering));

    [Fact]
    public void LinesGlideInSequenceWithoutOvershooting()
    {
        for (var row = -6; row <= 6; row++)
        {
            var previous = 0.0;
            for (var frame = 0; frame <= 60; frame++)
            {
                var elapsed = frame / 60.0;
                var position = ListeningPresentation.LineTravelProgress(elapsed, row);
                Assert.InRange(position, previous, 1);
                Assert.True(position <= ListeningPresentation.LineTravelProgress(elapsed, row - 1));
                previous = position;
            }

            Assert.Equal(1, previous);
        }

        Assert.InRange(ListeningPresentation.LineTravelProgress(0.5, 0), 0.65, 0.85);
        Assert.Equal(0, ListeningPresentation.LineTravelProgress(0.1, 2));
    }

    [Fact]
    public void RowsStartInOrderAndKeepMostOfTheTransitionForTravel()
    {
        var delays = Enumerable.Range(-6, 13).Select(ListeningPresentation.LineDelayFraction).ToArray();
        Assert.Equal(0f, delays[0]);
        Assert.True(delays.SequenceEqual(delays.Order()));
        Assert.True(delays[5] < delays[6] && delays[6] < delays[7]);
        Assert.InRange(delays[^1], 0.1f, 0.2f);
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
