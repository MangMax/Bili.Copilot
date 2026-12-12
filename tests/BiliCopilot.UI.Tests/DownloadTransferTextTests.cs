using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadTransferTextTests
{
    [Theory]
    [InlineData(null, null, 40L, 100L, 40L, 100L, 0.4)]
    [InlineData(50L, 200L, 40L, 100L, 50L, 200L, 0.25)]
    [InlineData(null, null, 40L, null, 40L, null, null)]
    [InlineData(40L, 20L, null, null, 40L, null, null)]
    [InlineData(null, null, null, null, null, null, null)]
    [InlineData(0L, 100L, 40L, 100L, null, null, null)]
    public void WaitingUsesOnlyKnownBytesAndValidTotals(
        long? received, long? total, long? pausedReceived, long? pausedTotal,
        long? expectedReceived, long? expectedTotal, double? expectedFraction)
    {
        var result = DownloadTransferText.WaitingProgress(received, total, pausedReceived, pausedTotal);

        Assert.Equal(expectedReceived, result.Received);
        Assert.Equal(expectedTotal, result.Total);
        Assert.Equal(expectedFraction, result.Fraction);
    }

    [Fact]
    public void IncludesPercentWhenProgressKnown()
    {
        var text = DownloadTransferText.FormatProgressPrefix("153 MB", "159 MB", 0.962);
        Assert.Equal("153 MB / 159 MB · 96%", text);
    }

    [Fact]
    public void OmitsPercentAtZeroAndFull()
    {
        Assert.Equal("0 B / 159 MB", DownloadTransferText.FormatProgressPrefix("0 B", "159 MB", 0));
        Assert.Equal("159 MB / 159 MB", DownloadTransferText.FormatProgressPrefix("159 MB", "159 MB", 1));
    }

    [Fact]
    public void OmitsPercentWhenProgressUnknown()
    {
        Assert.Equal("12 MB / —", DownloadTransferText.FormatProgressPrefix("12 MB", null, null));
    }

    [Fact]
    public void UnknownTotalRendersPlaceholder()
    {
        Assert.Equal("5 MB / — · 40%", DownloadTransferText.FormatProgressPrefix("5 MB", null, 0.4));
    }

    [Fact]
    public void OmitsPercentWhenAggregateViewDisablesIt()
    {
        var text = DownloadTransferText.FormatProgressPrefix("153 MB", "159 MB", 0.962, includePercent: false);
        Assert.Equal("153 MB / 159 MB", text);
    }

    [Fact]
    public void AggregateViewStillIncludesBytesAndSpeed()
    {
        var text = DownloadTransferText.FormatProgressPrefix("12 MB", null, 0.4, includePercent: false);
        Assert.Equal("12 MB / —", text);
    }
}
