// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json;

namespace BiliCopilot.UI.AI.Models;

/// <summary>将单个模型的显式声明映射成能力位。字段缺失或类型不符时保留未知。</summary>
internal static class ModelCatalogReader
{
    private const ModelAbility Inputs = ModelAbility.TextIn | ModelAbility.ImageIn | ModelAbility.FileIn
        | ModelAbility.AudioIn | ModelAbility.VideoIn;
    private const ModelAbility Outputs = ModelAbility.TextOut | ModelAbility.ImageOut | ModelAbility.AudioOut | ModelAbility.VideoOut;
    private const ModelAbility Operations = ModelAbility.Speech | ModelAbility.Transcription | ModelAbility.Embeddings | ModelAbility.Rerank;
    private const ModelAbility Parameters = ModelAbility.Tools | ModelAbility.Structured | ModelAbility.Reasoning;

    internal static JsonElement Field(JsonElement element, string name)
        => element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    internal static string? Text(JsonElement element, string name)
        => Field(element, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    internal static ModelDescriptor Read(JsonElement item, ModelProtocol protocol)
    {
        var id = protocol switch
        {
            ModelProtocol.Ollama => Text(item, "model") ?? Text(item, "name"),
            ModelProtocol.Gemini => Text(item, "name"),
            _ => Text(item, "id"),
        };
        if (protocol == ModelProtocol.Gemini && id?.StartsWith("models/", StringComparison.Ordinal) == true)
        {
            id = id["models/".Length..];
        }

        if (string.IsNullOrWhiteSpace(id) || id.Any(char.IsControl))
        {
            throw new InvalidDataException("模型目录中存在无效的模型标识。");
        }

        var name = protocol switch
        {
            ModelProtocol.Gemini => Text(item, "displayName"),
            ModelProtocol.Anthropic => Text(item, "display_name"),
            _ => Text(item, "name") ?? Text(item, "display_name"),
        };
        var context = PositiveNumber(item, "context_length") ?? PositiveNumber(item, "max_input_tokens")
            ?? PositiveNumber(item, "inputTokenLimit") ?? PositiveNumber(item, "max_model_len");
        var abilities = new Abilities();
        abilities.ReadList(Modalities(item, "input_modalities", "input"), Inputs, Input);
        var outputs = protocol == ModelProtocol.OpenRouter ? Outputs | Operations : Outputs;
        abilities.ReadList(Modalities(item, "output_modalities", "output"), outputs, Output);
        abilities.ReadList(Field(item, "supported_parameters"), Parameters, static value => Capability(value) & Parameters);

        var capabilities = Field(item, "capabilities");
        if (capabilities.ValueKind == JsonValueKind.Object)
        {
            foreach (var field in capabilities.EnumerateObject())
            {
                var flag = Capability(field.Name);
                var value = field.Value;
                abilities.ReadBool(value.ValueKind == JsonValueKind.Object ? Field(value, "supported") : value, flag);
            }
        }
        else
        {
            abilities.ReadList(capabilities, ModelAbility.None, Capability);
        }

        if (protocol == ModelProtocol.Gemini)
        {
            // generateContent 也用于多媒体模型，不能仅凭方法名推断文本输出。
            abilities.ReadBool(Field(item, "thinking"), ModelAbility.Reasoning);
            abilities.ReadList(Field(item, "supportedGenerationMethods"), ModelAbility.Embeddings, static method => method switch
            {
                "embedContent" or "batchEmbedContents" or "embedText" => ModelAbility.Embeddings,
                "generateText" => ModelAbility.TextIn | ModelAbility.TextOut,
                _ => ModelAbility.None,
            });
        }

        var levels = ReasoningOptions.Read(item);
        abilities.ReadBool(Field(item, "reasoning"), ModelAbility.Reasoning);
        if (!string.IsNullOrEmpty(levels))
        {
            abilities.MarkReasoning();
        }

        return new ModelDescriptor(id, abilities.Supported, abilities.Known, context, name) { ReasoningLevels = levels };
    }

    internal static ModelDescriptor ReadReference(JsonElement item, string id)
    {
        var abilities = new Abilities();
        var modalities = Field(item, "modalities");
        abilities.ReadList(Field(modalities, "input"), Inputs, Input);
        var type = Text(item, "type");
        // Models.dev 的向量、重排和判定模型也可能列出 text。它们不提供通用文本生成。
        if (type is not ("embedding" or "reranking" or "decision" or "transcription" or "speech"))
        {
            abilities.ReadList(Field(modalities, "output"), Outputs, Output);
        }

        abilities.ReadBool(Field(item, "reasoning"), ModelAbility.Reasoning);
        abilities.ReadBool(Field(item, "tool_call"), ModelAbility.Tools);
        abilities.ReadBool(Field(item, "structured_output"), ModelAbility.Structured);
        var operation = Output(type);
        return new ModelDescriptor(id, abilities.Supported | operation, abilities.Known | operation,
            PositiveNumber(Field(item, "limit"), "context"), Text(item, "name"));
    }

    private static JsonElement Modalities(JsonElement item, string name, string direction)
    {
        var value = Field(Field(item, "architecture"), name);
        if (value.ValueKind != JsonValueKind.Array)
        {
            value = Field(item, name);
        }

        return value.ValueKind == JsonValueKind.Array ? value : Field(Field(item, "modalities"), direction);
    }

    private static int? PositiveNumber(JsonElement item, string name)
        => Field(item, name) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt32(out var count) && count > 0 ? count : null;

    private static ModelAbility Input(string? value) => value switch
    {
        "text" => ModelAbility.TextIn,
        "image" => ModelAbility.ImageIn,
        "audio" => ModelAbility.AudioIn,
        "video" => ModelAbility.VideoIn,
        "file" or "pdf" => ModelAbility.FileIn,
        _ => ModelAbility.None,
    };

    private static ModelAbility Output(string? value) => value switch
    {
        "text" => ModelAbility.TextOut,
        "image" => ModelAbility.ImageOut,
        "audio" => ModelAbility.AudioOut,
        "video" => ModelAbility.VideoOut,
        "speech" => ModelAbility.Speech,
        "transcription" => ModelAbility.Transcription,
        "embeddings" or "embedding" => ModelAbility.Embeddings,
        "rerank" or "reranking" => ModelAbility.Rerank,
        _ => ModelAbility.None,
    };

    private static ModelAbility Capability(string? value) => value switch
    {
        "text_input" => ModelAbility.TextIn,
        "image_input" or "vision" => ModelAbility.ImageIn,
        "pdf_input" or "file_input" => ModelAbility.FileIn,
        "audio_input" => ModelAbility.AudioIn,
        "video_input" => ModelAbility.VideoIn,
        "text_output" => ModelAbility.TextOut,
        "image_output" => ModelAbility.ImageOut,
        "audio_output" => ModelAbility.AudioOut,
        "video_output" => ModelAbility.VideoOut,
        "tools" or "function_calling" or "tool_call" => ModelAbility.Tools,
        "structured_outputs" or "structured_output" => ModelAbility.Structured,
        "reasoning" or "reasoning_effort" or "thinking" => ModelAbility.Reasoning,
        "embedding" or "embeddings" or "rerank" or "transcription" or "speech" => Output(value),
        _ => ModelAbility.None,
    };

    private sealed class Abilities
    {
        public ModelAbility Known { get; private set; }

        public ModelAbility Supported { get; private set; }

        public void MarkReasoning()
        {
            Known |= ModelAbility.Reasoning;
            Supported |= ModelAbility.Reasoning;
        }

        public void ReadBool(JsonElement value, ModelAbility ability)
        {
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                Known |= ability;
                Supported = value.GetBoolean() ? Supported | ability : Supported & ~ability;
            }
        }

        public void ReadList(JsonElement list, ModelAbility scope, Func<string?, ModelAbility> map)
        {
            if (list.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            var flags = ModelAbility.None;
            foreach (var value in list.EnumerateArray())
            {
                if (value.ValueKind != JsonValueKind.String)
                {
                    return;
                }

                flags |= map(value.GetString());
            }

            Known |= scope | flags;
            Supported |= flags;
        }
    }
}
