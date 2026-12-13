// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.AI;
using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Services.AI;
using System.Text.Json.Nodes;

namespace BiliCopilot.UI.Tests;

public sealed partial class ModelWorkspaceTests
{
    [Fact]
    public async Task CatalogLevelsPersistAndLocalChoiceDoesNotChangeDefault()
    {
        using var http = new HttpClient(new Handler((_, _) => Task.FromResult(Json("""
            {"data":[
              {"id":"a","modalities":{"input":["text"],"output":["text"]},"reasoning_levels":["low","max","bad","HIGH","low"]},
              {"id":"b","modalities":{"input":["text"],"output":["text"]},"supported_reasoning_levels":[{"effort":"medium"},{"effort":"xhigh"}]},
              {"id":"c","modalities":{"input":["text"],"output":["text"]},"reasoning":false}
            ]}
            """))));
        using var workspace = new ModelWorkspace(new Storage(), new(http));
        var connection = Assert.Single((await workspace.SaveAsync(null, "demo", ModelProtocol.OpenAI, "https://unit.invalid", Secret, true)).Connections);
        var id = connection.Id;
        Assert.Equal(["low", "high", "max"], ReasoningOptions.For(connection, connection.Models[0]));
        Assert.Equal(["medium", "xhigh"], ReasoningOptions.For(connection, connection.Models[1]));
        Assert.Empty(ReasoningOptions.For(connection, connection.Models[2]));
        await workspace.SetDefaultAsync(ModelRole.Text, id, "a", "max");
        var route = (await workspace.ResolveAsync(default))!.Value.Route;
        Assert.Equal("max", route.Effort);
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.SetDefaultAsync(ModelRole.Text, id, "a", "medium"));
        var local = new ModelChoice(id, "b") { Effort = "xhigh" };
        var selected = (await workspace.ResolveAsync(default, local))!.Value.Route;
        Assert.Equal(local, selected.LocalChoice);
        Assert.Equal("b", selected.ModelId);
        Assert.Equal("xhigh", selected.Effort);
        Assert.Equal(route, (await workspace.ResolveAsync(default))!.Value.Route);
        Assert.Null(await workspace.ResolveAsync(default, new(id, "gone")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => workspace.ResolveAsync(default, new(id, "c") { Effort = "high" }));
        await workspace.SetDefaultAsync(ModelRole.Text, id, "a", "high");
        Assert.False(workspace.IsCurrent(route));
        Assert.NotEqual(route, (await workspace.ResolveAsync(default))!.Value.Route);
    }

    [Fact]
    public async Task LocalRouteUsesOnlyItsOwnServiceAndStopsWhenThatServiceChanges()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var original = await ChooseAsync(workspace);
        var saved = await workspace.SaveAsync(null, "second", ModelProtocol.OpenAI, "https://second.invalid", "second-key", false);
        var id = saved.Connections.Single(c => c.Name == "second").Id;
        const ModelAbility capabilities = Text | ModelAbility.Reasoning;
        await workspace.SetModelAsync(id, new(original.ModelId, capabilities, capabilities));
        var local = new ModelChoice(id, original.ModelId) { Effort = "low" };
        var route = (await workspace.ResolveAsync(default, local))!.Value.Route;
        var calls = 0;
        var agent = new VideoTaskAgent(() => new Handler((request, _) =>
        {
            calls++;
            Assert.Equal("second.invalid", request.RequestUri!.Host);
            Assert.Equal("second-key", request.Headers.Authorization!.Parameter);
            return Task.FromResult(Response("ok"));
        }));
        var client = new WorkspaceChatClient(workspace, agent, () => false);
        var snapshot = await client.ReadAsync(route);
        Assert.Equal("ok", await client.CompleteAsync(snapshot, "question", null));
        await workspace.ResetModelAsync(id, original.ModelId);
        Assert.False(workspace.IsCurrent(route));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.CompleteAsync(snapshot, "question", null));
        Assert.Equal(1, calls);
        Assert.Equal(original, (await workspace.ResolveAsync(default))!.Value.Route);
    }

    [Fact]
    public async Task RemovingManualDefaultClearsItsReasoningChoice()
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var route = await ChooseAsync(workspace);
        const ModelAbility capabilities = Text | ModelAbility.Reasoning;
        await workspace.SetModelAsync(route.ConnectionId, new(route.ModelId, capabilities, capabilities));
        await workspace.SetDefaultAsync(ModelRole.Text, route.ConnectionId, route.ModelId, "medium");
        Assert.Equal("medium", (await workspace.ResolveAsync(default))!.Value.Route.Effort);
        var state = await workspace.ResetModelAsync(route.ConnectionId, route.ModelId);
        Assert.False(state.Defaults.ContainsKey(ModelRole.Text));
        Assert.Null(await workspace.ResolveAsync(default));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalModelAndEffortAreSentOnAllVideoTaskTurns(bool chapters)
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var original = await ChooseAsync(workspace);
        var capabilities = Text | ModelAbility.Tools | ModelAbility.Reasoning;
        await workspace.SetModelAsync(original.ConnectionId, new("alternate", capabilities, capabilities) { ReasoningLevels = "low,high,max" });
        var calls = 0;
        var service = CreateService(workspace, (_, data) =>
        {
            var body = JsonNode.Parse(data)!;
            Assert.Equal("alternate", (string?)body["model"]);
            Assert.Equal("max", (string?)body["reasoning_effort"]);
            return ++calls == 1 ? Tool("read_cues") : Response("""{"summary":"summary","chapters":[{"cue":0,"title":"Intro"}]}""");
        });
        var local = new ModelChoice(original.ConnectionId, "alternate") { Effort = "max" };
        var route = await service.GetRouteAsync(localChoice: local);
        await service.RunAsync(route!, Input, chapters, default);
        Assert.Equal(2, calls);
        Assert.Equal(original, await service.GetRouteAsync());
    }

    [Theory]
    [InlineData(ModelProtocol.Anthropic, "claude")]
    [InlineData(ModelProtocol.Gemini, "gemini-3-flash")]
    [InlineData(ModelProtocol.Gemini, "gemini-2.5-pro")]
    [InlineData(ModelProtocol.OpenAI, "auto/deepseek")]
    public async Task TemporaryChatChoiceUsesProtocolSpecificEffort(ModelProtocol protocol, string model)
    {
        using var workspace = new ModelWorkspace(new Storage(), null!);
        var original = await ChooseAsync(workspace, false, protocol);
        const ModelAbility capabilities = Text | ModelAbility.Reasoning;
        await workspace.SetModelAsync(original.ConnectionId, new(model, capabilities, capabilities));
        var local = new ModelChoice(original.ConnectionId, model) { Effort = "high" };
        var route = (await workspace.ResolveAsync(default, local))!.Value.Route;
        var agent = new VideoTaskAgent(() => new Handler(async (request, token) =>
        {
            var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            if (protocol == ModelProtocol.OpenAI)
            {
                Assert.Equal(model, (string?)body["model"]);
                Assert.Equal("high", (string?)body["reasoning_effort"]);
                return Response("answer");
            }

            Assert.Null(body["reasoning_effort"]);
            if (protocol == ModelProtocol.Anthropic)
            {
                Assert.Equal("high", (string?)body["output_config"]!["effort"]);
            }
            else if (model == "gemini-2.5-pro")
            {
                Assert.Equal(8192, (int)body["generationConfig"]!["thinkingConfig"]!["thinkingBudget"]!);
            }
            else
            {
                Assert.Equal("HIGH", (string?)body["generationConfig"]!["thinkingConfig"]!["thinkingLevel"]);
            }

            return NativeAnswer(protocol, "answer");
        }));
        var client = new WorkspaceChatClient(workspace, agent, () => false);
        Assert.Equal("answer", await client.CompleteAsync(await client.ReadAsync(route), "question", null));
    }
}
