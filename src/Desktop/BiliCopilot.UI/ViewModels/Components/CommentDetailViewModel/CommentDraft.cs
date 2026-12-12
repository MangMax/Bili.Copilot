// Copyright (c) Bili Copilot. All rights reserved.

using CommunityToolkit.Mvvm.ComponentModel;

namespace BiliCopilot.UI.ViewModels.Components;

public sealed partial class CommentDraft : ObservableObject
{
    [ObservableProperty]
    public partial string Text { get; set; } = string.Empty;

    internal long Revision { get; private set; }

    internal void TargetChanged() => Revision++;

    partial void OnTextChanged(string value) => Revision++;

    internal bool Confirm(long revision)
    {
        if (revision != Revision)
        {
            return false;
        }

        Text = string.Empty;
        return true;
    }
}
