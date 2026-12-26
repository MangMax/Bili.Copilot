// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

internal enum LayoutCycleAction
{
    Ignore,
    ShowRecovery,
    ResetPageAndRestart,
}

internal sealed class LayoutCycleRecovery
{
    public const string RestartArgument = "--layout-recovery";
    private bool _handled;

    public LayoutCycleAction Begin(bool signedIn, IEnumerable<string> arguments, Func<string?> readSavedPage)
    {
        if (_handled)
        {
            return LayoutCycleAction.Ignore;
        }

        // Navigation writes a default page on startup, even after the previous process cleared it.
        _handled = true;
        return signedIn && !arguments.Contains(RestartArgument) && !string.IsNullOrWhiteSpace(readSavedPage())
            ? LayoutCycleAction.ResetPageAndRestart
            : LayoutCycleAction.ShowRecovery;
    }
}
