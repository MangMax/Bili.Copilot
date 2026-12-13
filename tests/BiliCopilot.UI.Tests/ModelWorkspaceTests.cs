// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using BiliCopilot.UI.AI.Chat;
using BiliCopilot.UI.AI.Context;
using BiliCopilot.UI.AI.Conversation;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.AI.Prompts;
using BiliCopilot.UI.Services.AI;
using BiliCopilot.UI.Tests.Support;
using System.Net;
using System.Text.Json;

namespace BiliCopilot.UI.Tests;

public sealed partial class ModelWorkspaceTests
{
    private const ModelAbility Text = ModelAbility.TextIn | ModelAbility.TextOut;
    private const string Secret = "sample-token-not-real";
    private static readonly VideoTaskInput Input = new("123456789", "6543210", "Episode title", 120);

    [Theory]
    [InlineData("https://api.openai.com", ModelProtocol.OpenAI, "https://api.openai.com/v1/")]
    [InlineData("http://localhost:11434/v1", ModelProtocol.Ollama, "http://localhost:11434/")]
    [InlineData("https://proxy.example/tenant/gw/", ModelProtocol.OpenAI, "https://proxy.example/tenant/gw/")]
    [InlineData("https://demo.openai.azure.com", ModelProtocol.AzureOpenAI, "https://demo.openai.azure.com/openai/v1/")]
    public void EndpointRetainsCustomPath(string input, ModelProtocol protocol, string normalized)
        => Assert.Equal(normalized, ModelEndpoints.Normalize(protocol, input).AbsoluteUri);

    [Theory]
    [InlineData("http://catalog.example/v1")]
    [InlineData("https://username:secret@catalog.example/v1")]
    [InlineData("https://api.example/v1?key=secret")]
    [InlineData("file:///my/file")]
    [InlineData("http://localhost.example.com")]
    [InlineData("https://example.org/#secret")]
    public void RejectUnsafeEndpoints(string input) => Assert.Throws<InvalidOperationException>(() => ModelEndpoints.Normalize(ModelProtocol.OpenAI, input));

    [Fact]
    public async Task ServiceFailureCannotWipeCatalogOrLeakTheBody()
    {
        var memory = new Storage();
        var calls = 0;
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(++calls == 1
            ? Json("""{"data":[{"id":"text-original"}]}""")
            : new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent(Secret) })));
        using var workspace = new ModelWorkspace(memory, new(http));
        var state = await workspace.SaveAsync(null, "Office", ModelProtocol.OpenAI, "https://office.example", Secret, true);
        var service = Assert.Single(state.Connections);
        Assert.True(service.HasKey);
        Assert.DoesNotContain(Secret, JsonSerializer.Serialize(state));
        Assert.False(ModelEndpoints.CanSetDefault(Assert.Single(service.Models), ModelRole.Text));
        await workspace.SetModelAsync(service.Id, new("text-original", Text, Text));
        await workspace.SetDefaultAsync(ModelRole.Text, service.Id, "text-original");
        var old = memory.Data;
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.RefreshAsync(service.Id));
        Assert.DoesNotContain(Secret, error.Message);
        Assert.Equal(old, memory.Data);
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.SaveAsync(service.Id, "Office", ModelProtocol.OpenAI, "https://elsewhere.example", null, true));
        Assert.Equal(2, calls);
        await workspace.SaveAsync(service.Id, "Work", ModelProtocol.OpenAI, "https://office.example", null, false);
        var current = await workspace.ResolveAsync(default);
        Assert.Equal(Secret, current!.Value.Key);
        Assert.Equal("Work", current.Value.Route.Name);
        Assert.DoesNotContain(Secret, current.Value.Route.ToString());
    }

    [Fact]
    public async Task SeparateRoutesAndStaleRefreshCannotResurrectDeletedService()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(async (_, _) =>
        {
            started.SetResult();
            await finish.Task;
            return Json("""{"data":[{"id":"new"}]}""");
        }));
        var memory = new Storage();
        using var workspace = new ModelWorkspace(memory, new(http));
        var route = await ChooseAsync(workspace);
        var other = (await workspace.SaveAsync(null, "image", ModelProtocol.OpenAI, "https://other.example", null, false)).Connections.Last();
        await workspace.SetModelAsync(other.Id, new("cover", ModelAbility.ImageOut, ModelAbility.ImageOut));
        await workspace.SetDefaultAsync(ModelRole.Image, other.Id, "cover");
        Assert.Equal(route, (await workspace.ResolveAsync(default))?.Route);
        Assert.True(workspace.IsCurrent(route));
        var refresh = workspace.RefreshAsync(route.ConnectionId);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(4));
        var after = await workspace.RemoveAsync(route.ConnectionId);
        finish.SetResult();
        await Assert.ThrowsAsync<InvalidOperationException>(() => refresh);
        Assert.Equal(other.Id, Assert.Single(after.Connections).Id);
        Assert.Equal(ModelRole.Image, Assert.Single(after.Defaults).Key);
        Assert.Null(await workspace.ResolveAsync(default));
        Assert.DoesNotContain(Secret, memory.Data);
    }

    [Fact]
    public async Task RefreshSuspendsMissingAnnotatedModelAndKeepsExplicitManualEntryIndependent()
    {
        var json = """{"data":[{"id":"cloud"}]}""";
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json(json))));
        using var workspace = new ModelWorkspace(new Storage(), new(http));
        var state = await workspace.SaveAsync(null, "service", ModelProtocol.OpenAI, "https://service.invalid", Secret, true);
        var id = Assert.Single(state.Connections).Id;
        await workspace.SetModelAsync(id, new("cloud", Text, Text));
        await workspace.SetModelAsync(id, new("manual", Text, Text));
        await workspace.SetDefaultAsync(ModelRole.Text, id, "cloud");
        var original = (await workspace.ResolveAsync(default))!.Value.Route;

        json = """{"data":[{"id":"other"}]}""";
        var hidden = await workspace.RefreshAsync(id);
        Assert.False(workspace.IsCurrent(original));
        Assert.Null(await workspace.ResolveAsync(default));
        Assert.Equal("cloud", hidden.Defaults[ModelRole.Text].ModelId);
        Assert.Equal(["manual", "other"], hidden.Connections.Single().Models.Select(m => m.Id));

        json = """{"data":[{"id":"cloud"}]}""";
        await workspace.RefreshAsync(id);
        Assert.Equal("cloud", (await workspace.ResolveAsync(default))?.Route.ModelId);
        Assert.False(workspace.IsCurrent(original));
        await workspace.SetDefaultAsync(ModelRole.Text, id, "manual");
        var cleared = await workspace.ResetModelAsync(id, "manual");
        Assert.Empty(cleared.Defaults);
        Assert.Equal("cloud", Assert.Single(cleared.Connections.Single().Models).Id);
    }

    [Fact]
    public async Task RetryAfterDoesNotBlockOtherEndpoints()
    {
        var attempts = 0;
        using var http = new HttpClient(new Handler((_, _) =>
        {
            if (++attempts != 1)
            {
                return Task.FromResult(Json("""{"data":[{"id":"model"}]}"""));
            }

            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return Task.FromResult(response);
        }));
        var catalog = new ModelCatalogClient(http);
        var endpoint = new Uri("https://unit.invalid/v1/");
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var error = await Assert.ThrowsAsync<ModelCatalogHttpException>(() => catalog.DiscoverAsync(ModelProtocol.OpenAI, endpoint, Secret, default));
            Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        }

        Assert.Equal(1, attempts);
        Assert.Single(await catalog.DiscoverAsync(ModelProtocol.OpenAI, new Uri("https://second.invalid/v1/"), Secret, default));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task AgentRequestsOnlyReadCuesAndResolvesRealTimeline()
    {
        var calls = 0;
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, true);
        var service = CreateService(workspace, (_, body) =>
        {
            Assert.DoesNotContain("123456789", body);
            Assert.DoesNotContain("6543210", body);
            Assert.DoesNotContain("write_file", body);
            Assert.Contains("read_cues", body);
            if (++calls == 1)
            {
                Assert.DoesNotContain("sample-cue", body);
                return Tool("read_cues");
            }

            Assert.Contains("sample-cue", body);
            return Response("""{"chapters":[{"cue":0,"title":"Intro"},{"cue":1,"title":"Topic"}]}""");
        });
        var answer = await service.RunAsync(route, Input, true, default);
        Assert.Equal([0, 65], answer.Chapters.Select(c => c.Seconds));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task NoToolsPathIsSingleRequestAndChangedRouteRejectsOldConsent()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace);
        var calls = 0;
        var service = CreateService(workspace, (_, body) =>
        {
            Assert.DoesNotContain("read_cues", body);
            Assert.Contains("sample-cue", body);
            calls++;
            return Response("""{"summary":"Summary","chapters":[{"cue":1,"title":"Topic"}]}""");
        });
        var answer = await service.RunAsync(route, Input, false, default);
        Assert.Equal("Summary", answer.Summary);
        Assert.Equal(65, Assert.Single(answer.Chapters).Seconds);
        await workspace.SetDefaultAsync(ModelRole.Text, null, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(route, Input, false, default));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task NoSubtitleDoesNotCallModel()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace);
        var calls = 0;
        var service = CreateService(workspace, (_, _) => { calls++; return Response("{}"); }, true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(route, Input, true, default));
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ConversationRejectsMissingOrOutdatedApprovalWithoutSending()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace);
        var attempts = 0;
        var client = new WorkspaceChatClient(workspace, new VideoTaskAgent(() =>
        {
            attempts++;
            throw new InvalidOperationException();
        }), () => true);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ReadAsync(null));
        var snapshot = await client.ReadAsync(route);
        Assert.True(snapshot.UseStreaming);
        var wrongModel = snapshot with { Route = route with { ModelId = "forged" } };
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CompleteAsync(wrongModel, "prompt", null));
        await workspace.SetDefaultAsync(ModelRole.Text, null, null);
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.ReadAsync(route));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CompleteAsync(snapshot, "prompt", null));
        Assert.Equal(0, attempts);
    }

    [Theory]
    [InlineData(AIPromptKind.ArticleQuestion, false, false)]
    [InlineData(AIPromptKind.ArticleSummary, false, false)]
    [InlineData(AIPromptKind.ArticleEvaluation, false, true)]
    [InlineData(AIPromptKind.VideoQuestion, true, false)]
    [InlineData(AIPromptKind.VideoSummary, true, false)]
    [InlineData(AIPromptKind.VideoEvaluation, true, true)]
    public async Task ApprovedConversationSendsOnlyItsOwnContext(AIPromptKind kind, bool video, bool includeComments)
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, true);
        var calls = 0;
        var client = new WorkspaceChatClient(workspace, new VideoTaskAgent(() => new Handler(async (request, token) =>
        {
            calls++;
            Assert.Equal("https://unit.invalid/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal(Secret, request.Headers.Authorization?.Parameter);
            var body = await request.Content!.ReadAsStringAsync(token);
            Assert.DoesNotContain(Secret, body);
            Assert.DoesNotContain("read_cues", body);
            Assert.Equal(video, body.Contains("sample-cue"));
            Assert.Equal(!video, body.Contains("article-body"));
            Assert.Equal(includeComments, body.Contains("comment-body"));
            Assert.Equal(kind is AIPromptKind.VideoQuestion or AIPromptKind.ArticleQuestion, body.Contains("user-question"));
            return Response("answer");
        })), () => false);
        var scheduler = new QueueScheduler();
        var orchestrator = new AIConversationOrchestrator(
            new AIContextCollector(new Subtitles(false), new FakeCommentSource([new AIComment("comment-body")])),
            new AIChatRequestRunner(client, client), scheduler);
        await orchestrator.RunAsync(new AIConversationRequest
        {
            Route = route,
            Kind = kind,
            Template = "{title} {subtitle} {comments} {content} {question}",
            Question = "user-question",
            Source = new AIConversationSource
            {
                Id = video ? "BV1xx411c7mD" : "cv123456",
                Target = video ? AIContextTarget.Video : AIContextTarget.Article,
                PartId = video ? "9876" : null,
                Title = "title",
                HtmlContent = video ? null : "<p>article-body</p>",
            },
        });
        scheduler.Drain();
        Assert.Equal(1, calls);
        Assert.Equal("answer", orchestrator.State.FinalResult);
    }

    [Fact]
    public async Task RevokedApprovalStopsAgentBeforeReturningToolOutput()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, true);
        var calls = 0;
        var agent = new VideoTaskAgent(() => new Handler(async (_, _) =>
        {
            calls++;
            await workspace.SetDefaultAsync(ModelRole.Text, null, null);
            return Tool("read_cues");
        }));
        var service = new VideoTaskService(workspace, new Subtitles(false), agent);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(route, Input, true, default));
        Assert.Contains("重新确认", error.Message);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task PublicDiscoveryDoesNotAuthorizeInferenceWithoutKey()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var saved = await workspace.SaveAsync(null, "OpenRouter", ModelProtocol.OpenRouter, "https://openrouter.ai", null, false);
        var id = Assert.Single(saved.Connections).Id;
        await workspace.SetModelAsync(id, new("chat", Text, Text));
        await workspace.SetDefaultAsync(ModelRole.Text, id, "chat");
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.ResolveAsync(default));
        Assert.Contains("密钥", error.Message);
        await workspace.SaveAsync(id, "OpenRouter", ModelProtocol.OpenRouter, "https://openrouter.ai", Secret, false);
        Assert.Equal("chat", (await workspace.ResolveAsync(default))?.Route.ModelId);
    }

    [Fact]
    public void TranscriptOnlySamplesWhenTheTotalExceedsItsBudget()
    {
        var longText = new string('长', 410);
        var rows = new AISubtitleCue[] { new(0, 1, longText), new(5, 6, "end") };
        var complete = VideoTranscript.Create(Input, rows, 3600);
        Assert.False(complete.Sampled);
        Assert.Contains(longText, complete.Content);
        var large = VideoTranscript.Create(Input, [new(0, 1, new string('长', 10000))], 3600);
        Assert.True(large.Sampled);
        Assert.True(large.Content.Length < 700);
    }

    [Fact]
    public async Task AccountExitCancelsActiveRequestAndRejectsLateWork()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, true);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var agent = new VideoTaskAgent(() => new Handler(async (_, token) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, token);
            return Tool("read_cues");
        }));
        var service = new VideoTaskService(workspace, new Subtitles(false), agent);
        var task = service.RunAsync(route, Input, true, default);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        workspace.Dispose();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => workspace.LoadAsync());
    }

    [Fact]
    public async Task UnknownToolCannotReadTranscriptAndRequestsAreBounded()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace, true);
        var bodies = new List<string>();
        var service = CreateService(workspace, (_, data) => { bodies.Add(data); return Tool("write_file"); });
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RunAsync(route, Input, true, default));
        Assert.InRange(bodies.Count, 1, 3);
        Assert.All(bodies, data => Assert.DoesNotContain("sample-cue", data));
    }

    [Theory]
    [InlineData("""{"chapters":[]}""")]
    [InlineData("""{"chapters":[{"cue":-1,"title":"No"}]}""")]
    [InlineData("""{"chapters":[{"cue":1,"title":"No"},{"cue":0,"title":"Out of order"}]}""")]
    [InlineData("""{"chapters":[{"cue":2,"title":"Beyond duration"}]}""")]
    [InlineData("""{"chapters":[{"cue":0,"title":"A"},{"cue":0,"title":"Again"}]}""")]
    [InlineData("""{"chapters":[{"cue":0,"title":" "}]}""")]
    public void TimelineRejectsInventedOrInvalidPositions(string json)
    {
        var transcript = VideoTranscript.Create(Input, Cues, 8000);
        Assert.Equal([0, 65], transcript.Seconds);
        Assert.Throws<InvalidDataException>(() => transcript.Parse(json, true));
    }

    private static async Task<VideoTaskRoute> ChooseAsync(ModelWorkspace workspace, bool tools = false, ModelProtocol protocol = ModelProtocol.OpenAI)
    {
        var saved = await workspace.SaveAsync(null, "demo", protocol, "https://unit.invalid", Secret, false);
        var model = new ModelDescriptor("fake-text", tools ? Text | ModelAbility.Tools : Text, Text | ModelAbility.Tools);
        var id = Assert.Single(saved.Connections).Id;
        await workspace.SetModelAsync(id, model);
        await workspace.SetDefaultAsync(ModelRole.Text, id, model.Id);
        return (await workspace.ResolveAsync(default))!.Value.Route;
    }

    private static VideoTaskService CreateService(ModelWorkspace workspace, Func<HttpRequestMessage, string, HttpResponseMessage> respond, bool empty = false)
        => new(workspace, new Subtitles(empty), new VideoTaskAgent(() => new Handler(async (request, token) =>
        {
            Assert.Equal("https://unit.invalid/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            Assert.Equal(Secret, request.Headers.Authorization?.Parameter);
            return respond(request, await request.Content!.ReadAsStringAsync(token));
        })));

    private static HttpResponseMessage Tool(string name) => Json(JsonSerializer.Serialize(new
    {
        id = "demo", created = 1740000000, model = "fake-text", @object = "chat.completion",
        choices = new[] { new { index = 0, message = new { role = "assistant", tool_calls = new[] { new { id = "call_1", type = "function", function = new { name, arguments = "{}" } } } }, finish_reason = "tool_calls" } },
    }));

    private static HttpResponseMessage Response(string content) => Json(JsonSerializer.Serialize(new
    {
        id = "demo", created = 1740000000, model = "fake-text", @object = "chat.completion",
        choices = new[] { new { index = 0, message = new { role = "assistant", content }, finish_reason = "stop" } },
    }));

    private static HttpResponseMessage Json(string data) => new(HttpStatusCode.OK) { Content = new StringContent(data, System.Text.Encoding.UTF8, "application/json") };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> action) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => action(request, cancellationToken);
    }

    private static readonly AISubtitleCue[] Cues = [new(65.9, 79, "second"), new(0, 0.5, "sample-cue"), new(0.5, 1, "part"), new(120, 125, "outside")];

    private sealed class Subtitles(bool empty) : IAISubtitleSource
    {
        public Task<IReadOnlyList<AISubtitleTrack>> GetTracksAsync(string videoId, string? partId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AISubtitleTrack>>(empty ? [] : [new("1", "中文", "local", false)]);

        public Task<IReadOnlyList<AISubtitleCue>> GetCuesAsync(AISubtitleTrack track, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<AISubtitleCue>>(Cues);
    }

    private sealed class Storage : IModelStore
    {
        public string Data { get; private set; } = string.Empty;

        public Task<ModelDocument> ReadAsync(CancellationToken cancellationToken)
            => Task.FromResult(Data.Length == 0 ? ModelDocument.Empty : JsonSerializer.Deserialize(Data, ModelJson.Default.ModelDocument)!);

        public Task WriteAsync(ModelDocument document, CancellationToken cancellationToken)
        {
            Data = JsonSerializer.Serialize(document, ModelJson.Default.ModelDocument);
            return Task.CompletedTask;
        }
    }
}
