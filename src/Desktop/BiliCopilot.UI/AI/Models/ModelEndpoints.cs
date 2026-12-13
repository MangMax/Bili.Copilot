// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;

namespace BiliCopilot.UI.AI.Models;

public static class ModelEndpoints
{
    public static string Default(ModelProtocol protocol) => protocol switch
    {
        ModelProtocol.OpenAI => "https://api.openai.com/v1/",
        ModelProtocol.OpenRouter => "https://openrouter.ai/api/v1/",
        ModelProtocol.Ollama => "http://localhost:11434/",
        ModelProtocol.Magpie => "http://127.0.0.1:3425/v1/",
        ModelProtocol.Anthropic => "https://api.anthropic.com/v1/",
        ModelProtocol.Gemini => "https://generativelanguage.googleapis.com/v1beta/",
        ModelProtocol.AzureOpenAI => string.Empty,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol)),
    };

    public static bool CanEnrich(ModelConnection connection)
        => connection.Protocol is ModelProtocol.OpenAI or ModelProtocol.OpenRouter or ModelProtocol.Anthropic or ModelProtocol.Gemini
            && string.Equals(connection.Endpoint, Default(connection.Protocol), StringComparison.Ordinal);

    internal static bool NeedsInferenceKey(ModelConnection connection)
        => new Uri(connection.Endpoint).IdnHost is "api.openai.com" or "openrouter.ai" or "api.anthropic.com" or "generativelanguage.googleapis.com"
            || connection.Protocol == ModelProtocol.AzureOpenAI;

    public static bool CanSetDefault(ModelDescriptor model, ModelRole role)
    {
        var required = role switch
        {
            ModelRole.Text => ModelAbility.TextOut | ModelAbility.TextIn,
            ModelRole.Image => ModelAbility.ImageOut,
            ModelRole.Transcription => ModelAbility.Transcription,
            ModelRole.Speech => ModelAbility.Speech,
            ModelRole.Video => ModelAbility.VideoOut,
            _ => ModelAbility.None,
        };
        return required != ModelAbility.None && (model.Supported & required) == required && (model.Conflicts & required) == 0;
    }

    internal static Uri Normalize(ModelProtocol protocol, string value)
    {
        if (!Enum.IsDefined(protocol) || !Uri.TryCreate(value.Trim(), UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
            || string.IsNullOrEmpty(uri.Host) || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0
            || value.Contains('\\') || value.Any(char.IsControl))
        {
            throw new InvalidOperationException("请填写不含凭据、参数和片段的 HTTPS 服务地址。仅本机允许 HTTP。");
        }

        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.Length == 0)
        {
            path = protocol switch
            {
                ModelProtocol.AzureOpenAI => "/openai/v1",
                ModelProtocol.OpenRouter => "/api/v1",
                ModelProtocol.Gemini => "/v1beta",
                ModelProtocol.Ollama => string.Empty,
                _ => "/v1",
            };
        }
        else if (protocol == ModelProtocol.Ollama && path.EndsWith("/v1", StringComparison.Ordinal))
        {
            path = path[..^3];
        }

        return new Uri(uri.GetLeftPart(UriPartial.Authority) + path + "/");
    }

    internal static ChatFormat Format(ModelProtocol protocol) => protocol switch
    {
        ModelProtocol.OpenAI or ModelProtocol.OpenRouter or ModelProtocol.Magpie or ModelProtocol.AzureOpenAI or ModelProtocol.Ollama => ChatFormat.OpenAI,
        ModelProtocol.Anthropic => ChatFormat.Anthropic,
        ModelProtocol.Gemini => ChatFormat.Gemini,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol)),
    };

    internal static ChatEndpoint ForChat(ModelConnection connection, string modelId, string? effort = null)
    {
        var root = Normalize(connection.Protocol, connection.Endpoint);
        return new(Format(connection.Protocol), connection.Protocol == ModelProtocol.Ollama ? new Uri(root, "v1/") : root, modelId) { Effort = effort };
    }
}
