// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using BiliCopilot.UI.AI.Chat;
using BiliCopilot.UI.AI.Models;

namespace BiliCopilot.UI.Services.AI;

/// <summary>Article and video conversations share the same explicitly selected text model.</summary>
internal sealed class WorkspaceChatClient(ModelWorkspace workspace, VideoTaskAgent agent, Func<bool> streaming)
    : IAIChatConfigSnapshotReader, IAIChatModelClient
{
    public Task<AIChatConfigSnapshot> ReadAsync(VideoTaskRoute? route, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (route is null || !workspace.IsCurrent(route))
        {
            throw Changed();
        }

        return Task.FromResult(new AIChatConfigSnapshot(route, streaming()));
    }

    public Task InitializeAsync(AIChatConfigSnapshot snapshot, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return workspace.IsCurrent(snapshot.Route) ? Task.CompletedTask : throw Changed();
    }

    public Task<string> CompleteAsync(AIChatConfigSnapshot snapshot, string prompt, Action<string>? onDelta, CancellationToken cancellationToken = default)
        => CompleteAsync(snapshot, prompt, onDelta, static () => true, cancellationToken);

    internal async Task<string> CompleteAsync(AIChatConfigSnapshot snapshot, string prompt, Action<string>? onDelta, Func<bool> isApproved, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, workspace.Lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        var route = snapshot.Route;
        var target = await workspace.ResolveAsync(timeout.Token, route.LocalChoice).ConfigureAwait(false);
        if (target is not { } model || model.Route != route)
        {
            throw Changed();
        }

        try
        {
            return await agent.ChatAsync(ModelEndpoints.ForChat(model.Connection, route.ModelId, route.Effort), model.Key, prompt,
                onDelta, () => workspace.IsCurrent(route) && isApproved(), timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || workspace.Lifetime.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("模型响应超时，请稍后重试。");
        }
        catch (Exception)
        {
            // SDK errors can contain remote response bodies. Never put those into UI state or logs.
            throw workspace.IsCurrent(route)
                ? new InvalidOperationException("模型请求失败，请检查服务地址、权限和模型是否支持文本问答。")
                : Changed();
        }
    }

    private static InvalidOperationException Changed()
        => new("模型配置已更改或本次发送未确认，请核对目标后重试。");
}
