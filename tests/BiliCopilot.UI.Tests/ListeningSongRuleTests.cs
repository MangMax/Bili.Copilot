// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class ListeningSongRuleTests
{
    [Theory]
    [InlineData(@"^\d+\.(?<artist>.+?) - (?<title>.+)$", "02.歌手 - 小夜曲", "小夜曲 歌手")]
    [InlineData(@"《([^》]+)》", "03《海》现场", "海")]
    [InlineData(@"^(?<title>.+)$", " 独奏 ", "独奏")]
    [InlineData(@"^(\d+)$", "独奏", null)]
    [InlineData(@"^.*$", "独奏", null)]
    [InlineData(@"(", "独奏", null)]
    [InlineData(@"(?<=a)(.*)", "abc", null)]
    [InlineData(@"^(.*)$", "  ", null)]
    public void ExtractsOnlyValidCaptures(string pattern, string input, string? expected)
        => Assert.Equal(expected, ListeningSongRule.TryExtract(pattern, input));

    [Fact]
    public void OversizedOrExpensivePatternsDoNotBlockMatching()
    {
        Assert.Null(ListeningSongRule.TryExtract(new string('a', 257) + "(b)", "b"));
        Assert.Null(ListeningSongRule.TryExtract("^(a+)+$", new string('a', 500) + "!"));
    }
}
