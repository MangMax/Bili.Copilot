using BBDownT;
using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public class ExternalDownloadCommandTests
{
    private static readonly DownloadRequest Request = new("https://www.bilibili.com/video/av1", @"D:\My Videos", "")
    {
        Cookie = "test-cookie",
        AccessToken = "test-token",
        Encoding = "avc",
        UserAgent = "Test UA",
        Pages = "1,3",
        IncludeDanmaku = true,
    };

    [Fact]
    public void ClipboardTextNeverIncludesAuthenticationEvenForAnAuthenticatedRequest()
    {
        var text = ExternalDownloadCommand.CopyText(Request, "1080P");

        Assert.Equal("BBDown -e \"avc\" --work-dir \"D:\\My Videos\" -ua \"Test UA\" -q \"1080P\" --select-page \"1,3\" -dd \"https://www.bilibili.com/video/av1\"", text);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OnlyTheLaunchedProcessReceivesCredentialsWhenSupplied(bool authenticated)
    {
        var request = authenticated ? Request : Request with { Cookie = "", AccessToken = "" };
        var start = ExternalDownloadCommand.StartInfo(request, null);

        Assert.Equal("BBDown", start.FileName);
        Assert.Equal(authenticated, start.ArgumentList.Contains("--cookie"));
        Assert.Equal(authenticated, start.ArgumentList.Contains("test-cookie"));
        Assert.Equal(authenticated, start.ArgumentList.Contains("-token"));
        Assert.Equal(authenticated, start.ArgumentList.Contains("test-token"));
        Assert.Contains(Request.OutputDirectory, start.ArgumentList);
        Assert.Equal(Request.Url, start.ArgumentList.Last());
    }
}
