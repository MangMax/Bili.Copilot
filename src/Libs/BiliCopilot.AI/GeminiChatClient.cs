// Copyright (c) Bili Copilot. All rights reserved.

using Microsoft.Extensions.AI;
using System.Text.Json.Nodes;

namespace BiliCopilot.AI;

internal sealed class GeminiChatClient(HttpClient http, string modelId, string key, string? effort) : NativeChatClient(http, modelId)
{
    protected override HttpRequestMessage CreateRequest(Turn turn, bool stream)
    {
        var contents = new JsonArray(User(new JsonObject { ["text"] = turn.Prompt }));
        var body = new JsonObject { ["contents"] = contents };
        if (turn.System is not null)
        {
            body["systemInstruction"] = new JsonObject { ["parts"] = new JsonArray(new JsonObject { ["text"] = turn.System }) };
        }

        if (turn.MaxTokens.HasValue || effort is not null)
        {
            var config = new JsonObject();
            var budget = 0;
            if (effort is not null)
            {
                if (ModelId.Contains("gemini-2.5", StringComparison.OrdinalIgnoreCase))
                {
                    budget = effort switch { "low" => 1024, "medium" => 4096, "high" => 8192, _ => throw new InvalidOperationException() };
                    config["thinkingConfig"] = new JsonObject { ["thinkingBudget"] = budget };
                }
                else
                {
                    config["thinkingConfig"] = new JsonObject { ["thinkingLevel"] = effort.ToUpperInvariant() };
                }
            }

            if (turn.MaxTokens.HasValue)
            {
                config["maxOutputTokens"] = turn.MaxTokens.Value + budget;
            }

            body["generationConfig"] = config;
        }

        if (turn.Tool is { } tool)
        {
            // read_cues has no arguments. Gemini declares parameterless tools by omitting parameters.
            var declaration = new JsonObject { ["name"] = tool.Name, ["description"] = tool.Description };
            body["tools"] = new JsonArray(new JsonObject { ["functionDeclarations"] = new JsonArray(declaration) });
        }

        if (turn.Call is { } call)
        {
            var original = call.RawRepresentation as JsonObject ?? throw InvalidReply();
            contents.Add(original.DeepClone());
            var result = new JsonObject
            {
                ["name"] = call.Name,
                ["response"] = new JsonObject { ["result"] = turn.Result },
            };
            var function = GetParts(original).Single(p => p?["functionCall"] is not null)!["functionCall"];
            if (function?["id"] is JsonValue id)
            {
                result["id"] = id.DeepClone();
            }

            contents.Add(User(new JsonObject { ["functionResponse"] = result }));
        }

        return Post(body, "x-goog-api-key", key);
    }

    protected override AIContent ReadAnswer(JsonObject response, Turn turn)
    {
        var candidate = Candidate(response);
        var content = candidate["content"] as JsonObject ?? throw InvalidReply();
        var parts = GetParts(content);
        var call = parts.SingleOrDefault(p => p?["functionCall"] is not null)?["functionCall"];
        if (call is not null)
        {
            return turn.RequestTool((string?)call["name"], (string?)call["id"] ?? "call_1", call["args"] ?? new JsonObject(), content);
        }

        return new TextContent(VisibleText(parts));
    }

    protected override (string? Text, bool Complete) ReadEvent(JsonObject data)
    {
        var candidate = Candidate(data);
        var parts = candidate["content"]?["parts"] as JsonArray;
        if (parts?.Any(p => p?["functionCall"] is not null) == true)
        {
            throw InvalidReply();
        }

        return (parts is null ? null : VisibleText(parts), (string?)candidate["finishReason"] == "STOP");
    }

    private static JsonNode User(JsonObject part) => new JsonObject { ["role"] = "user", ["parts"] = new JsonArray(part) };

    private static JsonArray GetParts(JsonObject content) => content["parts"] as JsonArray ?? throw InvalidReply();

    private static JsonObject Candidate(JsonObject response)
    {
        if (response["candidates"] is not JsonArray { Count: > 0 } candidates || candidates[0] is not JsonObject first
            || (string?)first["finishReason"] is not (null or "STOP"))
        {
            throw InvalidReply();
        }

        return first;
    }

    private static string VisibleText(JsonArray parts)
        => string.Concat(parts.Where(p => (bool?)p?["thought"] != true).Select(p => (string?)p?["text"]));
}
