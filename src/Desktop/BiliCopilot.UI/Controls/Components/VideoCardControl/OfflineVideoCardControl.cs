// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Controls.Components;

public sealed partial class OfflineVideoCardControl : VideoCardControl
{
    public OfflineVideoCardControl() : base(useOnlineMetadata: false)
    {
    }
}
