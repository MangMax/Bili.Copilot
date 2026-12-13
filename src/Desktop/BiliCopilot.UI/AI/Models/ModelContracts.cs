// Copyright (c) Bili Copilot. All rights reserved.

using System.Text.Json.Serialization;

namespace BiliCopilot.UI.AI.Models;

public enum ModelProtocol { OpenAI, OpenRouter, Ollama, Magpie, Anthropic, Gemini, AzureOpenAI }

[Flags]
public enum ModelAbility
{
    None = 0,
    TextIn = 1,
    ImageIn = 1 << 1,
    AudioIn = 1 << 2,
    VideoIn = 1 << 3,
    FileIn = 1 << 4,
    TextOut = 1 << 5,
    ImageOut = 1 << 6,
    AudioOut = 1 << 7,
    VideoOut = 1 << 8,
    Speech = 1 << 9,
    Transcription = 1 << 10,
    Tools = 1 << 11,
    Structured = 1 << 12,
    Reasoning = 1 << 13,
    Embeddings = 1 << 14,
    Rerank = 1 << 15,
}

public enum ModelRole { Text, Image, Transcription, Speech, Video }

public sealed record ModelDescriptor(
    string Id,
    ModelAbility Supported,
    ModelAbility Known,
    int? Context = null,
    string? Name = null,
    ModelAbility Conflicts = ModelAbility.None,
    ModelAbility Supplemented = ModelAbility.None,
    bool CatalogBound = false)
{
    // A canonical value keeps descriptor equality stable across store reads.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReasoningLevels { get; init; }
}

public sealed record ModelChoice(Guid ConnectionId, string ModelId)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Effort { get; init; }
}

public sealed record ModelConnection(
    Guid Id,
    string Name,
    ModelProtocol Protocol,
    string Endpoint,
    bool HasKey,
    DateTimeOffset? UpdatedAt,
    IReadOnlyList<ModelDescriptor> Catalog,
    IReadOnlyList<ModelDescriptor> Overrides)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IconData { get; init; }

    [JsonIgnore]
    public IReadOnlyList<ModelDescriptor> Models
    {
        get
        {
            if (Overrides.Count == 0)
            {
                return Catalog;
            }

            // Only explicit manual entries can outlive their discovery. Keep annotations for a model that reappears.
            var ids = Catalog.Select(m => m.Id).ToHashSet(StringComparer.Ordinal);
            return Overrides.Where(m => !m.CatalogBound || ids.Contains(m.Id))
                .Concat(Catalog).DistinctBy(m => m.Id, StringComparer.Ordinal).ToArray();
        }
    }
}

public sealed record ModelState(IReadOnlyList<ModelConnection> Connections, Dictionary<ModelRole, ModelChoice> Defaults);

public sealed record VideoTaskRoute(Guid ConnectionId, string Name, string ModelId, string Endpoint, bool UseTools, long Revision)
{
    public ModelChoice? LocalChoice { get; init; }

    public string? Effort { get; init; }
}

public sealed record VideoTaskInput(string VideoId, string? PartId, string Title, double DurationSeconds);

public sealed record VideoTaskResult(string Summary, IReadOnlyList<VideoChapter> Chapters);

public sealed record VideoChapter(int Seconds, string Title);
