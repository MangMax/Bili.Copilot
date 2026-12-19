// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningTimelineLayoutTests
{
    private static readonly ListeningProgram Album = new(
        [new("First", 0, 90, null), new("Second", 90, 300, null), new("Third", 300, 420, null)], false);

    [Theory]
    [InlineData(1477)]
    [InlineData(453)]
    [InlineData(277)]
    public void SongBoundariesMatchSeekPositionsAtEverySize(double width)
    {
        var layout = new ListeningTimelineLayout(width, 10, 420);
        var spans = layout.Spans(Album);
        Assert.Equal(3, spans.Count);
        Assert.Equal(0, spans[0].Left);
        Assert.Equal(width, spans[^1].Left + spans[^1].Width, 6);
        for (var i = 1; i < spans.Count; i++)
        {
            var right = spans[i - 1].Left + spans[i - 1].Width;
            var left = spans[i].Left;
            Assert.InRange(left - right, 1.49, 3.01);
            var center = (left + right) / 2;
            Assert.Equal(Album.Songs[i].Start, layout.TimeAt(center), 6);
            Assert.Equal(i - 1, Album.IndexAt(layout.TimeAt(center - 1)));
            Assert.Equal(i, Album.IndexAt(layout.TimeAt(center + 1)));
        }
    }

    [Theory]
    [InlineData(373, 109, 6132.56, 1756.986887)]
    [InlineData(453, 141, 6132.56, 1882.682077)]
    [InlineData(277, 171, 4523.92, 2812.624419)]
    public void DragAndHoverShareTheSameThumbInset(double width, double x, double duration, double expected)
    {
        var layout = new ListeningTimelineLayout(width, 10, duration);
        Assert.Equal(expected, layout.TimeAt(x), 6);
        Assert.Equal(0, layout.TimeAt(0));
        Assert.Equal(duration, layout.TimeAt(width));
    }

    [Fact]
    public void UnmarkedOrSingleSongKeepsNativeTrack()
    {
        var layout = new ListeningTimelineLayout(277, 10, 420);
        Assert.Empty(layout.Spans(null));
        Assert.Empty(layout.Spans(new([Album.Songs[0]], false)));
        Assert.Empty(new ListeningTimelineLayout(0, 10, 420).Spans(Album));
        Assert.Empty(new ListeningTimelineLayout(277, 10, 0).Spans(Album));
        Assert.Empty(new ListeningTimelineLayout(277, 10, double.NaN).Spans(Album));
    }

    [Fact]
    public void UnmatchedIntroInterludeAndOutroRemainOnTheTimeline()
    {
        var layout = new ListeningTimelineLayout(410, 10, 400);
        var program = new ListeningProgram([new("A", 25, 135, null), new("B", 160, 320, null)], true);
        var spans = layout.Spans(program);
        Assert.Equal(5, spans.Count);
        Assert.Equal(0, layout.TimeAt(-10));
        Assert.Equal(400, layout.TimeAt(500));
        Assert.Equal(-1, program.IndexAt(layout.TimeAt(155)));
    }

    [Fact]
    public void FractionalOffsetsAtVideoEdgesDoNotCreateDots()
    {
        var layout = new ListeningTimelineLayout(1477, 10, 6132.56);
        var program = new ListeningProgram([new("A", 0.1, 330, null), new("B", 330, 6132, null)], false);
        var spans = layout.Spans(program);
        Assert.Equal(2, spans.Count);
        Assert.Equal(0, spans[0].Left);
        Assert.Equal(1477, spans[^1].Left + spans[^1].Width, 6);
    }

    [Fact]
    public void DenseCutsMergeVisuallyWithoutChangingSeekTargets()
    {
        var program = new ListeningProgram(Enumerable.Range(0, 64)
            .Select(i => new ListeningSegment($"Song {i}", i * 10, (i + 1) * 10, null)).ToArray(), true);
        var small = new ListeningTimelineLayout(180, 10, 640);
        var spans = small.Spans(program);
        Assert.InRange(spans.Count, 2, 63);
        Assert.All(spans, span => Assert.True(span.Width >= 2));
        Assert.Equal(32, program.IndexAt(small.TimeAt(90)));
        Assert.Equal(64, new ListeningTimelineLayout(700, 10, 640).Spans(program).Count);
    }
}
