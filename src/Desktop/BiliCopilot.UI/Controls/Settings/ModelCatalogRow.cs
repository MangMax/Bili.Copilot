// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using static BiliCopilot.UI.Toolkits.ResourceToolkit;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>目录的单行显示内容。查询和选择始终使用原始模型 ID。</summary>
public sealed class ModelCatalogRow
{
    private static readonly Dictionary<ModelAbility, string> Labels = Enum.GetValues<ModelAbility>()
        .Where(flag => flag != ModelAbility.None).ToDictionary(flag => flag, LocalizeAbility);

    internal ModelCatalogRow(ModelDescriptor model, string roles, bool manual)
    {
        Model = model;
        Title = string.IsNullOrWhiteSpace(model.Name) ? model.Id : model.Name;
        var source = manual ? GetLocalizedString(StringNames.ModelSettingsSourceLocal) : string.Empty;
        Subtitle = string.Join(" · ", new[] { roles, source, Title == model.Id ? string.Empty : model.Id }.Where(s => s.Length > 0));
        Context = model.Context is { } tokens ? $"{GetLocalizedString(StringNames.ModelSettingsContext)} {tokens:N0}" : string.Empty;
        Badges = ModelAbilityBadge.For(model);
        Summary = string.Join("、", Badges.Select(b => b.Label));
    }

    public string Title { get; }

    public string Subtitle { get; }

    public IReadOnlyList<ModelAbilityBadge> Badges { get; }

    public Visibility ShowContext => Context.Length == 0 ? Visibility.Collapsed : Visibility.Visible;

    public string Context { get; }

    public string Summary { get; }

    public string Id => Model.Id;

    public Visibility ShowSubtitle => Subtitle.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

    public override string ToString() => $"{Title} {Subtitle} {Summary}";

    internal ModelDescriptor Model { get; }

    internal static IReadOnlyList<ModelAbility> Inputs { get; } = new[]
    {
        ModelAbility.TextIn, ModelAbility.ImageIn, ModelAbility.AudioIn, ModelAbility.VideoIn, ModelAbility.FileIn,
    };

    internal static IReadOnlyList<ModelAbility> Outputs { get; } = new[]
    {
        ModelAbility.TextOut, ModelAbility.ImageOut, ModelAbility.AudioOut, ModelAbility.VideoOut,
        ModelAbility.Speech, ModelAbility.Transcription, ModelAbility.Embeddings, ModelAbility.Rerank,
    };

    internal static IReadOnlyList<ModelAbility> Features { get; } = new[]
    {
        ModelAbility.Tools, ModelAbility.Structured, ModelAbility.Reasoning,
    };

    internal static IReadOnlyList<ModelRole> Roles { get; } = Enum.GetValues<ModelRole>();

    internal static string RoleName(ModelRole role)
        => GetLocalizedString(role switch
        {
            ModelRole.Text => StringNames.ModelSettingsTextRole,
            ModelRole.Image => StringNames.ModelSettingsImageRole,
            ModelRole.Transcription => StringNames.ModelSettingsTranscription,
            ModelRole.Speech => StringNames.ModelSettingsSpeech,
            ModelRole.Video => StringNames.ModelSettingsVideoRole,
            _ => throw new ArgumentOutOfRangeException(nameof(role)),
        });

    internal static string AbilityName(ModelAbility ability) => Labels[ability];

    private static string LocalizeAbility(ModelAbility ability)
        => GetLocalizedString(ability switch
        {
            ModelAbility.TextIn or ModelAbility.TextOut => StringNames.ModelSettingsText,
            ModelAbility.ImageIn or ModelAbility.ImageOut => StringNames.ModelSettingsImage,
            ModelAbility.VideoIn or ModelAbility.VideoOut => StringNames.Video,
            ModelAbility.AudioIn or ModelAbility.AudioOut => StringNames.Audio,
            ModelAbility.FileIn => StringNames.ModelSettingsFile,
            ModelAbility.Tools => StringNames.ModelSettingsToolsLabel,
            ModelAbility.Structured => StringNames.ModelSettingsStructured,
            ModelAbility.Reasoning => StringNames.ModelSettingsReasoning,
            ModelAbility.Speech => StringNames.ModelSettingsSpeech,
            ModelAbility.Transcription => StringNames.ModelSettingsTranscription,
            ModelAbility.Embeddings => StringNames.ModelSettingsVectors,
            ModelAbility.Rerank => StringNames.ModelSettingsRerank,
            _ => throw new ArgumentOutOfRangeException(nameof(ability)),
        });
}
