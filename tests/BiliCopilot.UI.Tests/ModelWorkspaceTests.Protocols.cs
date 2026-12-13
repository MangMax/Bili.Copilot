// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Services.AI;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BiliCopilot.UI.Tests;

public sealed partial class ModelWorkspaceTests
{
    [Theory]
    [InlineData(ModelProtocol.OpenAI, ChatFormat.OpenAI, "https://api.openai.com/v1/")]
    [InlineData(ModelProtocol.OpenRouter, ChatFormat.OpenAI, "https://openrouter.ai/api/v1/")]
    [InlineData(ModelProtocol.Ollama, ChatFormat.OpenAI, "http://localhost:11434/v1/")]
    [InlineData(ModelProtocol.Magpie, ChatFormat.OpenAI, "http://127.0.0.1:3425/v1/")]
    [InlineData(ModelProtocol.AzureOpenAI, ChatFormat.OpenAI, "https://resource.invalid/openai/v1/")]
    [InlineData(ModelProtocol.Anthropic, ChatFormat.Anthropic, "https://api.anthropic.com/v1/")]
    [InlineData(ModelProtocol.Gemini, ChatFormat.Gemini, "https://generativelanguage.googleapis.com/v1beta/")]
    public void PresetUsesItsDeclaredWireFormat(ModelProtocol protocol, ChatFormat format, string expectedRoot)
    {
        var root = protocol == ModelProtocol.AzureOpenAI ? "https://resource.invalid" : ModelEndpoints.Default(protocol);
        var connection = new ModelConnection(Guid.NewGuid(), "demo", protocol, root, true, null, [], []);
        Assert.Equal(new ChatEndpoint(format, new Uri(expectedRoot), "demo"), ModelEndpoints.ForChat(connection, "demo"));
    }

    [Theory]
    [InlineData(ModelProtocol.Anthropic, false)]
    [InlineData(ModelProtocol.Anthropic, true)]
    [InlineData(ModelProtocol.Gemini, false)]
    [InlineData(ModelProtocol.Gemini, true)]
    public async Task NativeFormatUsedForApprovedConversation(ModelProtocol protocol, bool stream)
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, false, protocol);
        var chunks = new List<string>();
        var agent = new VideoTaskAgent(() => new Handler(async (request, token) =>
        {
            var body = await VerifyRequestAsync(request, protocol, stream, token);
            Assert.Null(body["tools"]);
            if (protocol == ModelProtocol.Anthropic)
            {
                Assert.Equal("question", (string?)body["messages"]![0]!["content"]);
            }
            else
            {
                Assert.Equal("question", (string?)body["contents"]![0]!["parts"]![0]!["text"]);
            }

            return stream ? EventStream(protocol) : NativeAnswer(protocol, "answer");
        }));

        var client = new WorkspaceChatClient(workspace, agent, () => stream);
        var answer = await client.CompleteAsync(await client.ReadAsync(route), "question", stream ? chunks.Add : null);
        Assert.Equal("answer", answer);
        Assert.Equal(stream ? new[] { "ans", "wer" } : [], chunks);
    }

    [Theory]
    [InlineData(ModelProtocol.Anthropic, false)]
    [InlineData(ModelProtocol.Gemini, false)]
    [InlineData(ModelProtocol.Anthropic, true)]
    [InlineData(ModelProtocol.Gemini, true)]
    public async Task NativeSummaryOrAgentChaptersUseOnlyApprovedCues(ModelProtocol protocol, bool tools)
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, tools, protocol);
        var calls = 0;
        var agent = new VideoTaskAgent(() => new Handler(async (request, token) =>
        {
            calls++;
            var body = await VerifyRequestAsync(request, protocol, false, token);
            Assert.NotNull(body[protocol == ModelProtocol.Gemini ? "systemInstruction" : "system"]);
            Assert.Equal(tools, body["tools"] is not null);
            if (tools && calls == 1)
            {
                Assert.DoesNotContain("sample-cue", body.ToJsonString());
                if (protocol == ModelProtocol.Anthropic)
                {
                    Assert.Equal("read_cues", (string?)body["tools"]![0]!["name"]);
                    Assert.Equal("object", (string?)body["tools"]![0]!["input_schema"]!["type"]);
                    return Json("""{"stop_reason":"tool_use","content":[{"type":"tool_use","id":"call42","name":"read_cues","input":{}}]}""");
                }

                Assert.Equal("read_cues", (string?)body["tools"]![0]!["functionDeclarations"]![0]!["name"]);
                return Json("""{"candidates":[{"content":{"role":"model","parts":[{"functionCall":{"id":"call42","name":"read_cues","args":{}},"thoughtSignature":"QUJD"}]},"finishReason":"STOP"}]}""");
            }

            Assert.Contains("sample-cue", body.ToJsonString());
            if (tools && protocol == ModelProtocol.Gemini)
            {
                Assert.Equal("QUJD", (string?)body["contents"]![1]!["parts"]![0]!["thoughtSignature"]);
                var result = body["contents"]![2]!["parts"]![0]!["functionResponse"]!;
                Assert.Equal("call42", (string?)result["id"]);
                Assert.Contains("sample-cue", (string?)result["response"]!["result"]);
            }
            else if (tools)
            {
                Assert.Equal("assistant", (string?)body["messages"]![1]!["role"]);
                var result = body["messages"]![2]!["content"]![0]!;
                Assert.Equal("tool_result", (string?)result["type"]);
                Assert.Equal("call42", (string?)result["tool_use_id"]);
                Assert.Contains("sample-cue", (string?)result["content"]);
            }

            return NativeAnswer(protocol, """{"summary":"summary","chapters":[{"cue":0,"title":"Intro"},{"cue":1,"title":"Next"}]}""");
        }));

        var service = new VideoTaskService(workspace, new Subtitles(false), agent);
        var result = await service.RunAsync(route, Input, tools, default);
        Assert.Equal(tools ? 2 : 1, calls);
        Assert.Equal(65, result.Chapters[1].Seconds);
        if (!tools)
        {
            Assert.Equal("summary", result.Summary);
        }
    }

    [Theory]
    [InlineData(ModelProtocol.Anthropic)]
    [InlineData(ModelProtocol.Gemini)]
    public async Task NativeFailureNeverRetriesAnotherFormatOrLeaksProviderErrors(ModelProtocol protocol)
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, false, protocol);
        var calls = new List<Uri>();
        var client = new WorkspaceChatClient(workspace, new VideoTaskAgent(() => new Handler((request, _) =>
        {
            calls.Add(request.RequestUri!);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent(Secret) });
        })), () => false);
        var snapshot = await client.ReadAsync(route);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => client.CompleteAsync(snapshot, "question", null));
        Assert.DoesNotContain(Secret, failure.ToString());
        Assert.DoesNotContain("chat/completions", Assert.Single(calls).AbsolutePath);
    }

    [Theory]
    [InlineData(ModelProtocol.Anthropic, """{"stop_reason":"tool_use","content":[{"type":"tool_use","id":"id1","name":"other","input":{}}]}""")]
    [InlineData(ModelProtocol.Anthropic, """{"stop_reason":"tool_use","content":[{"type":"tool_use","id":"id1","name":"read_cues","input":{"video":"other"}}]}""")]
    [InlineData(ModelProtocol.Gemini, """{"candidates":[{"content":{"parts":[{"functionCall":{"name":"other","args":{}}}]}}]}""")]
    [InlineData(ModelProtocol.Gemini, """{"candidates":[{"content":{"parts":[{"functionCall":{"name":"read_cues","args":{"video":"other"}}}]}}]}""")]
    public async Task UnapprovedFunctionOrArgumentsNeverReceiveTranscript(ModelProtocol protocol, string response)
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, true, protocol);
        var bodies = new List<string>();
        var agent = new VideoTaskAgent(() => new Handler(async (request, token) =>
        {
            bodies.Add(await request.Content!.ReadAsStringAsync(token));
            return Json(response);
        }));
        var service = new VideoTaskService(workspace, new Subtitles(false), agent);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(route, Input, false, default));
        Assert.DoesNotContain("sample-cue", Assert.Single(bodies));
    }

    [Theory]
    [InlineData(ChatFormat.Anthropic, """{"type":"content_block_delta","delta":{"type":"text_delta","text":"partial"}}""")]
    [InlineData(ChatFormat.Gemini, """{"candidates":[{"content":{"parts":[{"text":"partial"}]}}]}""")]
    public async Task InterruptedNativeStreamDoesNotReturnPartialSuccess(ChatFormat format, string data)
    {
        var agent = new VideoTaskAgent(() => new Handler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"data: {data}\n\n", Encoding.UTF8, "text/event-stream"),
        })));
        var chunks = new List<string>();
        var target = new ChatEndpoint(format, new Uri("https://unit.invalid/gw/"), "demo");
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.ChatAsync(target, "", "test", chunks.Add, () => true, default));
        Assert.Equal("partial", Assert.Single(chunks));
    }

    [Theory]
    [InlineData("gateway/demo", "gateway%2Fdemo")]
    [InlineData("models/provider/group/demo", "provider%2Fgroup%2Fdemo")]
    public async Task GeminiEscapesGatewayModelNamesAsOneValue(string modelId, string encoded)
    {
        var agent = new VideoTaskAgent(() => new Handler((request, _) =>
        {
            Assert.Equal($"https://unit.invalid/proxy/v1beta/models/{encoded}:generateContent", request.RequestUri!.AbsoluteUri);
            return Task.FromResult(NativeAnswer(ModelProtocol.Gemini, "ok"));
        }));

        var target = new ChatEndpoint(ChatFormat.Gemini, new Uri("https://unit.invalid/proxy/v1beta/"), modelId);
        Assert.Equal("ok", await agent.ChatAsync(target, "", "test", null, () => true, default));
    }

    [Theory]
    [InlineData("models/..")]
    [InlineData("provider/../model")]
    [InlineData("provider/./model")]
    [InlineData("provider//model")]
    [InlineData("provider/")]
    [InlineData("/provider/model")]
    [InlineData("../outside")]
    [InlineData("model?key=x")]
    [InlineData("x%2f..%2fother")]
    public async Task GeminiModelCannotChangeTheSelectedEndpoint(string modelId)
    {
        var agent = new VideoTaskAgent(() => throw new InvalidDataException("Unexpected transport creation"));
        var target = new ChatEndpoint(ChatFormat.Gemini, new Uri("https://unit.invalid/v1beta/"), modelId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => agent.ChatAsync(target, Secret, "test", null, () => true, default));
    }

    private static async Task<JsonNode> VerifyRequestAsync(HttpRequestMessage request, ModelProtocol protocol, bool stream, CancellationToken token)
    {
        var body = await request.Content!.ReadAsStringAsync(token);
        Assert.DoesNotContain(Secret, body);
        var json = JsonNode.Parse(body)!;
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Null(request.Headers.Authorization);
        if (protocol == ModelProtocol.Anthropic)
        {
            Assert.Equal("https://unit.invalid/v1/messages", request.RequestUri!.AbsoluteUri);
            Assert.Equal(Secret, Assert.Single(request.Headers.GetValues("x-api-key")));
            Assert.Equal("2023-06-01", Assert.Single(request.Headers.GetValues("anthropic-version")));
            Assert.False(request.Headers.Contains("x-goog-api-key"));
            Assert.Equal("fake-text", (string?)json["model"]);
            Assert.Equal(stream, (bool)json["stream"]!);
            Assert.True((int)json["max_tokens"]! > 0);
        }
        else
        {
            var method = stream ? "streamGenerateContent?alt=sse" : "generateContent";
            Assert.Equal("https://unit.invalid/v1beta/models/fake-text:" + method, request.RequestUri!.AbsoluteUri);
            Assert.Equal(Secret, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            Assert.False(request.Headers.Contains("x-api-key"));
            Assert.Null(json["messages"]);
        }

        return json;
    }

    private static HttpResponseMessage NativeAnswer(ModelProtocol protocol, string text)
        => protocol == ModelProtocol.Anthropic
            ? Json(JsonSerializer.Serialize(new { stop_reason = "end_turn", content = new[] { new { type = "text", text } } }))
            : Json(JsonSerializer.Serialize(new { candidates = new[] { new { finishReason = "STOP", content = new { parts = new[] { new { text } } } } } }));

    private static HttpResponseMessage EventStream(ModelProtocol protocol)
    {
        var events = protocol == ModelProtocol.Anthropic ? """
            event: content_block_delta
            data: {"type":"content_block_delta","delta":{"type":"thinking_delta","thinking":"hidden"}}

            event: content_block_delta
            data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"ans"}}

            event: content_block_delta
            data: {"type":"content_block_delta","delta":{"type":"text_delta","text":"wer"}}

            event: message_stop
            data: {"type":"message_stop"}
            """ : """
            data: {"candidates":[{"content":{"parts":[{"thought":true,"text":"hidden"},{"text":"ans"}]}}]}

            data: {"candidates":[{"content":{"parts":[{"text":"wer"}]},"finishReason":"STOP"}]}
            """;
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(events + "\n\n", Encoding.UTF8, "text/event-stream") };
    }
}
