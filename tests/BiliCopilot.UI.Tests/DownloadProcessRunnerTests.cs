using System.Diagnostics;
using BiliCopilot.UI.Toolkits;
using Xunit.Abstractions;

namespace BiliCopilot.UI.Tests;

public sealed class DownloadProcessRunnerTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public async Task DownloadReturnsExitCodeAndReleasesHandle(int exitCode)
    {
        using var process = CreateDownload(exitCode);
        var operation = DownloadProcessRunner.RunAsync(process);
        var handle = process.SafeHandle;
        Assert.False(operation.IsCompleted);
        Assert.False(process.HasExited);
        await process.StandardInput.WriteLineAsync("finish");
        Assert.Equal(exitCode, await operation.WaitAsync(TimeSpan.FromSeconds(15)));
        Assert.True(handle.IsClosed);
    }

    [Fact]
    public async Task StartFailureDisposesProcess()
    {
        using var process = new Process
        {
            StartInfo = new ProcessStartInfo(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing.exe"))
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(
            () => DownloadProcessRunner.RunAsync(process));
        Assert.Throws<ObjectDisposedException>(() => process.Start());
    }

    [Fact]
    public async Task RepeatedDownloadsReleaseHandlesAndRecordWaitingResources()
    {
        // Warm process/async infrastructure before collecting descriptive (not threshold) samples.
        await CompleteBatch(1);
        Sample("warm");
        for (var batch = 1; batch <= 3; batch++)
        {
            await CompleteBatch(10);
            Sample($"completed-{batch * 10}");
        }
    }

    private async Task CompleteBatch(int count)
    {
        var children = Enumerable.Range(0, count).Select(_ => CreateDownload()).ToArray();
        try
        {
            var operations = children.Select(DownloadProcessRunner.RunAsync).ToArray();
            var handles = children.Select(p => p.SafeHandle).ToArray();
            Assert.All(operations, operation => Assert.False(operation.IsCompleted));
            Sample($"waiting-{count}");
            foreach (var child in children)
            {
                await child.StandardInput.WriteLineAsync("finish");
            }

            Assert.All(await Task.WhenAll(operations).WaitAsync(TimeSpan.FromSeconds(15)), code => Assert.Equal(0, code));
            Assert.All(handles, handle => Assert.True(handle.IsClosed));
        }
        finally
        {
            // Closing stdin lets a child exit even if an assertion fails. No Kill policy.
            foreach (var child in children) child.Dispose();
        }
    }

    private void Sample(string phase)
    {
        using var host = Process.GetCurrentProcess();
        var waiting = 0;
        foreach (ProcessThread thread in host.Threads)
        {
            using (thread)
            {
                if (thread.ThreadState == System.Diagnostics.ThreadState.Wait) waiting++;
            }
        }

        ThreadPool.GetAvailableThreads(out var available, out _);
        ThreadPool.GetMaxThreads(out var maximum, out _);
        output.WriteLine($"{phase}: handles={host.HandleCount}, OS threads={host.Threads.Count}, OS waiting={waiting}, pool busy={maximum - available}, pool threads={ThreadPool.ThreadCount}");
    }

    private static Process CreateDownload(int exitCode = 0) => new()
    {
        StartInfo = new ProcessStartInfo("cmd.exe", $"/d /q /c \"set /p gate= & exit /b {exitCode}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
        },
    };
}
