// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json;
using static BiliCopilot.UI.AI.Models.ModelCatalogReader;

namespace BiliCopilot.UI.AI.Models;

internal static class ReasoningOptions
{
    private static readonly string[] Ordered = ["none", "minimal", "low", "medium", "high", "xhigh", "max", "ultra"];

    internal static string? Read(JsonElement model)
    {
        var levels = Field(model, "reasoning_levels");
        if (levels.ValueKind != JsonValueKind.Array)
        {
            levels = Field(model, "supported_reasoning_levels");
        }

        if (levels.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var advertised = levels.EnumerateArray()
            .Select(e => e.ValueKind == JsonValueKind.String ? e.GetString() : Text(e, "effort"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return string.Join(",", Ordered.Where(advertised.Contains));
    }

    internal static string[] For(ModelConnection connection, ModelDescriptor model)
    {
        if ((model.Supported & ~model.Conflicts & ModelAbility.Reasoning) == 0)
        {
            return [];
        }

        var levels = model.CatalogBound
            ? connection.Catalog.FirstOrDefault(m => m.Id == model.Id)?.ReasoningLevels
            : model.ReasoningLevels;
        var advertised = levels?.Split(',');
        var common = new[] { "low", "medium", "high" };
        string[] allowed = connection.Protocol switch
        {
            ModelProtocol.Gemini when model.Id.Contains("gemini-2.5", StringComparison.OrdinalIgnoreCase) => common,
            ModelProtocol.Gemini when model.Id.Contains("gemini-3-pro", StringComparison.OrdinalIgnoreCase) => ["low", "high"],
            ModelProtocol.Gemini => ["minimal", "low", "medium", "high"],
            ModelProtocol.Anthropic => ["low", "medium", "high", "xhigh", "max"],
            ModelProtocol.OpenRouter => ["none", "minimal", "low", "medium", "high", "xhigh"],
            ModelProtocol.Ollama when advertised is null => [],
            _ => Ordered,
        };

        return allowed.Intersect(advertised ?? common, StringComparer.Ordinal).ToArray();
    }

    internal static void Validate(ModelConnection connection, ModelDescriptor model, string? effort)
    {
        if (effort is not null && !For(connection, model).Contains(effort, StringComparer.Ordinal))
        {
            throw new InvalidOperationException("当前模型不支持所选思考程度，请重新选择。");
        }
    }
}
