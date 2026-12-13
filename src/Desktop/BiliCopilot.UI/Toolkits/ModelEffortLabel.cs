// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;

namespace BiliCopilot.UI.Toolkits;

internal static class ModelEffortLabel
{
    internal static string Suffix(string? level) => level is null ? string.Empty : $" · {Name(level)}";

    internal static string Name(string? level) => ResourceToolkit.GetLocalizedString(level switch
    {
        "none" => StringNames.ModelEffortNone,
        "minimal" => StringNames.ModelEffortMinimal,
        "low" => StringNames.ModelEffortLow,
        "medium" => StringNames.ModelEffortMedium,
        "high" => StringNames.ModelEffortHigh,
        "xhigh" => StringNames.ModelEffortExtra,
        "max" => StringNames.ModelEffortMax,
        "ultra" => StringNames.ModelEffortUltra,
        _ => StringNames.ModelEffortDefault,
    });
}
