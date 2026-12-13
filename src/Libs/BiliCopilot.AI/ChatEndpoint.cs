// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.AI;

/// <summary>The wire protocol is chosen explicitly, independent of the server's host name.</summary>
public enum ChatFormat
{
    /// <summary>Chat Completions.</summary>
    OpenAI,

    /// <summary>Anthropic Messages.</summary>
    Anthropic,

    /// <summary>Gemini GenerateContent.</summary>
    Gemini,
}

/// <summary>Selected API format, versioned service root and exact model identifier.</summary>
public sealed record ChatEndpoint(ChatFormat Format, Uri Root, string ModelId)
{
    /// <summary>Null leaves the provider's reasoning policy untouched.</summary>
    public string? Effort { get; init; }

    internal Uri RequestUri(bool stream)
    {
        if (!Root.IsAbsoluteUri || (Root.Scheme != Uri.UriSchemeHttps && !(Root.Scheme == Uri.UriSchemeHttp && Root.IsLoopback))
            || Root.UserInfo.Length != 0 || Root.Fragment.Length != 0 || Root.Query.Length != 0 || !Root.AbsolutePath.EndsWith('/')
            || string.IsNullOrWhiteSpace(ModelId) || ModelId.Any(char.IsControl))
        {
            throw new InvalidOperationException("模型服务地址或模型 ID 无效。");
        }

        return Format switch
        {
            ChatFormat.OpenAI => new Uri(Root, "chat/completions"),
            ChatFormat.Anthropic => new Uri(Root, "messages"),
            ChatFormat.Gemini => new Uri(Root, $"models/{GeminiModelId(ModelId)}:" + (stream ? "streamGenerateContent?alt=sse" : "generateContent")),
            _ => throw new InvalidOperationException("未知的模型接口格式。"),
        };
    }

    private static string GeminiModelId(string id)
    {
        var name = id.StartsWith("models/", StringComparison.Ordinal) ? id["models/".Length..] : id;
        // Gateways can return provider/model IDs. Escape the full ID as one value and
        // reject ambiguous segments even if a proxy decodes the path before routing it.
        if (name.IndexOfAny(['\\', '%', '?', '#', ':']) >= 0
            || name.Split('/').Any(segment => string.IsNullOrWhiteSpace(segment) || segment.Trim() is "." or ".."))
        {
            throw new InvalidOperationException("Gemini 模型 ID 无效。");
        }

        return Uri.EscapeDataString(name);
    }
}
