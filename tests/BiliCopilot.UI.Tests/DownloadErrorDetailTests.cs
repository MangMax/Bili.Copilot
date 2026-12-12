using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadErrorDetailTests
{
    private const string DiskAdvice = "磁盘读写失败，请检查下载目录的剩余空间和权限。";

    [Fact]
    public void EmptyInputReturnsEmpty()
    {
        Assert.Equal(string.Empty, DownloadErrorDetail.Format(null, DiskAdvice));
        Assert.Equal(string.Empty, DownloadErrorDetail.Format("  ", DiskAdvice).Trim());
    }

    [Fact]
    public void StripsInternalWorkspacePaths()
    {
        var raw = "没有权限读写文件或目录：Access to the path 'C:\\Users\\hp\\Videos\\Bili Downloads\\合集\\.bbdownt-abc.partial.mp4.lock' is denied.";
        var text = DownloadErrorDetail.Format(raw, DiskAdvice);
        Assert.DoesNotContain("bbdownt", text);
        Assert.DoesNotContain("C:\\", text);
        Assert.DoesNotContain("denied", text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AppendsDiskAdviceOnceForPermissionErrors()
    {
        var raw = "没有权限读写文件或目录：Access to the path 'C:\\out\\a.mp4' is denied.";
        var text = DownloadErrorDetail.Format(raw, DiskAdvice);
        Assert.Contains("磁盘读写失败", text);
        Assert.Equal(1, text.Split("磁盘读写失败").Length - 1);
    }

    [Fact]
    public void KeepsNonPathErrorsReadable()
    {
        var raw = "远端资源版本已变化，请重新解析后重试";
        var text = DownloadErrorDetail.Format(raw, DiskAdvice);
        Assert.Contains("远端资源版本已变化", text);
        Assert.DoesNotContain("磁盘读写失败", text);
    }

    [Fact]
    public void NetworkErrorDoesNotGetDiskAdvice()
    {
        var raw = "连接超时";
        var text = DownloadErrorDetail.Format(raw, DiskAdvice);
        Assert.Equal(raw, text);
    }
}
