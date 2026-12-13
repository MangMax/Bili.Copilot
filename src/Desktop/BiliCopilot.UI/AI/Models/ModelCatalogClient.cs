// Copyright (c) Bili Copilot. All rights reserved.

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using static BiliCopilot.UI.AI.Models.ModelCatalogReader;

namespace BiliCopilot.UI.AI.Models;

/// <summary>读取模型清单。使用禁用自动跳转、Cookie 和默认凭据，且已限制响应大小和超时的专用客户端。</summary>
public sealed class ModelCatalogClient(HttpClient http)
{
    private const int MaxPages = 64;
    private const int MaxBytes = 24 * 1024 * 1024;
    private static readonly Uri ReferenceCatalog = new("https://models.dev/api.json?type=all");
    private readonly ConcurrentDictionary<string, DateTimeOffset> _retryAfter = new(StringComparer.Ordinal);

    /// <summary>成功获取所有页后一次性返回列表，不请求单个模型或执行推理。</summary>
    public async Task<IReadOnlyList<ModelDescriptor>> DiscoverAsync(
        ModelProtocol protocol,
        Uri endpoint,
        string key,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        if (!endpoint.IsAbsoluteUri || (endpoint.Scheme != Uri.UriSchemeHttps && !(endpoint.Scheme == Uri.UriSchemeHttp && endpoint.IsLoopback))
            || !endpoint.AbsolutePath.EndsWith('/')
            || endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
        {
            throw new ArgumentException("请提供有效的模型服务 API 根地址。", nameof(endpoint));
        }

        if (key.Any(static c => c is < '!' or > '~'))
        {
            throw new ArgumentException("密钥含无效字符。", nameof(key));
        }

        var path = protocol switch
        {
            ModelProtocol.Ollama => "api/tags",
            ModelProtocol.OpenRouter => "models?output_modalities=all",
            ModelProtocol.Gemini => "models?pageSize=1000",
            ModelProtocol.Anthropic => "models?limit=1000",
            ModelProtocol.OpenAI or ModelProtocol.Magpie or ModelProtocol.AzureOpenAI => "models",
            _ => throw new ArgumentOutOfRangeException(nameof(protocol)),
        };
        var arrayName = protocol is ModelProtocol.Ollama or ModelProtocol.Gemini ? "models" : "data";
        var models = new List<ModelDescriptor>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        var page = path;
        var budget = MaxBytes;
        while (true)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(endpoint, page));
            Authenticate(request.Headers, protocol, key);
            var bytes = await FetchAsync(request, budget, cancellationToken).ConfigureAwait(false);
            budget -= bytes.Length;
            using var document = Parse(bytes);
            var root = document.RootElement;
            var items = Field(root, arrayName);
            if (items.ValueKind != JsonValueKind.Array || Field(root, "error").ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
            {
                throw new InvalidDataException("服务没有返回有效的模型列表。");
            }

            foreach (var item in items.EnumerateArray())
            {
                cancellationToken.ThrowIfCancellationRequested();
                var model = Read(item, protocol);
                RejectCredentialEcho(model.Id, key);
                RejectCredentialEcho(model.Name, key);
                if (seen.Add(model.Id))
                {
                    models.Add(model);
                }
            }

            var cursor = NextCursor(protocol, root);
            if (cursor is null)
            {
                return models;
            }

            if (cursor.Length > 4096 || !cursors.Add(cursor) || cursors.Count >= MaxPages)
            {
                throw new InvalidDataException("模型目录分页无效或已超出上限。");
            }

            // 游标是不可信数据，始终编码后附加到原请求路径。
            RejectCredentialEcho(cursor, key);
            var parameter = protocol == ModelProtocol.Gemini ? "&pageToken=" : "&after_id=";
            page = path + parameter + Uri.EscapeDataString(cursor);
        }
    }

    /// <summary>仅按需匿名获取公开目录，服务商及原始模型 ID 均在本机精确匹配。</summary>
    public async Task<IReadOnlyList<ModelCatalogMatch>> CompareAsync(
        string providerId,
        IReadOnlyList<ModelDescriptor> models,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(models);
        using var request = new HttpRequestMessage(HttpMethod.Get, ReferenceCatalog);
        using var document = Parse(await FetchAsync(request, MaxBytes, cancellationToken).ConfigureAwait(false));
        var provider = Field(document.RootElement, providerId);
        var catalog = Field(provider, "models");
        if (catalog.ValueKind != JsonValueKind.Object || (Text(provider, "id") is { } actual && actual != providerId))
        {
            throw new InvalidDataException("公开目录缺少该服务商的模型数据。");
        }

        var lookup = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var entry in catalog.EnumerateObject())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry.Value.ValueKind == JsonValueKind.Object && (Text(entry.Value, "id") is not { } id || entry.NameEquals(id)))
            {
                lookup[entry.Name] = entry.Value;
            }
        }

        var matches = new List<ModelCatalogMatch>(models.Count);
        foreach (var model in models)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var reference = lookup.TryGetValue(model.Id, out var item) ? ReadReference(item, model.Id) : null;
            matches.Add(new ModelCatalogMatch(model, reference, Text(item, "last_updated")));
        }

        return matches;
    }

    private static void RejectCredentialEcho(string? value, string key)
    {
        if (key.Length != 0 && value?.Contains(key, StringComparison.Ordinal) == true)
        {
            throw new InvalidDataException("模型目录中含有凭据。");
        }
    }

    private static void Authenticate(HttpRequestHeaders headers, ModelProtocol protocol, string key)
    {
        if (protocol == ModelProtocol.Anthropic)
        {
            headers.Add("anthropic-version", "2023-06-01");
        }

        if (key.Length == 0)
        {
            return;
        }

        var header = protocol switch
        {
            ModelProtocol.Anthropic => "x-api-key",
            ModelProtocol.Gemini => "x-goog-api-key",
            ModelProtocol.AzureOpenAI => "api-key",
            _ => null,
        };
        if (header is null)
        {
            headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }
        else
        {
            headers.Add(header, key);
        }
    }

    private static string? NextCursor(ModelProtocol protocol, JsonElement root)
    {
        if (protocol == ModelProtocol.Gemini)
        {
            var token = Field(root, "nextPageToken");
            return token.ValueKind switch
            {
                JsonValueKind.Undefined or JsonValueKind.Null => null,
                JsonValueKind.String => token.GetString() is { Length: > 0 } value ? value : null,
                _ => throw new InvalidDataException("Gemini 分页游标无效。"),
            };
        }

        if (protocol == ModelProtocol.Anthropic)
        {
            return Field(root, "has_more").ValueKind switch
            {
                JsonValueKind.False or JsonValueKind.Undefined => null,
                JsonValueKind.True when Text(root, "last_id") is { Length: > 0 } id => id,
                _ => throw new InvalidDataException("Anthropic 分页游标无效。"),
            };
        }

        return null;
    }

    private static JsonDocument Parse(byte[] bytes)
    {
        try
        {
            return JsonDocument.Parse(bytes);
        }
        catch (JsonException)
        {
            throw new InvalidDataException("模型目录格式无效。");
        }
    }

    private async Task<byte[]> FetchAsync(HttpRequestMessage request, int budget, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var root = request.RequestUri!.GetLeftPart(UriPartial.Path);
        if (_retryAfter.TryGetValue(root, out var resumeAt) && resumeAt > DateTimeOffset.UtcNow)
        {
            throw new ModelCatalogHttpException(HttpStatusCode.TooManyRequests, resumeAt - DateTimeOffset.UtcNow);
        }

        var defaults = http.DefaultRequestHeaders;
        if (defaults.Contains("Authorization") || defaults.Contains("x-api-key") || defaults.Contains("api-key")
            || defaults.Contains("x-goog-api-key") || defaults.Contains("Cookie"))
        {
            throw new InvalidOperationException("模型目录客户端不能携带默认凭据。");
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new HttpRequestException(ex.HttpRequestError, "模型目录网络请求失败。", null, ex.StatusCode);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow;
                if (response.StatusCode == HttpStatusCode.TooManyRequests && delay is TimeSpan wait && wait > TimeSpan.Zero)
                {
                    var now = DateTimeOffset.UtcNow;
                    _retryAfter[root] = wait > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + wait;
                }

                throw new ModelCatalogHttpException(response.StatusCode, delay < TimeSpan.Zero ? TimeSpan.Zero : delay);
            }

            var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            return bytes.Length <= budget ? bytes : throw new InvalidDataException("模型目录过大。");
        }
    }
}
