// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;

namespace BiliCopilot.UI.Tests;

internal static class SponsorTestData
{
    internal const string ValidJson = """
        [
          {
            "cid": "168885122",
            "category": "sponsor",
            "actionType": "skip",
            "segment": [300.019, 600.014],
            "UUID": "d0f1e2a3",
            "videoDuration": 1801
          }
        ]
        """;

    internal const string BucketJson = """[{"videoID":"BV1xx","segments":""" + ValidJson + "}]";

    internal static HttpResponseMessage JsonResponse(string content)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(content, Encoding.UTF8, "application/json"),
        };

    internal sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan span) => _now += span;
    }

    internal sealed class RecordingHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler)
        : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        public IEnumerable<Uri> RequestedUris => Requests.Select(request => request.RequestUri!);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            return handler(request, cancellationToken);
        }
    }
}
