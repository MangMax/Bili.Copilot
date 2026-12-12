// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Toolkits;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;

namespace BiliCopilot.UI.Update;

internal static class UpdateDownloadProbe
{
    internal const int SampleSize = 512 * 1024;

    public static async Task<UpdateSourceProbe[]> RunAsync(
        HttpClient client, IReadOnlyList<string> candidates, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        budget.CancelAfter(TimeSpan.FromSeconds(6));
        var timer = Stopwatch.StartNew();
        var found = 0;

        async Task<UpdateSourceProbe> ProbeAsync(string url)
        {
            var token = budget.Token;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Range = new RangeHeaderValue(0, SampleSize - 1);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
                var partial = response.StatusCode == HttpStatusCode.PartialContent;
                var range = response.Content.Headers.ContentRange;
                var total = partial ? range?.Length : response.Content.Headers.ContentLength;
                var size = (int)Math.Min(total ?? SampleSize, SampleSize);
                if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.PartialContent)
                    || size < 4 || (partial && (range?.Unit != "bytes" || range.From != 0 || range.To != size - 1)))
                {
                    return Failed();
                }

                await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
                var buffer = new byte[32 * 1024];
                // MSIX 和 ZIP 都以本地文件头开头，拦截镜像的 HTML 错误页。
                await stream.ReadExactlyAsync(buffer.AsMemory(0, 4), token).ConfigureAwait(false);
                if (!buffer.AsSpan(0, 4).SequenceEqual("PK\x03\x04"u8))
                {
                    return Failed();
                }

                for (var remaining = size - 4; remaining > 0; remaining -= buffer.Length)
                {
                    await stream.ReadExactlyAsync(buffer.AsMemory(0, Math.Min(buffer.Length, remaining)), token).ConfigureAwait(false);
                }

                // 首个样本完成后只给相近的源留半秒，避免等待失联镜像耗尽总预算。
                var elapsed = timer.ElapsedMilliseconds;
                if (Interlocked.Exchange(ref found, 1) == 0 && elapsed < 5500)
                {
                    budget.CancelAfter(TimeSpan.FromMilliseconds(500));
                }

                return new(url, true, elapsed, partial, total ?? 0);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or FormatException or InvalidOperationException or ArgumentException)
            {
                return Failed();
            }

            UpdateSourceProbe Failed() => new(url, false, timer.ElapsedMilliseconds, false, 0);
        }

        var results = await Task.WhenAll(candidates.Select(ProbeAsync)).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return results;
    }
}
