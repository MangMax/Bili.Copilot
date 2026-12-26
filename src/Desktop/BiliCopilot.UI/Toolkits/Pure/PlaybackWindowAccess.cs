// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

internal readonly record struct PlaybackWindowAccess(bool IsVisible, bool IsListening, bool Integrated)
{
    public bool ShouldCloseOnAccountSwitch(object? owner, object previousAccount)
        => ReferenceEquals(owner, previousAccount) && (!Integrated || (IsListening && !IsVisible));
}
