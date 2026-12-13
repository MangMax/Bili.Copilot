// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.AI.Models;
using BiliCopilot.UI.Models.Constants;
using static BiliCopilot.UI.Toolkits.ResourceToolkit;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>只展示有效的支持项。输入和生成使用不同的图形，悬停与读屏提供方向和全名。</summary>
public sealed class ModelAbilityBadge
{
    private ModelAbilityBadge(ModelAbility ability, StringNames section)
    {
        Ability = ability;
        Label = $"{GetLocalizedString(section)} · {ModelCatalogRow.AbilityName(ability)}";
        IsOutput = section == StringNames.Output ? Visibility.Visible : Visibility.Collapsed;
        Glyph = ability switch
        {
            ModelAbility.TextIn => "\uE8D2",
            ModelAbility.ImageIn => "\uE8B9",
            ModelAbility.AudioIn => "\uE720",
            ModelAbility.VideoIn => "\uE714",
            ModelAbility.FileIn => "\uE723",
            ModelAbility.TextOut => "\uE8F2",
            ModelAbility.ImageOut => "\uEB3C",
            ModelAbility.AudioOut => "\uEC4F",
            ModelAbility.VideoOut => "\uE8B2",
            ModelAbility.Speech => "\uE8D6",
            ModelAbility.Transcription => "\uE8BA",
            ModelAbility.Embeddings => "\uE81E",
            ModelAbility.Rerank => "\uE8CB",
            ModelAbility.Tools => "\uE90F",
            ModelAbility.Structured => "\uE943",
            ModelAbility.Reasoning => "\uEA80",
            _ => throw new ArgumentOutOfRangeException(nameof(ability)),
        };
    }

    private static readonly ModelAbilityBadge[] All = [
        .. ModelCatalogRow.Inputs.Select(a => new ModelAbilityBadge(a, StringNames.Input)),
        .. ModelCatalogRow.Outputs.Select(a => new ModelAbilityBadge(a, StringNames.Output)),
        .. ModelCatalogRow.Features.Select(a => new ModelAbilityBadge(a, StringNames.ModelSettingsFunctions)),
    ];

    public string Glyph { get; }

    public string Label { get; }

    public Visibility IsOutput { get; }

    internal ModelAbility Ability { get; }

    internal static ModelAbilityBadge[] For(ModelDescriptor model)
        => All.Where(item => (item.Ability & model.Supported & model.Known) != 0).ToArray();
}
