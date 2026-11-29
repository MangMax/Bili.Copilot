// Copyright (c) Bili Copilot. All rights reserved.

using System.Diagnostics;

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// Runs an external download and waits for its exit code.
/// </summary>
internal static class DownloadProcessRunner
{
    /// <summary>
    /// Takes ownership of an unstarted process. Disposing it never terminates the child.
    /// </summary>
    public static async Task<int> RunAsync(Process process)
    {
        using (process)
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("The download process did not start.");
            }

            // No window-lifetime cancellation: closing the UI must not terminate downloads.
            await process.WaitForExitAsync().ConfigureAwait(false);
            return process.ExitCode;
        }
    }
}
