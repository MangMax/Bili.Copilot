// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.Extensions.AI;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace BiliCopilot.AI;

/// <summary>Adapter for a single approved prompt, optionally followed by the agent's read-only tool result.</summary>
internal abstract class NativeChatClient(HttpClient http, string modelId) : IChatClient
{
    protected string ModelId => modelId;

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var turn = Turn.Create(messages, options);
        using var request = CreateRequest(turn, false);
        using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var data = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        var answer = ReadAnswer(Parse(data), turn);
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, [answer]))
        {
            ModelId = modelId,
            FinishReason = answer is FunctionCallContent ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
        ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var turn = Turn.Create(messages, options);
        if (turn.Tool is not null)
        {
            throw new InvalidOperationException("流式问答不允许调用工具。");
        }

        using var request = CreateRequest(turn, true);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var remaining = http.MaxResponseContentBufferSize;
        var events = SseParser.Create(stream, (name, data) =>
        {
            remaining -= data.Length;
            return remaining < 0 || name == "error" ? throw InvalidReply() : Parse(data);
        });
        await foreach (var item in events.EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (text, complete) = ReadEvent(item.Data);
            if (!string.IsNullOrEmpty(text))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, text) { ModelId = modelId };
            }

            if (complete)
            {
                yield break;
            }
        }

        // A connection closed without the provider's terminal event is an interrupted answer.
        throw InvalidReply();
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
        => serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
        // VideoTaskAgent owns the per-request HTTP client.
        GC.SuppressFinalize(this);
    }

    protected abstract HttpRequestMessage CreateRequest(Turn turn, bool stream);

    protected abstract AIContent ReadAnswer(JsonObject response, Turn turn);

    protected abstract (string? Text, bool Complete) ReadEvent(JsonObject data);

    protected static HttpRequestMessage Post(JsonObject body, string header, string key)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, (Uri?)null)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        if (key.Length > 0)
        {
            request.Headers.Add(header, key);
        }

        return request;
    }

    protected static InvalidOperationException InvalidReply() => new("模型服务返回了无效或不完整的回复。");

    private static JsonObject Parse(ReadOnlySpan<byte> data)
        => JsonNode.Parse(data) is JsonObject root && root["error"] is null ? root : throw InvalidReply();

    protected sealed record Turn(string Prompt, string? System, int? MaxTokens, AIFunctionDeclaration? Tool,
        FunctionCallContent? Call, string? Result)
    {
        internal static Turn Create(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            var history = messages.ToArray();
            var prompt = history.Single(m => m.Role == ChatRole.User).Text;
            var instructions = string.Join("\n", history.Where(m => m.Role == ChatRole.System).Select(m => m.Text)
                .Prepend(options?.Instructions).Where(s => !string.IsNullOrWhiteSpace(s)));
            var tool = options?.Tools?.OfType<AIFunctionDeclaration>().SingleOrDefault();
            var call = history.SelectMany(m => m.Contents).OfType<FunctionCallContent>().SingleOrDefault();
            var result = history.SelectMany(m => m.Contents).OfType<FunctionResultContent>().SingleOrDefault();
            if (call?.CallId != result?.CallId || result?.Exception is not null)
            {
                throw InvalidReply();
            }

            var value = result?.Result switch
            {
                string s => s,
                JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
                null when result is null => null,
                _ => throw InvalidReply(),
            };
            return new(prompt, instructions.Length > 0 ? instructions : null, options?.MaxOutputTokens, tool, call, value);
        }

        internal FunctionCallContent RequestTool(string? name, string? id, JsonNode? arguments, JsonNode original)
        {
            if (Tool is null || Call is not null || Tool.Name != name || arguments is not JsonObject { Count: 0 }
                || string.IsNullOrWhiteSpace(id))
            {
                throw InvalidReply();
            }

            // Retain the exact model turn, including any opaque provider signature, within this one run.
            return new FunctionCallContent(id, Tool.Name, new Dictionary<string, object?>()) { RawRepresentation = original };
        }
    }
}
