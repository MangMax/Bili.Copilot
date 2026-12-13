// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Accounts;
using BiliCopilot.UI.Forms;
using BiliCopilot.UI.Pages;
using BiliCopilot.UI.Pages.Overlay;
using BiliCopilot.UI.ViewModels.Components;
using BiliCopilot.UI.ViewModels.Core;
using BiliCopilot.UI.ViewModels.View;
using Richasy.WinUIKernel.Share.Base;
using Richasy.WinUIKernel.Share.ViewModels;
using System.ComponentModel;

namespace BiliCopilot.UI.Controls;

/// <summary>
/// 根布局，用于包裹整个应用程序的布局.
/// </summary>
public sealed partial class RootLayout : RootLayoutBase
{
    /// <summary>
    /// 应用视图模型，XAML 中绑定初始加载状态.
    /// </summary>
    private readonly AppViewModel _appViewModel;
    private readonly object _appLinkScope = new();

    /// <summary>
    /// Initializes a new instance of the <see cref="RootLayout"/> class.
    /// </summary>
    public RootLayout()
    {
        _appViewModel = this.Get<AppViewModel>();
        InitializeComponent();
        var owner = AccountSession.Find(this);
        owner?.Bind(MainFrame);
        owner?.Bind(OverlayFrame);
        Loaded += OnListeningRootLoaded;
        Unloaded += OnRootLayoutUnloaded;
    }

    /// <summary>
    /// 获取主标题栏.
    /// </summary>
    /// <returns><see cref="AppTitleBar"/>.</returns>
    public AppTitleBar GetMainTitleBar() => MainTitleBar;

    public void TryFocusSearchBox()
        => SearchBox.Focus(FocusState.Programmatic);

    internal (Type Page, string? Parameter)? RestoreAccountRoute { get; set; }

    internal (Type Page, string? Parameter)? GetAccountRoute() => OverlayFrame.GetCurrentContent() switch
    {
        FavoritesPage => (typeof(FavoritesPage), null),
        ViewLaterPage => (typeof(ViewLaterPage), null),
        HistoryPage => (typeof(HistoryPage), null),
        PgcDetailPage { SeasonId: { } seasonId } => (typeof(PgcDetailPage), seasonId),
        _ => null,
    };

    internal void ReleaseAccountPages()
    {
        DetachListeningEntry();
        ViewModel.TryClearOverlayPages();
        MainFrame.ReleaseAccountPages();
    }

    /// <inheritdoc/>
    protected override void OnControlLoaded()
    {
        ((App)Application.Current).BeginAppLinkRoot(_appLinkScope, IsCurrentAppLinkRoot);
        ViewModel.Initialize(NavView, MainFrame, OverlayFrame);
        if (this.Get<AccountViewModel>() is { MyProfile: not null } account)
        {
            account.UpdateUnreadCommand.Execute(default);
        }
        ViewModel.SetMomentUnread(this.Get<MomentPageViewModel>().HasNewMoments);
        ViewModel.SetAppUpdateUnread(this.Get<AppUpdateViewModel>().HasAvailableUpdate);
        var selectedItem = ViewModel.MenuItems.FirstOrDefault(p => p.IsSelected);
        if (selectedItem is not null)
        {
            NavView.SelectedItem = selectedItem;
            selectedItem.NavigateCommand.Execute(default);
        }

        if (RestoreAccountRoute is { } route)
        {
            RestoreAccountRoute = null;
            ViewModel.NavigateToOver(route.Page, route.Parameter);
        }

        ((App)Application.Current).CompleteAppLinkNavigation(_appLinkScope);
    }

    private bool IsCurrentAppLinkRoot()
        => IsLoaded && XamlRoot is { } root
            && _appViewModel.Windows.OfType<MainWindow>().Any(window => ReferenceEquals(window.Content?.XamlRoot, root));

    private void OnListeningRootLoaded(object sender, RoutedEventArgs args)
    {
        _appViewModel.ListeningSessionChanged -= OnListeningSessionChanged;
        _appViewModel.ListeningSessionChanged += OnListeningSessionChanged;
        OverlayFrame.CurrentContentChanged -= OnListeningSessionChanged;
        OverlayFrame.CurrentContentChanged += OnListeningSessionChanged;
        ViewModel.PropertyChanged -= OnNavigationChanged;
        ViewModel.PropertyChanged += OnNavigationChanged;
        UpdateListeningEntry();
    }

    private void OnRootLayoutUnloaded(object sender, RoutedEventArgs e)
    {
        if (IsLoaded)
        {
            return;
        }

        ((App)Application.Current).RetireAppLinkRoot(_appLinkScope);
        DetachListeningEntry();
    }

    private void DetachListeningEntry()
    {
        _appViewModel.ListeningSessionChanged -= OnListeningSessionChanged;
        OverlayFrame.CurrentContentChanged -= OnListeningSessionChanged;
        ViewModel.PropertyChanged -= OnNavigationChanged;
        ListeningBar.Visibility = Visibility.Collapsed;
        ListeningBar.ViewModel = null;
    }

    private void OnListeningSessionChanged(object? sender, EventArgs args) => UpdateListeningEntry();

    private void OnNavigationChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(NavigationViewModel.IsOverlayOpen))
        {
            UpdateListeningEntry();
        }
    }

    private void UpdateListeningEntry()
    {
        var player = _appViewModel.FindListeningPlayer(AccountSession.Find(this));
        ListeningBar.ViewModel = player is { IsListeningCollapsed: true } ? player : null;
        ListeningBar.Visibility = ListeningBar.ViewModel is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private async void OnOpenListeningWorkspace(object sender, RoutedEventArgs args)
    {
        if (ListeningBar.ViewModel is { IsAudioOnly: true } player)
        {
            await Core.ListeningSession.ShowPlayerAsync(player);
        }
    }

    private void OnNavigationItemLoaded(object sender, RoutedEventArgs args)
    {
        if (sender is not AppNavigationViewItem { Tag: AppNavigationItemViewModel entry } item
            || entry.PageKey != typeof(DownloadPage).FullName || item.InfoBadge is not null)
        {
            return;
        }

        var downloads = this.Get<DownloadPageViewModel>();
        var badge = new InfoBadge();
        // NativeAOT 下 legacy Binding 访问 CLR 视图模型需要 ICustomPropertyProvider，
        // 即使生成也难以保证跨 CCW 可用，这里改用事件驱动的命令式更新.
        void Apply()
        {
            badge.Value = downloads.ActiveDownloadCount;
            badge.Visibility = downloads.HasActiveDownloads ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnDownloadsChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName is nameof(DownloadPageViewModel.ActiveDownloadCount)
                or nameof(DownloadPageViewModel.HasActiveDownloads) or null or "")
            {
                Apply();
            }
        }

        downloads.PropertyChanged += OnDownloadsChanged;
        badge.Unloaded += (_, _) => downloads.PropertyChanged -= OnDownloadsChanged;
        item.InfoBadge = badge;
        Apply();
    }

    private void OnNavViewItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        _ = this;
        var item = args.InvokedItemContainer as AppNavigationViewItem;
        var context = item?.Tag as AppNavigationItemViewModel;
        context?.NavigateCommand.Execute(default);
    }

    private void OnBackRequested(object sender, EventArgs e)
        => ViewModel.Back();

    private void OnFavoriteButtonClick(object sender, EventArgs e)
        => ViewModel.NavigateToOver(typeof(FavoritesPage), default);

    private void OnViewLaterButtonClick(object sender, EventArgs e)
        => ViewModel.NavigateToOver(typeof(ViewLaterPage), default);

    private void OnHistoryButtonClick(object sender, EventArgs e)
        => ViewModel.NavigateToOver(typeof(HistoryPage), default);
}

/// <summary>
/// 根布局基类.
/// </summary>
public abstract class RootLayoutBase : LayoutUserControlBase<NavigationViewModel>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RootLayoutBase"/> class.
    /// </summary>
    protected RootLayoutBase() => ViewModel = this.Get<NavigationViewModel>();
}
