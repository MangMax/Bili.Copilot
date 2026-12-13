// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using System.Net;
using System.Net.Http.Headers;
using static BiliCopilot.UI.AI.Models.ModelAbility;

namespace BiliCopilot.UI.Tests;

public sealed class ModelCatalogClientTests
{
    private const string Token = "catalog-secret";
    private static readonly Uri Endpoint = new("https://service.example/gateway/v1/");

    [Theory]
    [InlineData(ModelProtocol.OpenAI, "Authorization", "Bearer catalog-secret")]
    [InlineData(ModelProtocol.Magpie, "Authorization", "Bearer catalog-secret")]
    [InlineData(ModelProtocol.AzureOpenAI, "api-key", Token)]
    public async Task CompatibleProtocols_OnlySendTheirOwnHeader_AndDoNotGuessFromIds(
        ModelProtocol protocol, string header, string value)
    {
        using var http = CreateClient(request =>
        {
            Assert.Equal("https://service.example/gateway/v1/models", request.RequestUri!.AbsoluteUri);
            Assert.Equal(value, Assert.Single(request.Headers.GetValues(header)));
            Assert.Single(request.Headers);
            return Json("""{"data":[{"id":"audio-vision-tts","object":"model","owned_by":"vendor","created":1}]}""");
        });

        var entries = await new ModelCatalogClient(http).DiscoverAsync(protocol, Endpoint, Token, default);

        Assert.Equal(new ModelDescriptor("audio-vision-tts", None, None), Assert.Single(entries));
        Assert.Empty(http.DefaultRequestHeaders);
    }

    [Fact]
    public async Task OpenRouter_RequestsFullCatalog_AndSeparatesModalitiesFromOperations()
    {
        using var http = CreateClient(request =>
        {
            Assert.Equal("/api/v1/models?output_modalities=all", request.RequestUri!.PathAndQuery);
            Assert.Empty(request.Headers);
            return Json("""
                {"data":[
                    {"id":"provider/edit","name":"Edit","architecture":{"input_modalities":["text","image","file"],
                        "output_modalities":["image"]},"context_length":8192,"supported_parameters":["tools","structured_outputs","reasoning"]},
                    {"id":"provider/audio","architecture":{"input_modalities":["audio","video"],
                        "output_modalities":["audio","video"]},"supported_parameters":[]},
                    {"id":"provider/speech","architecture":{"output_modalities":["speech","transcription","embeddings","rerank"]}}
                ]}
                """);
        });

        var models = await new ModelCatalogClient(http).DiscoverAsync(
            ModelProtocol.OpenRouter, new Uri("https://openrouter.ai/api/v1/"), "", default);

        Assert.Equal(3, models.Count);
        Assert.Equal("Edit", models[0].Name);
        Assert.Equal(8192, models[0].Context);
        Assert.Equal(TextIn | ImageIn | FileIn | ImageOut | Tools | Structured | Reasoning, models[0].Supported);
        Assert.True(models[0].Known.HasFlag(TextOut | VideoIn));
        Assert.Equal(AudioIn | VideoIn | AudioOut | VideoOut, models[1].Supported);
        Assert.True(models[1].Known.HasFlag(Tools));
        Assert.Equal(Speech | Transcription | Embeddings | Rerank, models[2].Supported);
        Assert.False(models[2].Known.HasFlag(Tools));
        Assert.False(models[2].Known.HasFlag(TextIn));
    }

    [Fact]
    public async Task CompatibleExtensions_ParseAvailableFields_KeepMalformedFieldsUnknown()
    {
        using var http = CreateClient(_ => Json("""
            {"data":[
                {"id":"a","input_modalities":["text","pdf"],"output_modalities":["image"],"context_length":0,
                  "capabilities":{"vision":true,"tools":false,"reasoning":null}},
                {"id":"b","modalities":{"input":["video"],"output":["text"]},"max_model_len":10000},
                {"id":"c","architecture":{"input_modalities":null,"output_modalities":[42]},
                 "supported_parameters":{},"context_length":"8192","capabilities":{"tools":"true"}}
            ]}
            """));

        var models = await new ModelCatalogClient(http).DiscoverAsync(ModelProtocol.OpenAI, Endpoint, "", default);

        Assert.Equal(TextIn | FileIn | ImageIn | ImageOut, models[0].Supported);
        Assert.True(models[0].Known.HasFlag(Tools));
        Assert.False(models[0].Known.HasFlag(Reasoning));
        Assert.Null(models[0].Context);
        Assert.Equal(VideoIn | TextOut, models[1].Supported);
        Assert.Equal(10000, models[1].Context);
        Assert.Equal(new ModelDescriptor("c", None, None), models[2]);
    }

    [Fact]
    public async Task Ollama_ListsTagsOnce_AndRetainsModelTags()
    {
        var requests = 0;
        using var http = CreateClient(request =>
        {
            requests++;
            Assert.Equal("/local/api/tags", request.RequestUri!.PathAndQuery);
            Assert.Equal("Bearer " + Token, request.Headers.Authorization!.ToString());
            return Json("""
                {"models":[
                    {"name":"Local","model":"local:latest","details":{"family":"vision"}},
                    {"name":"local:7b","capabilities":["vision","tools","thinking"]}]}
                """);
        });

        var models = await new ModelCatalogClient(http).DiscoverAsync(
            ModelProtocol.Ollama, new Uri("http://localhost:11434/local/"), Token, default);

        Assert.Equal(1, requests);
        Assert.Equal(new ModelDescriptor("local:latest", None, None, Name: "Local"), models[0]);
        Assert.Equal("local:7b", models[1].Id);
        Assert.Equal(ImageIn | Tools | Reasoning, models[1].Supported);
    }

    [Fact]
    public async Task Gemini_EncodesPageToken_KeepsVersionIdAndDoesNotGuessContentModalities()
    {
        var pages = new List<string>();
        using var http = CreateClient(request =>
        {
            Assert.Equal("service.example", request.RequestUri!.Host);
            Assert.Equal(Token, Assert.Single(request.Headers.GetValues("x-goog-api-key")));
            Assert.Null(request.Headers.Authorization);
            pages.Add(request.RequestUri.PathAndQuery);
            return pages.Count == 1
                ? Json("""
                    {"models":[{"name":"models/flash-001","baseModelId":"flash","displayName":"Flash","inputTokenLimit":2048,
                     "supportedGenerationMethods":["generateContent"],"thinking":true}],"nextPageToken":"https://other.example/?a=1&b=+"}
                    """)
                : Json("""
                    {"models":[{"name":"models/flash-001"},{"name":"models/Flash-001","supportedGenerationMethods":["embedContent"]}]}
                    """);
        });

        var models = await new ModelCatalogClient(http).DiscoverAsync(
            ModelProtocol.Gemini, new Uri("https://service.example/v1beta/"), Token, default);

        Assert.Equal("/v1beta/models?pageSize=1000", pages[0]);
        Assert.Equal(pages[0] + "&pageToken=https%3A%2F%2Fother.example%2F%3Fa%3D1%26b%3D%2B", pages[1]);
        Assert.Equal(2, models.Count);
        Assert.Equal(new ModelDescriptor("flash-001", Reasoning, Reasoning | Embeddings, 2048, "Flash"), models[0]);
        Assert.Equal(new ModelDescriptor("Flash-001", Embeddings, Embeddings), models[1]);
    }

    [Fact]
    public async Task Anthropic_UsesLastIdAndNestedCapabilityBooleans()
    {
        var pages = new List<string>();
        using var http = CreateClient(request =>
        {
            pages.Add(request.RequestUri!.PathAndQuery);
            Assert.Equal(Token, Assert.Single(request.Headers.GetValues("x-api-key")));
            Assert.True(request.Headers.Contains("anthropic-version"));
            Assert.Null(request.Headers.Authorization);
            return pages.Count == 1
                ? Json("""
                    {"has_more":true,"last_id":"x/1&x=2","data":[{"id":"x/1&x=2","display_name":"First","max_input_tokens":65536,
                    "capabilities":{"image_input":{"supported":true},"pdf_input":{"supported":false},"structured_outputs":{"supported":true},
                    "thinking":{"supported":true},"server_tools":{"supported":true}}}]}
                    """)
                : Json("""{"has_more":false,"last_id":"next","data":[{"id":"next","capabilities":null}]}""");
        });

        var models = await new ModelCatalogClient(http).DiscoverAsync(ModelProtocol.Anthropic, Endpoint, Token, default);

        Assert.Equal("/gateway/v1/models?limit=1000", pages[0]);
        Assert.Equal(pages[0] + "&after_id=x%2F1%26x%3D2", pages[1]);
        var yes = ImageIn | Structured | Reasoning;
        Assert.Equal(new ModelDescriptor("x/1&x=2", yes, yes | FileIn, 65536, "First"), models[0]);
        Assert.Equal(new ModelDescriptor("next", None, None), models[1]);
    }

    [Theory]
    [InlineData(ModelProtocol.Anthropic, """{"data":[],"has_more":true}""")]
    [InlineData(ModelProtocol.Anthropic, """{"data":[],"has_more":true,"last_id":"loop"}""")]
    [InlineData(ModelProtocol.Gemini, """{"models":[],"nextPageToken":"loop"}""")]
    [InlineData(ModelProtocol.Gemini, """{"models":[],"nextPageToken":"catalog-secret"}""")]
    [InlineData(ModelProtocol.OpenAI, """{"data":[{"id":"org/catalog-secret"}]}""")]
    [InlineData(ModelProtocol.OpenAI, """{"data":[{"id":"x","name":"Bearer catalog-secret"}]}""")]
    [InlineData(ModelProtocol.OpenAI, """{"error":{"message":"catalog-secret"},"data":[]}""")]
    [InlineData(ModelProtocol.OpenAI, """{"data":[{"id":"ok"},{"id":"  "}]}""")]
    [InlineData(ModelProtocol.OpenAI, """{"unexpected":[]}""")]
    [InlineData(ModelProtocol.OpenAI, "<html>catalog-secret</html>")]
    public async Task IncompleteCatalog_DoesNotReturnPartialResults(ModelProtocol protocol, string content)
    {
        var calls = 0;
        using var http = CreateClient(_ =>
        {
            Assert.True(++calls <= 2);
            return Json(content);
        });

        var error = await Assert.ThrowsAsync<InvalidDataException>(
            () => new ModelCatalogClient(http).DiscoverAsync(protocol, Endpoint, Token, default));

        Assert.DoesNotContain(Token, error.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.Redirect)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task PageFailure_DoesNotRetryOrExposeResponseData(HttpStatusCode status)
    {
        var calls = 0;
        using var http = CreateClient(_ =>
        {
            if (++calls == 1)
            {
                return Json("""{"data":[{"id":"ok"}],"has_more":true,"last_id":"ok"}""");
            }

            var response = new HttpResponseMessage(status) { ReasonPhrase = Token, Content = new StringContent(Token) };
            response.Headers.Location = new Uri("https://other.example/");
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            return response;
        });

        var error = await Assert.ThrowsAsync<ModelCatalogHttpException>(
            () => new ModelCatalogClient(http).DiscoverAsync(ModelProtocol.Anthropic, Endpoint, Token, default));

        Assert.Equal(2, calls);
        Assert.Equal(status, error.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(30), error.RetryAfter);
        Assert.DoesNotContain(Token, error.ToString());
    }

    [Fact]
    public async Task Cancellation_StopsBeforeNextPage()
    {
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        using var http = CreateClient(_ =>
        {
            calls++;
            cancellation.Cancel();
            return Json("""{"models":[],"nextPageToken":"more"}""");
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new ModelCatalogClient(http).DiscoverAsync(ModelProtocol.Gemini, Endpoint, Token, cancellation.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task CompareAsync_DownloadsOnlyPublicData_AndMergesExactIdsLocally()
    {
        using var http = CreateClient(request =>
        {
            if (request.RequestUri!.Host == "service.example")
            {
                return Json("""
                    {"data":[{"id":"org/id","name":"Private","context_length":64,"capabilities":{"tools":false,"reasoning":true}},
                       {"id":"org/ID"},{"id":"id"},{"id":"wrong"},{"id":"embedding"}]}
                    """);
            }

            Assert.Equal("https://models.dev/api.json?type=all", request.RequestUri.AbsoluteUri);
            Assert.Empty(request.Headers);
            Assert.Null(request.Content);
            return Json("""
                {"other":{"models":{"id":{"reasoning":true}}},"provider":{"id":"provider","models":{
                    "org/id":{"id":"org/id","tool_call":true,"reasoning":false,"structured_output":true,
                        "modalities":{"input":["image","pdf"],"output":["image"]},"last_updated":"2026-04-30","limit":{"context":100}},
                    "wrong":{"id":"another","tool_call":true},
                    "embedding":{"type":"embedding","modalities":{"input":["text"],"output":["text"]},"limit":{"context":256}}
                }}}
                """);
        });
        var catalog = new ModelCatalogClient(http);
        var models = await catalog.DiscoverAsync(ModelProtocol.OpenAI, Endpoint, Token, default);

        var matches = await catalog.CompareAsync("provider", models, default);

        Assert.Equal(models, matches.Select(x => x.Service));
        var first = matches[0];
        Assert.Equal("2026-04-30", first.LastUpdated);
        Assert.Equal(100, first.Reference!.Context);
        Assert.Equal(64, first.Effective.Context);
        Assert.Equal("Private", first.Effective.Name);
        Assert.Equal(Tools | Reasoning, first.Effective.Conflicts);
        Assert.Equal(Reasoning | ImageIn | FileIn | ImageOut | Structured, first.Effective.Supported);
        Assert.Equal(first.Reference.Known & ~first.Service.Known, first.Effective.Supplemented);
        Assert.All(matches.Skip(1).Take(3), match => Assert.Same(match.Service, match.Effective));
        Assert.Equal(Embeddings | TextIn, matches[4].Effective.Supported);
        Assert.Equal(256, matches[4].Effective.Context);
    }

    [Fact]
    public async Task CredentialsInDefaultHeaders_AreRejectedBeforePublicRequest()
    {
        using var http = CreateClient(_ => throw new InvalidOperationException(Token));
        http.DefaultRequestHeaders.Add("x-api-key", Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => new ModelCatalogClient(http).CompareAsync("provider", [], default));

        Assert.DoesNotContain(Token, error.ToString());
    }

    [Fact]
    public async Task TransportError_DoesNotExposeSensitiveDetails()
    {
        using var http = CreateClient(_ => throw new HttpRequestException(Token));

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => new ModelCatalogClient(http).DiscoverAsync(ModelProtocol.OpenAI, Endpoint, Token, default));

        Assert.DoesNotContain(Token, error.ToString());
    }

    [Theory]
    [InlineData("http://service.example/v1/", Token)]
    [InlineData("https://service.example/v1/?key=catalog-secret", Token)]
    [InlineData("https://catalog-secret@service.example/v1/", Token)]
    [InlineData("https://service.example/v1/", "catalog-secret\nsecond-header")]
    public async Task InvalidEndpointOrCredential_IsRejectedWithoutSending(string endpoint, string key)
    {
        using var http = CreateClient(_ => throw new InvalidOperationException("Unexpected HTTP request."));

        var error = await Assert.ThrowsAsync<ArgumentException>(
            () => new ModelCatalogClient(http).DiscoverAsync(ModelProtocol.OpenAI, new Uri(endpoint), key, default));

        Assert.DoesNotContain(Token, error.ToString());
    }

    [Fact]
    public void ComparingAgain_UpdatesPreviousSupplements_AndRecomputesConflicts()
    {
        var service = new ModelDescriptor("x", Tools, Tools);
        var old = new ModelCatalogMatch(service, new ModelDescriptor("x", ImageIn, Tools | ImageIn), null).Effective;
        Assert.Equal(Tools, old.Conflicts);
        Assert.Equal(ImageIn, old.Supplemented);

        var latest = new ModelCatalogMatch(old, new ModelDescriptor("x", Tools | FileIn, Tools | FileIn), null).Effective;

        Assert.Equal(None, latest.Conflicts);
        Assert.Equal(Tools | FileIn, latest.Supported);
        Assert.Equal(Tools | FileIn, latest.Known);
        Assert.Equal(FileIn, latest.Supplemented);
    }

    private static HttpClient CreateClient(Func<HttpRequestMessage, HttpResponseMessage> send)
        => new(new Handler(send));

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK) { Content = new StringContent(content) };

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.DoesNotContain(Token, request.RequestUri!.AbsoluteUri);
            return Task.FromResult(send(request));
        }
    }
}
