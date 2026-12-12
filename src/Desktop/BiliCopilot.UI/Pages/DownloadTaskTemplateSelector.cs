// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.ViewModels.Core;

namespace BiliCopilot.UI.Pages;

/// <summary>
/// 下载任务模板选择器：进行中的任务用行式布局，已完成的沿用视频卡片.
/// </summary>
internal sealed partial class DownloadTaskTemplateSelector : DataTemplateSelector
{
    /// <summary>
    /// 进行中任务的行式模板.
    /// </summary>
    public DataTemplate ActiveTemplate { get; set; }

    /// <summary>
    /// 已完成任务的卡片模板.
    /// </summary>
    public DataTemplate CompletedTemplate { get; set; }

    protected override DataTemplate SelectTemplateCore(object item, DependencyObject container)
    {
        if (item is DownloadTaskViewModel { IsComplete: false })
        {
            return ActiveTemplate;
        }

        return CompletedTemplate;
    }
}
