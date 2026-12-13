// Copyright (c) Bili Copilot. All rights reserved.

using System.Net;

namespace BiliCopilot.UI.AI.Models;

/// <summary>不携带服务端响应内容、请求地址或认证信息的目录错误。</summary>
public sealed class ModelCatalogHttpException : HttpRequestException
{
    public ModelCatalogHttpException()
    {
    }

    public ModelCatalogHttpException(string? message)
        : base(message)
    {
    }

    public ModelCatalogHttpException(string? message, Exception? innerException)
        : base(message, innerException)
    {
    }

    public ModelCatalogHttpException(string? message, Exception? innerException, HttpStatusCode? statusCode)
        : base(message, innerException, statusCode)
    {
    }

    public ModelCatalogHttpException(HttpRequestError httpRequestError, string? message, Exception? innerException, HttpStatusCode? statusCode)
        : base(httpRequestError, message, innerException, statusCode)
    {
    }

    public ModelCatalogHttpException(HttpStatusCode statusCode, TimeSpan? retryAfter)
        : base($"模型目录请求失败 (HTTP {(int)statusCode})。", null, statusCode)
        => RetryAfter = retryAfter;

    public TimeSpan? RetryAfter { get; }
}
