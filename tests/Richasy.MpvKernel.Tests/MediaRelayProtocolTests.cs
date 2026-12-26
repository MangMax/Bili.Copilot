using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using Richasy.MpvKernel.Relay;
using Richasy.MpvKernel.Tests.Support;
using Xunit.Abstractions;

namespace Richasy.MpvKernel.Tests;

/// <summary>
/// Shared harness for the protocol-level relay tests: fast timeouts, byte-exact readers,
/// polling waits and a timeout wrapper so a broken relay fails instead of hanging the run.
/// </summary>
internal static class RelayTestKit
{
    public const long FileLength = (3 * 1024 * 1024) + 12345;

    public static readonly LoopbackMediaRelayOptions FastOptions = new()
    {
        ConnectTimeout = TimeSpan.FromMilliseconds(800),
        ResponseTimeout = TimeSpan.FromMilliseconds(800),
        ReadTimeout = TimeSpan.FromMilliseconds(800),
        RequestHeadTimeout = TimeSpan.FromMilliseconds(800),
    };

    public static readonly Dictionary<string, string> UpstreamHeaders = new()
    {
        ["User-Agent"] = "RelayCheck/1.0 (test)",
        ["Referer"] = "https://referer.example",
        ["Cookie"] = "SESSDATA=upstream-secret",
    };

    public static HttpClient CreateClient()
        => new(new SocketsHttpHandler { UseProxy = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.None })
        {
            Timeout = TimeSpan.FromSeconds(30),
        };

    public static RelayUpstream Upstream(RelayFakeNode node) => new(node.Url, node.Name);

    // A port nothing listens on: connecting is refused at once.
    public static RelayUpstream Dead(string name)
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return new($"http://127.0.0.1:{port}/file.m4s?sign={name}", name);
    }

    public static RelayStreamRegistration Registration(params RelayUpstream[] upstreams)
        => new() { Upstreams = upstreams, Headers = UpstreamHeaders };

    // Reads a response body and compares every byte with the file, from the given offset on.
    public static async Task<(long Count, bool Matches)> ReadAsync(Stream body, long offset, long? stopAfter = null, int chunk = 32 * 1024)
    {
        var buffer = new byte[chunk];
        var expected = new byte[chunk];
        long count = 0;
        var matches = true;
        while (stopAfter is null || count < stopAfter)
        {
            var wanted = stopAfter is { } stop ? (int)Math.Min(chunk, stop - count) : chunk;
            int read;
            try
            {
                read = await body.ReadAsync(buffer.AsMemory(0, wanted));
            }
            catch (Exception ex) when (ex is IOException or HttpRequestException)
            {
                // The relay ended the body before the promised length.
                break;
            }

            if (read <= 0)
            {
                break;
            }

            RelayFakeNode.Fill(expected.AsSpan(0, read), offset + count);
            matches &= buffer.AsSpan(0, read).SequenceEqual(expected.AsSpan(0, read));
            count += read;
        }

        return (count, matches);
    }

    // GETs the whole body (or a range) and returns status, body outcome and the response head fields the tests look at.
    public static async Task<GetResult> GetAsync(HttpClient client, string url, long? from = null, long? to = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (from is not null || to is not null)
        {
            request.Headers.Range = new RangeHeaderValue(from, to);
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync();
        var start = response.Content.Headers.ContentRange?.From ?? 0;
        var (count, matches) = await ReadAsync(body, start);
        return new GetResult(
            response.StatusCode,
            count,
            matches,
            response.Content.Headers.ContentRange?.ToString(),
            response.Content.Headers.ContentType?.MediaType,
            response.Content.Headers.ContentLength,
            string.Join(',', response.Headers.AcceptRanges),
            response.Headers.CacheControl?.NoStore == true,
            response.Headers.Contains("Set-Cookie"));
    }

    public sealed record GetResult(
        HttpStatusCode Status,
        long Count,
        bool Matches,
        string? ContentRange,
        string? ContentType,
        long? ContentLength,
        string AcceptRanges,
        bool NoStore,
        bool HasSetCookie);

    // Polling instead of fixed delays: fast when the relay is quick, patient when the machine is slow.
    public static async Task<bool> WaitAsync(Func<bool> condition, int milliseconds = 5000)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.ElapsedMilliseconds > milliseconds)
            {
                return false;
            }

            await Task.Delay(20);
        }

        return true;
    }

    // xunit has no per-test timeout: every scripted test runs inside a wrapper that ends it after a minute.
    public static async Task Timed(Func<Task> test, int seconds = 60)
        => await test().WaitAsync(TimeSpan.FromSeconds(seconds));

    public sealed class FailureCollector
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<RelayUpstreamFailedEventArgs> _events = new();

        public int Count => _events.Count;

        public bool IsEmpty => _events.IsEmpty;

        public void Attach(LoopbackMediaRelay relay) => relay.UpstreamFailed += (_, e) => _events.Enqueue(e);

        public RelayUpstreamFailedEventArgs? Peek() => _events.TryPeek(out var item) ? item : null;
    }
}

/// <summary>
/// Requests, range mapping, headers, handover and length consistency against fake nodes on the
/// loopback interface: what the player receives must be the file, byte for byte.
/// </summary>
public sealed class MediaRelayProtocolTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(100, 20)]
    [InlineData(140, 60)]
    [InlineData(500, 420)]
    public void VirtualFile_MapsFragmentTailAndEndInBothDirections(long upstream, long player)
    {
        var map = new RelayVirtualOffsetMap(20, 40, 100, 500);
        Assert.Equal(140, map.UpstreamTailOffset);
        Assert.False(map.TryMapToUpstream(19, out _));
        Assert.Equal(player, map.MapToVirtual(upstream));
        Assert.True(map.TryMapToUpstream(player, out var mapped));
        Assert.Equal(upstream, mapped);
    }

    [Fact]
    public Task Requests_WholeFileAndStatistics() => RelayTestKit.Timed(async () =>
    {
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        using var client = RelayTestKit.CreateClient();
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node)));
        Assert.True(
            url.StartsWith($"http://127.0.0.1:{relay.Port}/", StringComparison.Ordinal) && url.EndsWith("/v1", StringComparison.Ordinal) && url.Length > 80,
            "url is loopback with a token");

        var whole = await RelayTestKit.GetAsync(client, url);
        Assert.True(whole.Status == HttpStatusCode.OK && whole.Count == RelayTestKit.FileLength && whole.Matches, $"whole file: status={whole.Status} count={whole.Count} matches={whole.Matches}");
        Assert.Equal("video/mp4", whole.ContentType);
        Assert.Equal("bytes", whole.AcceptRanges);

        Assert.True(await RelayTestKit.WaitAsync(() => relay.GetStatistics("v1")?.ActiveRequests == 0));
        var stats = relay.GetStatistics("v1");
        Assert.NotNull(stats);
        Assert.Equal(RelayTestKit.FileLength, stats.Value.ForwardUpstreamOffset);
        Assert.NotNull(stats.Value.LastDeliveredAt);
        Assert.Equal(new RelayDeliveredRange(0, RelayTestKit.FileLength), Assert.Single(stats.Value.DeliveryCoverage!.Ranges));
        Assert.True(stats is { Length: RelayTestKit.FileLength, ActiveRequests: 0, Failovers: 0, Handovers: 0, FirstByteTime: not null } && stats.Value.UpstreamBytes == RelayTestKit.FileLength && stats.Value.Current.Label == "a",
            $"statistics: upstream={stats?.UpstreamBytes} length={stats?.Length} label={stats?.Current.Label}");
        Assert.True(relay.GetStatistics("nope") is null, "statistics of unknown key");

        Assert.Throws<ArgumentException>(() => relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node))));
    });

    [Fact]
    public Task Requests_RangeMapping() => RelayTestKit.Timed(async () =>
    {
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        using var client = RelayTestKit.CreateClient();
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node)));

        var open = await RelayTestKit.GetAsync(client, url, 1_000_000);
        Assert.True(open.Status == HttpStatusCode.PartialContent && open.Count == RelayTestKit.FileLength - 1_000_000 && open.Matches, $"open range: count={open.Count} matches={open.Matches}");
        Assert.Equal($"bytes 1000000-{RelayTestKit.FileLength - 1}/{RelayTestKit.FileLength}", open.ContentRange);

        var closed = await RelayTestKit.GetAsync(client, url, 4096, 8191);
        Assert.True(closed.Status == HttpStatusCode.PartialContent && closed.Count == 4096 && closed.Matches, "closed range");

        var clamped = await RelayTestKit.GetAsync(client, url, RelayTestKit.FileLength - 10, RelayTestKit.FileLength + 500);
        Assert.True(clamped.Status == HttpStatusCode.PartialContent && clamped.Count == 10 && clamped.Matches, "range clamped to the end");

        var suffix = await RelayTestKit.GetAsync(client, url, null, 100);
        Assert.True(suffix.Status == HttpStatusCode.PartialContent && suffix.Count == 100 && suffix.Matches, $"suffix range: count={suffix.Count} matches={suffix.Matches}");

        var beyond = await RelayTestKit.GetAsync(client, url, RelayTestKit.FileLength);
        Assert.True(beyond.Status == HttpStatusCode.RequestedRangeNotSatisfiable && beyond.Count == 0, "range past the end");
        Assert.Equal($"bytes */{RelayTestKit.FileLength}", beyond.ContentRange);
    });

    [Fact]
    public Task Requests_HeadAndMethodAndNotFound() => RelayTestKit.Timed(async () =>
    {
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        using var client = RelayTestKit.CreateClient();
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node)));

        using var head = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
        Assert.True(head.StatusCode == HttpStatusCode.OK && head.Content.Headers.ContentLength == RelayTestKit.FileLength, $"head: status={head.StatusCode} length={head.Content.Headers.ContentLength}");

        using var post = await client.PostAsync(url, new StringContent("x"));
        Assert.Equal(HttpStatusCode.MethodNotAllowed, post.StatusCode);

        var slash = url.LastIndexOf('/');
        using var unknown = await client.GetAsync(url[..slash] + "/v2");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        using var wrong = await client.GetAsync($"http://127.0.0.1:{relay.Port}/{new string('0', 64)}/v1");
        Assert.Equal(HttpStatusCode.NotFound, wrong.StatusCode);
        using var bare = await client.GetAsync($"http://127.0.0.1:{relay.Port}/v1");
        Assert.Equal(HttpStatusCode.NotFound, bare.StatusCode);
        using var root = await client.GetAsync($"http://127.0.0.1:{relay.Port}/");
        Assert.Equal(HttpStatusCode.NotFound, root.StatusCode);

        // A rejected request is refused before any upstream is asked.
        var requestsBefore = node.Requests;
        using var probe = await client.GetAsync($"http://127.0.0.1:{relay.Port}/{new string('0', 64)}/v1");
        Assert.Equal(HttpStatusCode.NotFound, probe.StatusCode);
        Assert.Equal(requestsBefore, node.Requests);
    });

    [Fact]
    public Task Requests_MalformedAndSilentClients() => RelayTestKit.Timed(async () =>
    {
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node)));

        using (var raw = new TcpClient())
        {
            await raw.ConnectAsync(IPAddress.Loopback, relay.Port);
            await raw.GetStream().WriteAsync("hello\r\n\r\n"u8.ToArray());
            var answer = new byte[64];
            var read = await raw.GetStream().ReadAsync(answer).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(Encoding.ASCII.GetString(answer, 0, read).StartsWith("HTTP/1.1 400", StringComparison.Ordinal), "not http is refused with 400");
        }

        using (var silent = new TcpClient())
        {
            await silent.ConnectAsync(IPAddress.Loopback, relay.Port);
            var watch = Stopwatch.StartNew();
            var read = await silent.GetStream().ReadAsync(new byte[16]).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(read == 0 && watch.ElapsedMilliseconds < 5000, $"silent client is dropped: read={read} after {watch.ElapsedMilliseconds} ms");
            output.WriteLine($"silent client dropped after {watch.ElapsedMilliseconds} ms");
        }
    });

    [Fact]
    public Task Headers_IsolationAndPassThrough() => RelayTestKit.Timed(async () =>
    {
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        using var client = RelayTestKit.CreateClient();
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node)));
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Range = new RangeHeaderValue(10, 19);
        request.Headers.TryAddWithoutValidation("Cookie", "client-cookie=1");
        request.Headers.TryAddWithoutValidation("X-Client", "client-header");
        request.Headers.TryAddWithoutValidation("User-Agent", "client-agent");
        using var response = await client.SendAsync(request);
        await response.Content.ReadAsByteArrayAsync();
        node.Heads.TryDequeue(out var head);
        head ??= string.Empty;
        Assert.True(
            head.Contains("User-Agent: RelayCheck/1.0 (test)\r\n", StringComparison.Ordinal)
            && head.Contains("Referer: https://referer.example\r\n", StringComparison.Ordinal)
            && head.Contains("Cookie: SESSDATA=upstream-secret\r\n", StringComparison.Ordinal),
            "user agent, referer and cookie go upstream");
        Assert.False(head.Contains("client-", StringComparison.Ordinal), "nothing of the client goes upstream");
        Assert.True(head.Contains("Range: bytes=10-19\r\n", StringComparison.Ordinal), "range is translated");
        Assert.True(head.StartsWith("GET /file.m4s?deadline=1&sign=a HTTP/1.1\r\n", StringComparison.Ordinal), "signed query is kept");
        Assert.True(!response.Headers.Contains("Set-Cookie") && response.Headers.CacheControl?.NoStore == true, "nothing upstream reaches the client");
    });

    [Fact]
    public Task Handover_MidResponseContinuation() => RelayTestKit.Timed(async () =>
    {
        await using var a = new RelayFakeNode("a", RelayTestKit.FileLength) { Throttle = 400_000 };
        await using var b = new RelayFakeNode("b", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        using var client = RelayTestKit.CreateClient();
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(a), RelayTestKit.Upstream(b)));
        Assert.False(relay.SwitchNode("v1", "http://127.0.0.1:1/other"), "unknown address");
        Assert.False(relay.SwitchNode("nope", b.Url), "unknown key");

        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync();
        var first = await RelayTestKit.ReadAsync(body, 0, 200_000);
        Assert.True(first is { Count: 200_000, Matches: true } && b.Served == 0, $"before: count={first.Count} b-served={b.Served}");
        var watch = Stopwatch.StartNew();
        Assert.True(relay.SwitchNode("v1", b.Url), "switch accepted");
        var rest = await RelayTestKit.ReadAsync(body, 200_000);
        Assert.True(rest.Matches && first.Count + rest.Count == RelayTestKit.FileLength, $"one response, every byte right: {first.Count + rest.Count} bytes");
        output.WriteLine($"handover completed {watch.ElapsedMilliseconds} ms after the switch");
        Assert.True(b.Served > RelayTestKit.FileLength / 2 && a.Served < RelayTestKit.FileLength / 2 && a.Served + b.Served >= RelayTestKit.FileLength, $"the rest came from the other node: a={a.Served} b={b.Served}");
        Assert.Equal(1, relay.GetStatistics("v1")?.Requests);
        var stats = relay.GetStatistics("v1");
        Assert.True(stats is { Handovers: 1, Failovers: 0 } && stats.Value.Current.Label == "b", $"counted, and no failure: handovers={stats?.Handovers} failovers={stats?.Failovers}");
        Assert.True(await RelayTestKit.WaitAsync(() => a.Open == 0), $"the old node was let go: open={a.Open}");
        Assert.True(relay.SwitchNode("v1", b.Url) && relay.GetStatistics("v1")?.Handovers == 1, "same address again changes nothing");
    });

    [Fact]
    public Task Handover_InterruptsSilentNodeAtOnce() => RelayTestKit.Timed(async () =>
    {
        await using var b = new RelayFakeNode("b", RelayTestKit.FileLength);
        await using var c = new RelayFakeNode("c", RelayTestKit.FileLength) { Mode = RelayFakeNodeMode.StallBody, Limit = 50_000 };
        await using var slow = LoopbackMediaRelay.Start(new() { ReadTimeout = TimeSpan.FromSeconds(30), ResponseTimeout = TimeSpan.FromSeconds(30) });
        using var client = RelayTestKit.CreateClient();
        var stalled = slow.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(c), RelayTestKit.Upstream(b)));
        using var second = await client.GetAsync(stalled, HttpCompletionOption.ResponseHeadersRead);
        await using var secondBody = await second.Content.ReadAsStreamAsync();
        var head = await RelayTestKit.ReadAsync(secondBody, 0, 50_000);
        await Task.Delay(200);
        var watch = Stopwatch.StartNew();
        slow.SwitchNode("v1", b.Url);
        var tail = await RelayTestKit.ReadAsync(secondBody, 50_000);
        Assert.True(head.Matches && tail.Matches && head.Count + tail.Count == RelayTestKit.FileLength && watch.ElapsedMilliseconds < 5000, $"interrupts a silent node at once: {watch.ElapsedMilliseconds} ms");
        output.WriteLine($"silent node interrupted in {watch.ElapsedMilliseconds} ms");
    });

    [Fact]
    public Task Length_MismatchRefusedAndRegisteredTruth() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var a = new RelayFakeNode("a", RelayTestKit.FileLength) { Throttle = 600_000 };
        await using var other = new RelayFakeNode("other", RelayTestKit.FileLength + 1000);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(a), RelayTestKit.Upstream(other)));
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync();
        var first = await RelayTestKit.ReadAsync(body, 0, 100_000);
        relay.SwitchNode("v1", other.Url);
        var rest = await RelayTestKit.ReadAsync(body, 100_000);
        var stats = relay.GetStatistics("v1");
        Assert.True(
            first.Matches && rest.Matches && first.Count + rest.Count == RelayTestKit.FileLength
            && stats is { Handovers: 0 } && stats.Value.Current.Label == "a" && stats.Value.UpstreamBytes == RelayTestKit.FileLength,
            $"a node with another file is refused: handovers={stats?.Handovers} label={stats?.Current.Label} upstream={stats?.UpstreamBytes}");
        var failure = failures.Peek();
        Assert.True(failure is { Reason: RelayFailureReason.Length } && failure.Failed.Label == "other" && failure.Current.Label == "a",
            $"length mismatch reported: reason={failure?.Reason}");

        // A length given at registration is the truth from the first request on.
        await using var known = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var fixedUrl = known.Register("v1", new() { Upstreams = [RelayTestKit.Upstream(other), RelayTestKit.Upstream(a)], Length = RelayTestKit.FileLength });
        var result = await RelayTestKit.GetAsync(client, fixedUrl, RelayTestKit.FileLength - 5000);
        Assert.True(result is { Count: 5000, Matches: true } && known.GetStatistics("v1")?.Current.Label == "a",
            $"registered length: count={result.Count} matches={result.Matches} label={known.GetStatistics("v1")?.Current.Label}");
    });

    [Fact]
    public Task Backpressure_ReaderStopsTheRelay() => RelayTestKit.Timed(async () =>
    {
        const long big = 96L * 1024 * 1024;
        using var client = RelayTestKit.CreateClient();
        await using var node = new RelayFakeNode("a", big);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node)));
        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync();
        var first = await RelayTestKit.ReadAsync(body, 0, 64 * 1024);
        Assert.True(first is { Count: 64 * 1024, Matches: true });

        // TCP buffers can still accept a few writes after the reader stops. Require a
        // continuous quiet period instead of assuming they fill at a fixed instant.
        var held = node.Served;
        var quiet = Stopwatch.StartNew();
        var stopped = await RelayTestKit.WaitAsync(() =>
        {
            var served = node.Served;
            Assert.True(served < big / 4, $"relay read ahead {served / 1024} KiB of {big / 1024} KiB");
            if (served != held)
            {
                held = served;
                quiet.Restart();
            }

            return quiet.Elapsed >= TimeSpan.FromSeconds(2);
        }, milliseconds: 8000);
        Assert.True(stopped, $"relay did not settle after the reader stopped: served {held / 1024} KiB");
        output.WriteLine($"backpressure held at {held / 1024} KiB");
        var more = await RelayTestKit.ReadAsync(body, 64 * 1024, 4 * 1024 * 1024);
        var failovers = relay.GetStatistics("v1")?.Failovers;
        Assert.True(more is { Count: 4 * 1024 * 1024, Matches: true } && failovers == 0, $"reading goes on: count={more.Count} failovers={failovers}");
        var rate = relay.GetStatistics("v1")?.BytesPerSecond ?? 0;
        Assert.True(rate > 100_000, $"rate is measured: {rate / 1024:0} KiB/s");
        output.WriteLine($"measured rate {rate / 1024:0} KiB/s");
    });
}

/// <summary>
/// The failover matrix: dead, refusing, cutting and silent nodes, and what the player sees instead.
/// </summary>
public sealed class MediaRelayFailoverTests(ITestOutputHelper output)
{
    [Fact]
    public Task Failover_ConnectionRefused() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var good = new RelayFakeNode("good", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Dead("dead"), RelayTestKit.Upstream(good)));
        var result = await RelayTestKit.GetAsync(client, url, 500);
        Assert.True(result is { Status: HttpStatusCode.PartialContent, Count: RelayTestKit.FileLength - 500, Matches: true }, $"dead node: count={result.Count} matches={result.Matches}");
        var failure = failures.Peek();
        Assert.True(failures.Count == 1
            && failure is { Key: "v1", Reason: RelayFailureReason.Connect or RelayFailureReason.Timeout }
            && failure.Failed.Label == "dead" && failure.Current.Label == "good",
            $"dead node reported: reason={failure?.Reason}");
        Assert.True(relay.GetStatistics("v1") is { Failovers: 1 } stats && stats.Current.Label == "good", "stays on the node that works");
        var again = await RelayTestKit.GetAsync(client, url, 0, 99);
        Assert.True(again is { Count: 100, Matches: true } && failures.Count == 1, "the dead node is not asked again");
    });

    [Fact]
    public Task Failover_ErrorStatus() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var good = new RelayFakeNode("good", RelayTestKit.FileLength);
        await using var forbidden = new RelayFakeNode("forbidden", RelayTestKit.FileLength) { Mode = RelayFakeNodeMode.Forbidden };
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var result = await RelayTestKit.GetAsync(client, relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(forbidden), RelayTestKit.Upstream(good))));
        Assert.True(result is { Status: HttpStatusCode.OK, Count: RelayTestKit.FileLength, Matches: true }, $"error status: count={result.Count} matches={result.Matches}");
        Assert.True(failures.Peek()?.Reason == RelayFailureReason.Status, $"403 reported: reason={failures.Peek()?.Reason}");
    });

    [Fact]
    public Task Failover_BodyCutShort() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var good = new RelayFakeNode("good", RelayTestKit.FileLength);
        await using var cut = new RelayFakeNode("cut", RelayTestKit.FileLength) { Mode = RelayFakeNodeMode.CutOnce, Limit = 300_000 };
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var result = await RelayTestKit.GetAsync(client, relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(cut), RelayTestKit.Upstream(good))));
        Assert.True(result is { Status: HttpStatusCode.OK, Count: RelayTestKit.FileLength, Matches: true }, $"body cut short: {result.Count} bytes matches={result.Matches}");
        Assert.True(cut.Requests == 2 && failures.Count == 1 && cut.Served == 300_000, $"cut node was asked once more, then left: requests={cut.Requests} failures={failures.Count} served={cut.Served}");
    });

    [Fact]
    public Task Failover_SilentBody() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var good = new RelayFakeNode("good", RelayTestKit.FileLength);
        await using var stall = new RelayFakeNode("stall", RelayTestKit.FileLength) { Mode = RelayFakeNodeMode.StallBody, Limit = 100_000 };
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var watch = Stopwatch.StartNew();
        var result = await RelayTestKit.GetAsync(client, relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(stall), RelayTestKit.Upstream(good))));
        Assert.True(result is { Count: RelayTestKit.FileLength, Matches: true } && failures.Peek()?.Reason == RelayFailureReason.Timeout, $"connected but silent: {watch.ElapsedMilliseconds} ms reason={failures.Peek()?.Reason}");
        Assert.True(watch.ElapsedMilliseconds is > 700 and < 4000, $"silent node is left after the read timeout: {watch.ElapsedMilliseconds} ms");
        output.WriteLine($"silent body failover took {watch.ElapsedMilliseconds} ms");
    });

    [Fact]
    public Task Failover_NoAnswer() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var good = new RelayFakeNode("good", RelayTestKit.FileLength);
        await using var mute = new RelayFakeNode("mute", RelayTestKit.FileLength) { Mode = RelayFakeNodeMode.StallHead };
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var watch = Stopwatch.StartNew();
        var result = await RelayTestKit.GetAsync(client, relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(mute), RelayTestKit.Upstream(good))));
        Assert.True(result is { Count: RelayTestKit.FileLength, Matches: true } && failures.Peek()?.Reason == RelayFailureReason.Timeout && watch.ElapsedMilliseconds < 4000, $"no answer: {watch.ElapsedMilliseconds} ms reason={failures.Peek()?.Reason}");
        output.WriteLine($"mute head failover took {watch.ElapsedMilliseconds} ms");
    });

    [Fact]
    public Task Failover_SlowPlayerIsNoStall() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var good = new RelayFakeNode("good", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        using var response = await client.GetAsync(relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(good), RelayTestKit.Upstream(good))), HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync();
        var first = await RelayTestKit.ReadAsync(body, 0, 100_000);
        await Task.Delay(2500);
        var rest = await RelayTestKit.ReadAsync(body, 100_000);
        Assert.True(first.Matches && rest.Matches && first.Count + rest.Count == RelayTestKit.FileLength && failures.IsEmpty, $"a slow player is no stall: failures={failures.Count}");
    });

    [Fact]
    public Task Failover_EveryNodeDead() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Dead("d1"), RelayTestKit.Dead("d2"), RelayTestKit.Dead("d3")));
        using var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == HttpStatusCode.BadGateway && failures.Count == 3, $"every node dead: status={(int)response.StatusCode} failures={failures.Count}");
        using var single = await client.GetAsync(relay.Register("v2", RelayTestKit.Registration(RelayTestKit.Dead("d4"))));
        Assert.True(single.StatusCode == HttpStatusCode.BadGateway && relay.GetStatistics("v2")?.Failovers == RelayDefaults.MinimumAttempts,
            $"a single dead node is asked twice: failovers={relay.GetStatistics("v2")?.Failovers}");
    });

    [Fact]
    public Task Failover_GivesUpInTheMiddle() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var cut = new RelayFakeNode("cut", RelayTestKit.FileLength) { Mode = RelayFakeNodeMode.CutOnce, Limit = 200_000 };
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var result = await RelayTestKit.GetAsync(client, relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(cut), RelayTestKit.Dead("d1"))));
        Assert.True(result is { Status: HttpStatusCode.OK, Count: 200_000, Matches: true }, $"gives up in the middle: {result.Count} bytes");
        Assert.True(await RelayTestKit.WaitAsync(() => relay.GetStatistics("v1")?.ActiveRequests == 0 && cut.Open == 0), "nothing left open");
    });
}

/// <summary>
/// UpdateUrlsAsync: replacing the addresses of a stream while responses are under way.
/// </summary>
public sealed class MediaRelayUpdateTests
{
    [Fact]
    public Task Update_RefusalsKeepOldTable() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var old = new RelayFakeNode("old", RelayTestKit.FileLength);
        await using var fresh = new RelayFakeNode("fresh", RelayTestKit.FileLength);
        await using var other = new RelayFakeNode("other", RelayTestKit.FileLength - 1);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(old)));
        Assert.Equal(RelayUpdateResult.UnknownKey, await relay.UpdateUrlsAsync("nope", [RelayTestKit.Upstream(fresh)]));

        // Learn the length so probes have something to compare with.
        var first = await RelayTestKit.GetAsync(client, url, 0, 9);
        Assert.Equal(10, first.Count);

        Assert.Equal(RelayUpdateResult.LengthMismatch, await relay.UpdateUrlsAsync("v1", [RelayTestKit.Upstream(other), RelayTestKit.Upstream(fresh)]));
        Assert.Equal(RelayUpdateResult.Unreachable, await relay.UpdateUrlsAsync("v1", [RelayTestKit.Dead("d1"), RelayTestKit.Dead("d2")]));
        Assert.True(
            relay.GetStatistics("v1")?.Current.Label == "old" && relay.SwitchNode("v1", old.Url) && !relay.SwitchNode("v1", fresh.Url),
            "the old addresses stay after a refusal");
    });

    [Fact]
    public Task Update_InFlightResponseContinuesFromNewAddress() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var old = new RelayFakeNode("old", RelayTestKit.FileLength) { Throttle = 500_000 };
        await using var fresh = new RelayFakeNode("fresh", RelayTestKit.FileLength);
        await using var spare = new RelayFakeNode("spare", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(old)));

        using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        await using var body = await response.Content.ReadAsStreamAsync();
        var first = await RelayTestKit.ReadAsync(body, 0, 150_000);

        old.Mode = RelayFakeNodeMode.Forbidden;
        Assert.Equal(RelayUpdateResult.Updated, await relay.UpdateUrlsAsync("v1", [RelayTestKit.Upstream(fresh), RelayTestKit.Upstream(spare)]));
        var rest = await RelayTestKit.ReadAsync(body, 150_000);
        Assert.True(first.Matches && rest.Matches && first.Count + rest.Count == RelayTestKit.FileLength && fresh.Served > RelayTestKit.FileLength / 2,
            $"the response goes on from the new address: fresh={fresh.Served}");
        Assert.True(!relay.SwitchNode("v1", old.Url) && relay.SwitchNode("v1", spare.Url) && relay.GetStatistics("v1")?.Current.Label == "spare",
            "the old address is gone");
        Assert.True(failures.IsEmpty, $"no failure was reported: failures={failures.Count}");
    });

    [Fact]
    public Task Update_SkipsDeadAddress() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var fresh = new RelayFakeNode("fresh", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(fresh)));
        var first = await RelayTestKit.GetAsync(client, url, 0, 9);
        Assert.Equal(10, first.Count);

        Assert.Equal(RelayUpdateResult.Updated, await relay.UpdateUrlsAsync("v1", [RelayTestKit.Dead("d3"), RelayTestKit.Upstream(fresh)]));
        var failure = failures.Peek();
        Assert.True(relay.GetStatistics("v1")?.Current.Label == "fresh" && failure is not null && failure.Failed.Label == "d3" && failure.Current.Label == "fresh",
            $"skipped address is reported: failed={failure?.Failed.Label} current={failure?.Current.Label}");
    });

    [Fact]
    public Task Update_HeadersReplaced() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var fresh = new RelayFakeNode("fresh", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(fresh)));
        var first = await RelayTestKit.GetAsync(client, url, 0, 9);
        Assert.Equal(10, first.Count);

        while (fresh.Heads.TryDequeue(out _))
        {
        }

        Assert.Equal(RelayUpdateResult.Updated, await relay.UpdateUrlsAsync("v1", [RelayTestKit.Upstream(fresh)], 0, new Dictionary<string, string> { ["Cookie"] = "SESSDATA=renewed" }));
        await RelayTestKit.GetAsync(client, url, 0, 9);
        Assert.False(fresh.Heads.IsEmpty, "headers replaced: probe and request reached the node");
        Assert.True(
            fresh.Heads.All(head => head.Contains("Cookie: SESSDATA=renewed\r\n", StringComparison.Ordinal) && !head.Contains("upstream-secret", StringComparison.Ordinal)),
            "headers replaced: every upstream request carries the new cookie");
    });

    [Fact]
    public Task Update_UnknownLengthAndCancellation() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var other = new RelayFakeNode("other", RelayTestKit.FileLength - 1);
        await using var good = new RelayFakeNode("good", RelayTestKit.FileLength);
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);

        // Before the length is known there is nothing to compare with.
        relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Dead("d4")));
        Assert.Equal(RelayUpdateResult.Updated, await relay.UpdateUrlsAsync("v1", [RelayTestKit.Upstream(other)]));

        // Cancellation propagates and leaves the table alone.
        var url = relay.Register("v2", RelayTestKit.Registration(RelayTestKit.Upstream(good)));
        var warmup = await RelayTestKit.GetAsync(client, url, 0, 9);
        Assert.Equal(10, warmup.Count);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => relay.UpdateUrlsAsync("v2", [RelayTestKit.Upstream(other)], cancellationToken: cancelled.Token));
        Assert.Equal("good", relay.GetStatistics("v2")?.Current.Label);
    });
}

/// <summary>
/// Player disconnects, unregistration and disposal: every connection of the relay is let go.
/// </summary>
public sealed class MediaRelayLifetimeTests(ITestOutputHelper output)
{
    [Fact]
    public Task Lifetime_PlayerDisconnectFreesNode() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength) { Throttle = 300_000 };
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node), RelayTestKit.Upstream(node)));

        // The player closes its connection, as it does on every seek.
        using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            await using var body = await response.Content.ReadAsStreamAsync();
            await RelayTestKit.ReadAsync(body, 0, 50_000);
        }

        Assert.True(await RelayTestKit.WaitAsync(() => node.Open == 0 && relay.GetStatistics("v1")?.ActiveRequests == 0), $"a closed player connection frees the node: open={node.Open}");
        Assert.Equal(0, failures.Count);
    });

    [Fact]
    public Task Lifetime_UnregisterEndsInFlightResponse() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength) { Throttle = 300_000 };
        await using var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var url = relay.Register("v1", RelayTestKit.Registration(RelayTestKit.Upstream(node), RelayTestKit.Upstream(node)));

        using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            await using var body = await response.Content.ReadAsStreamAsync();
            await RelayTestKit.ReadAsync(body, 0, 50_000);
            var watch = Stopwatch.StartNew();
            Assert.True(relay.Unregister("v1"), "unregister");
            Assert.False(relay.Unregister("v1"), "unregistering twice");
            var rest = await RelayTestKit.ReadAsync(body, 50_000);
            Assert.True(rest.Count < RelayTestKit.FileLength - 50_000 && watch.ElapsedMilliseconds < 3000, $"unregister ends the response: {rest.Count} more bytes in {watch.ElapsedMilliseconds} ms");
        }

        using var gone = await client.GetAsync(url);
        Assert.True(gone.StatusCode == HttpStatusCode.NotFound && relay.GetStatistics("v1") is null && !relay.SwitchNode("v1", node.Url), "unregistered key");
        Assert.True(await RelayTestKit.WaitAsync(() => node.Open == 0), $"the node was let go: open={node.Open}");
    });

    [Fact]
    public Task Lifetime_DisposeEndsEverything() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        await using var node = new RelayFakeNode("a", RelayTestKit.FileLength) { Throttle = 300_000 };
        var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions);
        var failures = new RelayTestKit.FailureCollector();
        failures.Attach(relay);
        var second = relay.Register("v2", RelayTestKit.Registration(RelayTestKit.Upstream(node)));
        using var pending = await client.GetAsync(second, HttpCompletionOption.ResponseHeadersRead);
        await using var pendingBody = await pending.Content.ReadAsStreamAsync();
        await RelayTestKit.ReadAsync(pendingBody, 0, 50_000);
        using var idle = new TcpClient();
        await idle.ConnectAsync(IPAddress.Loopback, relay.Port);
        var port = relay.Port;
        var dispose = Stopwatch.StartNew();
        await relay.DisposeAsync();
        await relay.DisposeAsync();
        Assert.True(dispose.ElapsedMilliseconds < 3000, $"dispose ends everything quickly: {dispose.ElapsedMilliseconds} ms");
        output.WriteLine($"dispose took {dispose.ElapsedMilliseconds} ms");
        var tail = await RelayTestKit.ReadAsync(pendingBody, 50_000);
        Assert.True(tail.Count < RelayTestKit.FileLength - 50_000, $"dispose ends the response: {tail.Count} more bytes");
        Assert.True(await RelayTestKit.WaitAsync(() => node.Open == 0), $"dispose frees the node: open={node.Open}");
        var refused = false;
        try
        {
            using var late = new TcpClient();
            await late.ConnectAsync(IPAddress.Loopback, port);
        }
        catch (SocketException)
        {
            refused = true;
        }

        Assert.True(refused, "the port is closed");
        Assert.Equal(0, failures.Count);
        Assert.Throws<ObjectDisposedException>(() => relay.Register("v3", RelayTestKit.Registration(RelayTestKit.Upstream(node))));
    });
}

/// <summary>
/// Concurrent ranged reads while the node keeps switching: the concurrent correctness probe.
/// </summary>
public sealed class MediaRelayStressTests(ITestOutputHelper output)
{
    [Fact]
    public Task Stress_RandomRangesUnderConstantSwitching() => RelayTestKit.Timed(async () =>
    {
        using var client = RelayTestKit.CreateClient();
        var nodes = new[] { new RelayFakeNode("n0", RelayTestKit.FileLength), new RelayFakeNode("n1", RelayTestKit.FileLength), new RelayFakeNode("n2", RelayTestKit.FileLength) };
        await using (var relay = LoopbackMediaRelay.Start(RelayTestKit.FastOptions))
        {
            var url = relay.Register("v1", RelayTestKit.Registration([.. nodes.Select(RelayTestKit.Upstream)]));
            using var stop = new CancellationTokenSource();
            var switcher = Task.Run(async () =>
            {
                var random = new Random(7);
                while (!stop.IsCancellationRequested)
                {
                    relay.SwitchNode("v1", nodes[random.Next(nodes.Length)].Url);
                    await Task.Delay(random.Next(1, 8));
                }
            });
            var seed = new Random(11);
            var jobs = Enumerable.Range(0, 24).Select(i =>
            {
                var from = seed.NextInt64(0, RelayTestKit.FileLength - 1);
                var abandon = i % 4 == 3;
                return Task.Run(async () =>
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.Range = new RangeHeaderValue(from, null);
                    using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                    await using var body = await response.Content.ReadAsStreamAsync();
                    var result = await RelayTestKit.ReadAsync(body, from, abandon ? 20_000 : null, 7001);
                    return result.Matches && (abandon || result.Count == RelayTestKit.FileLength - from);
                });
            }).ToArray();
            var results = await Task.WhenAll(jobs);
            await stop.CancelAsync();
            await switcher;
            var stats = relay.GetStatistics("v1");
            output.WriteLine($"stress: handovers={stats?.Handovers} failovers={stats?.Failovers}");
            Assert.True(results.All(ok => ok), $"24 ranged responses under constant switching: failures={results.Count(ok => !ok)}");
            var idle = await RelayTestKit.WaitAsync(() => relay.GetStatistics("v1")?.ActiveRequests == 0 && nodes.All(node => node.Open == 0));
            Assert.True(idle, $"nothing is left active: active={relay.GetStatistics("v1")?.ActiveRequests} open={string.Join('/', nodes.Select(node => node.Open))}");
        }

        Assert.True(await RelayTestKit.WaitAsync(() => nodes.All(node => node.Open == 0)), "nodes are free after dispose");
        foreach (var node in nodes)
        {
            await node.DisposeAsync();
        }
    }, 90);
}

/// <summary>
/// The parts of the relay that need no socket: ranges, the token, the address table, request heads.
/// </summary>
public sealed class MediaRelayUnitTests
{
    [Fact]
    public void ByteRange_Parse()
    {
        Assert.Null(RelayByteRange.Parse(null));
        Assert.Null(RelayByteRange.Parse("  "));
        Assert.Equal(new RelayRangeRequest(100, null, false), RelayByteRange.Parse("bytes=100-"));
        Assert.Equal(new RelayRangeRequest(100, 199, false), RelayByteRange.Parse("bytes=100-199"));
        Assert.Equal(new RelayRangeRequest(0, 0, false), RelayByteRange.Parse(" Bytes= 0 - 0 "));
        Assert.Equal(new RelayRangeRequest(500, null, true), RelayByteRange.Parse("bytes=-500"));
        Assert.Null(RelayByteRange.Parse("bytes=0-1,5-6"));
        Assert.Null(RelayByteRange.Parse("items=0-1"));
        Assert.Null(RelayByteRange.Parse("bytes=9-3"));
        Assert.Null(RelayByteRange.Parse("bytes=-5-9"));
        Assert.Null(RelayByteRange.Parse("bytes=a-b"));
        Assert.Null(RelayByteRange.Parse("bytes=99999999999999999999-"));
        Assert.Equal(new RelayRangeRequest(long.MaxValue, null, false), RelayByteRange.Parse("bytes=9223372036854775807-"));
    }

    [Fact]
    public void ByteRange_Resolve()
    {
        Assert.Equal(new RelayResolvedRange(RelayRangeKind.Full, 0, 999), RelayByteRange.Resolve(null, 1000));
        Assert.Equal(1000L, RelayByteRange.Resolve(null, 1000).Length);
        Assert.Equal(0L, RelayByteRange.Resolve(null, 0).Length);
        Assert.Equal(new RelayResolvedRange(RelayRangeKind.Partial, 100, 999), RelayByteRange.Resolve(new(100, null, false), 1000));
        Assert.Equal(new RelayResolvedRange(RelayRangeKind.Partial, 100, 199), RelayByteRange.Resolve(new(100, 199, false), 1000));
        Assert.Equal(new RelayResolvedRange(RelayRangeKind.Partial, 900, 999), RelayByteRange.Resolve(new(900, 5000, false), 1000));
        Assert.Equal(new RelayResolvedRange(RelayRangeKind.Partial, 999, 999), RelayByteRange.Resolve(new(999, null, false), 1000));
        Assert.Equal(RelayRangeKind.Unsatisfiable, RelayByteRange.Resolve(new(1000, null, false), 1000).Kind);
        Assert.Equal(0L, RelayByteRange.Resolve(new(1000, null, false), 1000).Length);
        Assert.Equal(new RelayResolvedRange(RelayRangeKind.Partial, 500, 999), RelayByteRange.Resolve(new(500, null, true), 1000));
        Assert.Equal(new RelayResolvedRange(RelayRangeKind.Partial, 0, 999), RelayByteRange.Resolve(new(5000, null, true), 1000));
        Assert.Equal(RelayRangeKind.Unsatisfiable, RelayByteRange.Resolve(new(0, null, true), 1000).Kind);
        Assert.Equal(RelayRangeKind.Unsatisfiable, RelayByteRange.Resolve(new(0, null, false), 0).Kind);
        Assert.Equal("bytes 100-199/1000", RelayByteRange.FormatContentRange(100, 199, 1000));
        Assert.Equal("bytes */1000", RelayByteRange.FormatUnsatisfied(1000));
    }

    [Fact]
    public void AccessToken_Validation()
    {
        var token = RelayAccessToken.Create();
        var other = RelayAccessToken.Create();
        Assert.Equal(2 * RelayDefaults.TokenBytes, token.Value.Length);
        Assert.NotEqual(token.Value, other.Value);
        Assert.DoesNotContain(token.Value, token.ToString(), StringComparison.Ordinal);
        var path = token.BuildPath("v1");
        Assert.True(token.TryGetKey(path, out var key) && key == "v1", "path accepted");
        Assert.True(token.TryGetKey(path + "?x=1", out key) && key == "v1", "query ignored");
        Assert.False(other.TryGetKey(path, out _), "other token rejected");
        Assert.False(token.TryGetKey("/" + token.Value[..^1] + "/v1", out _), "prefix rejected");
        Assert.False(token.TryGetKey("/" + token.Value + "0/v1", out _), "longer rejected");
        var upper = token.Value.ToUpperInvariant();
        Assert.True(string.Equals(upper, token.Value, StringComparison.Ordinal) || !token.TryGetKey("/" + upper + "/v1", out _), "upper case rejected");
        Assert.False(token.TryGetKey("/" + token.Value, out _), "missing key rejected");
        Assert.False(token.TryGetKey("/" + token.Value + "/", out _), "empty key rejected");
        Assert.False(token.TryGetKey(path + "/x", out _), "nested path rejected");
        Assert.False(token.TryGetKey("/" + token.Value + "/..", out _), "traversal rejected");
        Assert.False(token.TryGetKey("http://127.0.0.1" + path, out _), "absolute form rejected");
        Assert.False(token.TryGetKey(string.Empty, out _), "empty rejected");
        Assert.False(token.TryGetKey(null, out _), "null rejected");
        Assert.False(token.TryGetKey("/", out _), "slash rejected");
        Assert.False(token.TryGetKey("/" + new string('é', token.Value.Length) + "/v1", out _), "non-ascii rejected");
        Assert.True(RelayAccessToken.IsValidKey("a-B_9"), "valid key");
        Assert.False(RelayAccessToken.IsValidKey("a/b"), "slash in key");
        Assert.False(RelayAccessToken.IsValidKey(string.Empty), "empty key invalid");
        Assert.False(RelayAccessToken.IsValidKey(new string('a', 65)), "long key invalid");
        Assert.False(RelayAccessToken.IsValidKey("a b"), "space in key");
        Assert.Throws<ArgumentException>(() => token.BuildPath("a/b"));
    }

    [Fact]
    public void UpstreamTable_RotationAndValidation()
    {
        var a = new RelayUpstream("https://a.example/f?sign=1", "kind-a");
        var b = new RelayUpstream("https://b.example/f?sign=2", "kind-b");
        var c = new RelayUpstream("http://c.example/f?sign=3", "kind-c");
        Assert.Equal("kind-a", a.ToString());
        Assert.True(RelayUpstream.IsSupported(a.Url), "https supported");
        Assert.False(RelayUpstream.IsSupported("ftp://a/f"), "ftp refused");
        Assert.False(RelayUpstream.IsSupported("/f"), "relative refused");
        Assert.False(RelayUpstream.IsSupported(null), "null refused");
        var message = string.Empty;
        try
        {
            _ = new RelayUpstream("memory://secret-token", "x");
        }
        catch (ArgumentException ex)
        {
            message = ex.Message;
        }

        Assert.True(message.Length > 0 && !message.Contains("secret-token", StringComparison.Ordinal), "rejected address is not in the message");

        var table = new RelayUpstreamTable([a, b, c]);
        Assert.Equal(a, table.Current.Upstream);
        Assert.Equal(2, table.IndexOf(c.Url));
        Assert.Equal(-1, table.IndexOf("https://d.example/f"));
        var version = table.Version;
        Assert.True(table.Select(0) && table.Version == version, "select same keeps version");
        Assert.True(table.Select(2) && table.Version != version && table.Current.Upstream == c, "select other changes version");
        Assert.False(table.Select(3), "select out of range");
        Assert.False(table.Select(-1), "select negative");
        Assert.Equal(c, table.Current.Upstream);

        var seen = table.Current;
        Assert.True(table.TryRotate(seen.Version, out var next) && next.Upstream == a && next.Index == 0, "rotate wraps");
        Assert.True(!table.TryRotate(seen.Version, out var now) && now.Upstream == a && table.Current.Upstream == a, "stale rotate does nothing");
        Assert.True(table.TryRotate(table.Version, out next) && next.Upstream == b, "rotate in order");
        Assert.True(table.TryRotate(table.Version, out next) && next.Upstream == c, "rotate in order again");

        var single = new RelayUpstreamTable([a]);
        var before = single.Version;
        Assert.True(single.TryRotate(before, out next) && next.Upstream == a && single.Version != before, "single address rotates onto itself");

        version = table.Version;
        table.Replace([b, a], 1);
        Assert.True(table.Count == 2 && table.Current.Upstream == a && table.Version != version && table.IndexOf(c.Url) == -1, "replace");
        var rejected = 0;
        foreach (var action in new Action[]
        {
            () => _ = new RelayUpstreamTable([]),
            () => _ = new RelayUpstreamTable([a], 1),
            () => table.Replace([], 0),
            () => table.Replace([a, b], 2),
        })
        {
            try
            {
                action();
            }
            catch (ArgumentException)
            {
                rejected++;
            }
        }

        Assert.Equal(4, rejected);
        Assert.True(table.Count == 2 && table.Current.Upstream == a, "failed replace keeps the table");
    }

    [Fact]
    public void RequestHead_Parsing()
    {
        var bytes = Encoding.ASCII.GetBytes("GET /t/k HTTP/1.1\r\nHost: 127.0.0.1\r\nrange:  bytes=5-\r\nCookie: x\r\n\r\nrest");
        var end = RelayRequestHead.FindEnd(bytes);
        Assert.Equal(bytes.Length - 4, end);
        Assert.Equal(-1, RelayRequestHead.FindEnd(bytes.AsSpan(0, 20)));
        Assert.True(RelayRequestHead.TryParse(bytes.AsSpan(0, end), out var head) && head is { Method: "GET", Target: "/t/k", Range: "bytes=5-" }, "parsed");
        Assert.True(RelayRequestHead.TryParse("HEAD /a HTTP/1.0\r\n\r\n"u8, out head) && head is { Method: "HEAD", Range: null }, "no range");
        Assert.False(RelayRequestHead.TryParse("hello\r\n\r\n"u8, out _), "not http");
        Assert.False(RelayRequestHead.TryParse("GET /a SPDY/3\r\n\r\n"u8, out _), "not http/1.x");
        Assert.False(RelayRequestHead.TryParse("GET  HTTP/1.1\r\n\r\n"u8, out _), "empty target");
    }
}
