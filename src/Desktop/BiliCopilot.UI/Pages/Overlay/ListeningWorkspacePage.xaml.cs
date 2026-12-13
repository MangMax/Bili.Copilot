// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.Controls.Core;
using BiliCopilot.UI.ViewModels.Core;

namespace BiliCopilot.UI.Pages.Overlay;

public sealed partial class ListeningWorkspacePage : PlayerControlBase
{
    private readonly AppViewModel _app;
    private readonly NavigationViewModel _navigation;

    public ListeningWorkspacePage()
    {
        // Resolve the account-scoped owner while OverlayFrame is constructing the page.
        // The ambient account is no longer available when Loaded runs.
        _navigation = this.Get<NavigationViewModel>();
        _app = this.Get<AppViewModel>();
        InitializeComponent();
        Workspace.CloseRequested += () => _navigation.Back();
        Loaded += OnWorkspaceLoaded;
        Unloaded += OnWorkspaceUnloaded;
    }

    private void OnWorkspaceLoaded(object sender, RoutedEventArgs args)
    {
        _app.ListeningSessionChanged -= OnListeningSessionChanged;
        _app.ListeningSessionChanged += OnListeningSessionChanged;
        UpdateListeningSession();
    }

    private void OnWorkspaceUnloaded(object sender, RoutedEventArgs args)
    {
        if (IsLoaded)
        {
            return;
        }

        _app.ListeningSessionChanged -= OnListeningSessionChanged;
        ViewModel = null;
    }

    private void OnListeningSessionChanged(object? sender, EventArgs e)
        => UpdateListeningSession();

    private void UpdateListeningSession()
        => ViewModel = _app.FindListeningPlayer(AccountSession.Find(this));

    private void OnCloseListeningWorkspace(object sender, RoutedEventArgs e)
        => _navigation.Back();
}
