// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningLyricsTests
{
    [Fact]
    public void RepeatedLinesAreOrderedAndEmptyTimestampsClearTheDisplay()
    {
        var lines = ListeningLyrics.Parse("\uFEFF[ti:demo]\r\n[00:12.4][00:01.40]A\r\n[00:03.650]\r\n[offset:+400]", 20);

        Assert.Equal(2, lines.Count);
        Assert.Equal(1, lines[0].Start);
        Assert.Equal(3.25, lines[0].End);
        Assert.Equal(12, lines[1].Start);
        Assert.Equal(20, lines[1].End);
        Assert.Empty(lines[0].Words);
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, 0.99, out var intro));
        Assert.Equal(0, intro);
        Assert.Equal(0, ListeningLyrics.FindIndex(lines, 1));
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, 3.25, out var next));
        Assert.Equal(1, next);
        Assert.Equal(1, ListeningLyrics.FindIndex(lines, 12));
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, 20, out var end));
        Assert.Equal(lines.Count, end);
    }

    [Fact]
    public void RepeatedEnhancedLyricsShiftEachWordAndKeepSpaces()
    {
        var lines = ListeningLyrics.Parse("[offset:-250]\n[00:10.00][00:20.00]<00:10.00>A <00:10.50>B<00:11.20>\n[00:23]C", 30);

        Assert.Equal("A B", lines[1].Text);
        Assert.Equal("A B", string.Concat(lines[1].Words.Select(word => word.Text)));
        Assert.Equal(new ListeningWord(10.25, 10.75, "A "), lines[0].Words[0]);
        Assert.Equal(new ListeningWord(20.75, 21.45, "B"), lines[1].Words[1]);
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, 22));
    }

    [Fact]
    public void ALineWithoutTheFinalWordTagEndsAtTheNextLine()
    {
        var lines = ListeningLyrics.Parse("[128:01.005]月<128:01.345>光\n[128:02]风", 7800);

        Assert.Equal(new ListeningWord(7681.005, 7681.345, "月"), lines[0].Words[0]);
        Assert.Equal(new ListeningWord(7681.345, 7682, "光"), lines[0].Words[1]);
        Assert.Equal(1, ListeningLyrics.FindIndex(lines, 7682));
    }

    [Fact]
    public void DuplicateTimesRetainTheOriginalAndTranslationWithoutCreatingBlankRows()
    {
        var lines = ListeningLyrics.Parse("[00:01]A\n[00:01]A\n[00:01]甲\n[00:02]<00:02.00>\n[00:03]B", 4);
        Assert.Equal(2, lines.Count);
        Assert.Equal("A\n甲", lines[0].Text);
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, 2));
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, double.NaN));
    }

    [Fact]
    public void OutOfOrderWordTagsStillLeaveAReadableLine()
    {
        var line = Assert.Single(ListeningLyrics.Parse("[00:01]<00:02>A<00:01.50>B", 3));
        Assert.Equal("AB", line.Text);
        Assert.Empty(line.Words);
    }

    [Fact]
    public void SubtitlesKeepMultilineCaptionsAndExplicitGapsOnLongVideos()
    {
        const string Srt = "1\r\n25:00:02,001 --> 25:00:03,005\r\n<i>A</i>\r\nB\r\n\r\n2\r\n25:00:04,000 --> 25:00:08,000\r\nC";
        var lines = ListeningLyrics.Parse(Srt, 90006);

        Assert.Equal(2, lines.Count);
        Assert.Equal("A\nB", lines[0].Text);
        Assert.Empty(lines[0].Words);
        Assert.Equal(90002.001, lines[0].Start);
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, 90003.005));
        Assert.Equal(1, ListeningLyrics.FindIndex(lines, 90004));
        Assert.Equal(90006, lines[1].End);
    }

    [Theory]
    [InlineData("")]
    [InlineData("plain text")]
    [InlineData("[00:79.00]invalid\n[offset:abc]\n[99999999999999999999:00]overflow")]
    [InlineData("1\n00:00:09,000 --> 00:00:04,000\nbackwards")]
    public void InvalidInputDoesNotCreateAnActiveLine(string text)
    {
        var lines = ListeningLyrics.Parse(text, double.NaN);
        Assert.Empty(lines);
        Assert.Equal(-1, ListeningLyrics.FindIndex(lines, 0));
    }

    [Theory]
    [InlineData("【4K修复】歌手《夜航》官方MV", "音乐频道", "夜航")]
    [InlineData("P02. Artist - Blue River (Official Video)", "channel", "Artist Blue River")]
    [InlineData("白云", "上传账号", "白云")]
    [InlineData("", null, "")]
    public void SearchSuggestionRemovesVideoLabelsWithoutAppendingTheUploader(string title, string? author, string expected)
        => Assert.Equal(expected, ListeningLyrics.SuggestQuery(title, author));
}
