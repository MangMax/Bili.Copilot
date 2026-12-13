// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.AI.Models;

/// <summary>一次精确匹配的原始声明和按能力合并的结果，服务声明优先。</summary>
public sealed record ModelCatalogMatch(ModelDescriptor Service, ModelDescriptor? Reference, string? LastUpdated)
{
    private ModelAbility ServiceKnown => Service.Known & ~Service.Supplemented;

    public ModelAbility Conflicts => Reference is null
        ? Service.Conflicts
        : (Service.Supported ^ Reference.Supported) & ServiceKnown & Reference.Known;

    public ModelAbility Supplemented => Reference is null
        ? Service.Supplemented
        : Reference.Known & ~ServiceKnown;

    public ModelDescriptor Effective => Reference is null
        ? Service
        : Service with
        {
            Supported = (Service.Supported & ServiceKnown) | (Reference.Supported & Supplemented),
            Known = ServiceKnown | Supplemented,
            Context = Service.Context ?? Reference.Context,
            Name = Service.Name ?? Reference.Name,
            Conflicts = Conflicts,
            Supplemented = Supplemented,
        };
}
