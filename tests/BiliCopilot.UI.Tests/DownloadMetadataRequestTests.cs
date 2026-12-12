using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadMetadataRequestTests
{
    [Fact]
    public void OldResponseCannotOverwriteAnotherSessionOrANewerRequest()
    {
        var a = new object();
        var b = new object();
        var first = new DownloadMetadataRequest(a);
        Assert.True(first.CanApply(a, first));
        Assert.False(first.CanApply(null, first));
        Assert.False(first.CanApply(b, first));

        var second = new DownloadMetadataRequest(b);
        Assert.True(second.CanApply(b, second));
        Assert.False(first.CanApply(a, second));
        Assert.False(first.CanApply(a, new DownloadMetadataRequest(a)));
        Assert.False(first.CanApply(a, null));
    }
}
