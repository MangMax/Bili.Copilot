// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.Extensions.AI;
using System.Text.Json.Nodes;

namespace BiliCopilot.AI;

internal sealed class AnthropicChatClient(HttpClient http, string modelId, string key, string? effort) : NativeChatClient(http, modelId)
{
    protected override HttpRequestMessage CreateRequest(Turn turn, bool stream)
    {
        var messages = new JsonArray(Message("user", turn.Prompt));
        var body = new JsonObject
        {
            ["model"] = ModelId,
            ["max_tokens"] = turn.MaxTokens ?? 4096,
            ["stream"] = stream,
            ["messages"] = messages,
        };
        if (effort is not null)
        {
            body["output_config"] = new JsonObject { ["effort"] = effort };
        }

        if (turn.System is not null)
        {
            body["system"] = turn.System;
        }

        if (turn.Tool is { } tool)
        {
            body["tools"] = new JsonArray(new JsonObject
            {
                ["name"] = tool.Name,
                ["description"] = tool.Description,
                ["input_schema"] = JsonNode.Parse(tool.JsonSchema.GetRawText()),
            });
        }

        if (turn.Call is { } call)
        {
            var blocks = call.RawRepresentation as JsonArray ?? throw InvalidReply();
            messages.Add(Message("assistant", blocks.DeepClone()));
            messages.Add(Message("user", new JsonArray(new JsonObject
            {
                ["type"] = "tool_result",
                ["tool_use_id"] = call.CallId,
                ["content"] = turn.Result,
            })));
        }

        var request = Post(body, "x-api-key", key);
        request.Headers.Add("anthropic-version", "2023-06-01");
        return request;
    }

    private static JsonNode Message(string role, JsonNode content) => new JsonObject { ["role"] = role, ["content"] = content };

    protected override AIContent ReadAnswer(JsonObject response, Turn turn)
    {
        var blocks = response["content"] as JsonArray ?? throw InvalidReply();
        var reason = (string?)response["stop_reason"];
        var call = blocks.SingleOrDefault(block => (string?)block?["type"] == "tool_use");
        if (call is not null && reason == "tool_use")
        {
            return turn.RequestTool((string?)call["name"], (string?)call["id"], call["input"], blocks);
        }

        if (call is not null || reason is not ("end_turn" or "stop_sequence"))
        {
            throw InvalidReply();
        }

        return new TextContent(string.Concat(blocks.Where(b => (string?)b?["type"] == "text").Select(b => (string?)b!["text"])));
    }

    protected override (string? Text, bool Complete) ReadEvent(JsonObject data)
        => (string?)data["type"] switch
        {
            "message_stop" => (null, true),
            "content_block_start" when (string?)data["content_block"]?["type"] == "text" => ((string?)data["content_block"]?["text"], false),
            "content_block_start" when (string?)data["content_block"]?["type"] == "tool_use" => throw InvalidReply(),
            "content_block_delta" when (string?)data["delta"]?["type"] == "text_delta" => ((string?)data["delta"]?["text"], false),
            "message_delta" when (string?)data["delta"]?["stop_reason"] is not (null or "end_turn" or "stop_sequence") => throw InvalidReply(),
            "error" => throw InvalidReply(),
            _ => (null, false),
        };
}
