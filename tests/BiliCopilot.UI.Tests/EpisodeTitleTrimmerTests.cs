using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class EpisodeTitleTrimmerTests
{
    [Theory]
    [InlineData("镜头调度与构图练习 5", "镜头调度与构图练习")]
    [InlineData("系列(001)——１２", "系列——全集")]
    [InlineData("系列 007", "系列")]
    public void Trim_OnlyDigitsLeft_PreservesFullTitle(string title, string series)
        => Assert.Equal(title, EpisodeTitleTrimmer.Trim(title, series));

    [Fact]
    public void Trim_NumberWithMeaningfulText_StillRemovesSeries()
        => Assert.Equal("5 分钟速成", EpisodeTitleTrimmer.Trim("系列 5 分钟速成", "系列"));

    [Fact]
    public void Trim_RemovesSeriesNameAndNumberWrapper()
        => Assert.Equal(
            "C#语言简介，搭建开发环境",
            EpisodeTitleTrimmer.Trim("C#语言入门详解(001)——C#语言简介，搭建开发环境", "C#语言入门详解——刘铁猛（33集全）"));

    [Fact]
    public void Trim_NumberWrapperWithoutSeriesName_AlsoRemoved()
        => Assert.Equal(
            "安装最新开发环境",
            EpisodeTitleTrimmer.Trim("(001.001)——安装最新开发环境", "任意标题"));

    [Fact]
    public void Trim_PlainTitle_Unchanged()
        => Assert.Equal("初识类与名称空间", EpisodeTitleTrimmer.Trim("初识类与名称空间", "总标题"));

    [Fact]
    public void Trim_OnlyWrapperLeft_FallsBackToOriginal()
        => Assert.Equal("(001)——", EpisodeTitleTrimmer.Trim("(001)——", null));

    [Fact]
    public void Trim_NullOrEmpty_ReturnsInput()
    {
        Assert.Equal(string.Empty, EpisodeTitleTrimmer.Trim(null, "x"));
        Assert.Equal(string.Empty, EpisodeTitleTrimmer.Trim("  ", "x"));
    }
}