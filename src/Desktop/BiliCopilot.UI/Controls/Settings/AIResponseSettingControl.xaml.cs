// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.Toolkits;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>
/// AI 响应设置.
/// </summary>
public sealed partial class AIResponseSettingControl : SettingsPageControlBase
{
    /// <summary>
    /// Initializes a new instance of the <see cref="AIResponseSettingControl"/> class.
    /// </summary>
    public AIResponseSettingControl()
    {
        Consent = AccountSession.Find(this)?.ListeningSongConsent;
        InitializeComponent();
    }

    private ListeningSongConsent? Consent { get; }
}
