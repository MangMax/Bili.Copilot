// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace BiliCopilot.UI.Tests;

public sealed class AgentConversationTests
{
    private const string Prompt = "这篇文章的重点是什么？";
    private const string First = """
        data: {"id":"a","object":"chat.completion.chunk","created":1740000000,"model":"demo","choices":[{"index":0,"delta":{"role":"assistant","content":"第一段"},"finish_reason":null}]}
        """ + "\n\n";
    private const string Last = """
        data: {"id":"a","object":"chat.completion.chunk","created":1740000000,"model":"demo","choices":[{"index":0,"delta":{"content":" 第二段"},"finish_reason":null}]}

        data: {"id":"a","object":"chat.completion.chunk","created":1740000000,"model":"demo","choices":[{"index":0,"delta":{},"finish_reason":"stop"}]}

        data: [DONE]
        """ + "\n\n";
    private static readonly Uri Endpoint = new("https://unit.invalid/proxy/v1/");

    [Fact]
    public async Task Chat_UsesOnlyTheApprovedEndpointAndPrompt()
    {
        var agent = Create(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://unit.invalid/proxy/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal("Bearer demo-key", request.Headers.Authorization!.ToString());
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            var body = document.RootElement;
            Assert.Equal("demo", body.GetProperty("model").GetString());
            Assert.False(body.TryGetProperty("tools", out _));
            Assert.False(body.TryGetProperty("reasoning_effort", out _));
            Assert.False(body.TryGetProperty("stream", out var stream) && stream.GetBoolean());
            var message = Assert.Single(body.GetProperty("messages").EnumerateArray());
            Assert.Equal("user", message.GetProperty("role").GetString());
            Assert.Equal(Prompt, message.GetProperty("content").GetString());
            return Answer();
        });

        var result = await agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "demo-key", Prompt, null, () => true, default);

        Assert.Equal("回答内容", result);
    }

    [Fact]
    public async Task Streaming_PublishesBeforeEndOfResponse_ReturnsEntireTextAndStripsAnonymousKey()
    {
        var pipe = new Pipe();
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var deltas = new List<string>();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var agent = Create(async (request, token) =>
        {
            Assert.Equal("http://localhost:11434/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Null(request.Headers.Authorization);
            using var document = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.True(document.RootElement.GetProperty("stream").GetBoolean());
            Assert.Equal("xhigh", document.RootElement.GetProperty("reasoning_effort").GetString());
            Assert.False(document.RootElement.TryGetProperty("tools", out _));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(pipe.Reader.AsStream())
                {
                    Headers = { ContentType = new MediaTypeHeaderValue("text/event-stream") },
                },
            };
        });

        var answer = agent.ChatAsync(new(ChatFormat.OpenAI, new Uri("http://localhost:11434/v1/"), "demo") { Effort = "xhigh" }, "", Prompt, delta =>
        {
            deltas.Add(delta);
            received.TrySetResult(delta);
        }, () => true, cancellation.Token);

        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(First), cancellation.Token);
        await Task.WhenAny(received.Task, answer).WaitAsync(cancellation.Token);
        if (answer.IsCompleted)
        {
            await answer;
        }

        Assert.False(answer.IsCompleted);
        Assert.Equal("第一段", await received.Task);
        await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(Last), cancellation.Token);
        await pipe.Writer.CompleteAsync();
        Assert.Equal("第一段 第二段", await answer.WaitAsync(cancellation.Token));
        Assert.Equal(["第一段", " 第二段"], deltas);
    }

    [Theory]
    [InlineData("http://remote.invalid/v1/")]
    [InlineData("https://unit.invalid/v1")]
    [InlineData("https://unit.invalid/v1/?forward=other")]
    [InlineData("https://unit.invalid/v1/#fragment")]
    [InlineData("https://key@unit.invalid/v1/")]
    public async Task InvalidTarget_IsRejectedBeforeSending(string endpoint)
    {
        var agent = new VideoTaskAgent(() => throw new InvalidDataException("Unexpected handler creation."));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => agent.ChatAsync(new(ChatFormat.OpenAI, new Uri(endpoint), "demo"), "demo-key", Prompt, null, () => true, default));
    }

    [Fact]
    public async Task MissingApprovalAndCancellation_PreventNetworkAccess()
    {
        var agent = new VideoTaskAgent(() => throw new InvalidDataException("Unexpected handler creation."));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "", Prompt, null, () => false, default));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "", Prompt, null, () => true, new CancellationToken(true)));
    }

    [Fact]
    public async Task ApprovalRevokedDuringRequest_DiscardsLateResult()
    {
        var approved = true;
        var agent = Create((_, _) =>
        {
            approved = false;
            return Task.FromResult(Answer());
        });

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "", Prompt, null, () => approved, default));
    }

    [Fact]
    public async Task RedirectResponse_DoesNotForwardPromptOrKey()
    {
        var calls = 0;
        var agent = Create((request, _) =>
        {
            calls++;
            Assert.Equal("unit.invalid", request.RequestUri!.Host);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TemporaryRedirect)
            {
                Headers = { Location = new Uri("https://other.invalid/chat/completions") },
            });
        });

        var error = await Assert.ThrowsAnyAsync<System.ClientModel.ClientResultException>(
            () => agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "demo-key", Prompt, null, () => true, default));

        Assert.Equal(307, error.Status);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task Cancellation_ReachesInFlightTransport()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = Create(async (_, token) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Answer();
        });
        using var cancellation = new CancellationTokenSource();
        var answer = agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "", Prompt, null, () => true, cancellation.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Streaming_StopsOnCancellationOrRevocation(bool cancel)
    {
        using var cancellation = new CancellationTokenSource();
        var approved = true;
        var deltas = new List<string>();
        var agent = Create((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(First + Last, Encoding.UTF8, "text/event-stream"),
        }));

        var answer = agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "", Prompt, delta =>
        {
            deltas.Add(delta);
            if (cancel)
            {
                cancellation.Cancel();
            }
            else
            {
                approved = false;
            }
        }, () => approved, cancellation.Token);

        if (cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => answer);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => answer);
        }

        Assert.Equal("第一段", Assert.Single(deltas));
    }

    [Fact]
    public async Task UnexpectedToolCall_IsNeverDispatchedOrSentBack()
    {
        var calls = 0;
        var agent = Create((_, _) =>
        {
            calls++;
            return Task.FromResult(Json("""
                {"id":"a","object":"chat.completion","created":1740000000,"model":"demo","choices":[{"index":0,
                "message":{"role":"assistant","tool_calls":[{"id":"one","type":"function","function":{"name":"read_cues","arguments":"{}"}}]},
                "finish_reason":"tool_calls"}]}
                """));
        });

        var answer = await agent.ChatAsync(new(ChatFormat.OpenAI, Endpoint, "demo"), "", Prompt, null, () => true, default);

        Assert.Empty(answer);
        Assert.Equal(1, calls);
    }

    private static HttpResponseMessage Answer() => Json("""
        {"id":"a","object":"chat.completion","created":1740000000,"model":"demo","choices":[{"index":0,
        "message":{"role":"assistant","content":"回答内容"},"finish_reason":"stop"}]}
        """);

    private static HttpResponseMessage Json(string text)
        => new(HttpStatusCode.OK) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private static VideoTaskAgent Create(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        => new(() => new Handler(send));

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => send(request, cancellationToken);
    }
}
