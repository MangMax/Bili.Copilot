// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using BiliCopilot.UI.AI.Context;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Toolkits;
using System.Text.Json;

namespace BiliCopilot.UI.Services.AI;

/// <summary>Runs a single approved task. A route carries no credentials and is valid only for its settings revision.</summary>
public sealed class VideoTaskService
{
    private readonly ModelWorkspace _workspace;
    private readonly IAISubtitleSource _subtitles;
    private readonly VideoTaskAgent _agent;

    internal VideoTaskService(ModelWorkspace workspace, IAISubtitleSource subtitles, VideoTaskAgent agent)
    {
        _workspace = workspace;
        _subtitles = subtitles;
        _agent = agent;
    }

    internal Task<ModelState> LoadModelsAsync() => _workspace.LoadAsync();

    public async Task<VideoTaskRoute?> GetRouteAsync(CancellationToken cancellationToken = default, ModelChoice? localChoice = null)
        => (await _workspace.ResolveAsync(cancellationToken, localChoice).ConfigureAwait(false))?.Route;

    public async Task<VideoTaskResult> RunAsync(VideoTaskRoute route, VideoTaskInput input, bool chapters, CancellationToken cancellationToken)
    {
        var lifetime = _workspace.Lifetime;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
        timeout.CancelAfter(TimeSpan.FromSeconds(100));
        var token = timeout.Token;
        var selected = await _workspace.ResolveAsync(token, route.LocalChoice).ConfigureAwait(false);
        if (selected is not { } target || target.Route != route)
        {
            throw Changed();
        }

        var model = target.Connection.Models.First(m => m.Id == route.ModelId);
        var requestingModel = false;
        try
        {
            var tracks = await _subtitles.GetTracksAsync(input.VideoId, input.PartId, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (tracks.Count == 0)
            {
                throw new InvalidDataException();
            }

            var index = SubtitlePreference.SelectPreferredIndex(tracks, t => t.LanguageName, t => t.IsAI);
            var cues = await _subtitles.GetCuesAsync(tracks[index], token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (cues.Count == 0)
            {
                throw new InvalidDataException();
            }

            var transcript = VideoTranscript.Create(input, cues, model.Context);
            if (!_workspace.IsCurrent(route))
            {
                throw Changed();
            }

            requestingModel = true;
            var options = new VideoAgentOptions(ModelEndpoints.ForChat(target.Connection, route.ModelId, route.Effort), route.UseTools, chapters);
            var response = await _agent.GenerateAsync(options, target.Key, transcript.Content,
                () => _workspace.IsCurrent(route), token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (!_workspace.IsCurrent(route))
            {
                throw Changed();
            }

            return transcript.Parse(response, chapters);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || lifetime.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new InvalidOperationException("生成超时，请稍后重试。");
        }
        catch (Exception) when (!_workspace.IsCurrent(route))
        {
            throw Changed();
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            throw new InvalidOperationException(requestingModel
                ? "模型返回的格式或时间位置无效，未应用到本集。请重试或更换模型。"
                : "本集没有可用的带时间字幕，未请求模型。");
        }
        catch (Exception)
        {
            throw new InvalidOperationException(requestingModel
                ? "模型请求失败，请检查地址、权限、模型能力和网络。"
                : "未能读取本集字幕，请检查网络或稍后重试。");
        }
    }

    private static InvalidOperationException Changed()
        => new("模型配置已更改，请重新确认本次任务。");
}
