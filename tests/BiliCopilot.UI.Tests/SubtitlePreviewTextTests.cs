using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class SubtitlePreviewTextTests
{
    [Fact]
    public void ParsesSrtEntries()
    {
        const string srt = "1\r\n00:00:01,500 --> 00:00:04,000\r\n你好世界\r\n\r\n2\r\n00:00:05,000 --> 00:00:07,250\r\n第二行\n字幕\r\n";
        var entries = SubtitlePreviewText.Parse(srt);
        Assert.Equal(2, entries.Length);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), entries[0].Start);
        Assert.Equal(TimeSpan.FromMilliseconds(4000), entries[0].End);
        Assert.Equal("你好世界", entries[0].Text);
        Assert.Equal("第二行 字幕", entries[1].Text);
    }

    [Fact]
    public void ParsesVttEntriesAndStripsPositionInfo()
    {
        const string vtt = "WEBVTT\n\n00:01.000 --> 00:03.500 align:center\nhello <b>world</b>\n";
        var entries = SubtitlePreviewText.Parse(vtt);
        Assert.Single(entries);
        Assert.Equal(TimeSpan.FromSeconds(1), entries[0].Start);
        Assert.Equal("hello world", entries[0].Text);
    }

    [Fact]
    public void ParsesAssDialogueAndStripsOverrideTags()
    {
        const string ass = "[Script Info]\nTitle: test\n\n[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\nDialogue: 0,0:00:01.50,0:00:04.00,Default,,0,0,0,,{\\pos(320,240)}你好\\N世界\n";
        var entries = SubtitlePreviewText.Parse(ass);
        Assert.Single(entries);
        Assert.Equal(TimeSpan.FromMilliseconds(1500), entries[0].Start);
        Assert.Equal("你好 世界", entries[0].Text);
    }

    [Fact]
    public void EmptyAndGarbageInputYieldNoEntries()
    {
        Assert.Empty(SubtitlePreviewText.Parse(string.Empty));
        Assert.Empty(SubtitlePreviewText.Parse("not a subtitle file at all"));
    }

    [Fact]
    public void RenderFormatsTimestampsAndTruncates()
    {
        var entries = Enumerable.Range(0, 450)
            .Select(i => new SubtitlePreviewText.Entry(TimeSpan.FromSeconds(i), TimeSpan.FromSeconds(i + 1), $"line {i}"))
            .ToArray();
        var text = SubtitlePreviewText.Render(entries);
        Assert.Contains("00:00 → 00:01  line 0", text);
        Assert.Contains("共 450 条", text);
    }
}
