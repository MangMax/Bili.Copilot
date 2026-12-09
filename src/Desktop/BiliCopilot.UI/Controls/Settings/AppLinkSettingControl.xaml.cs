// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Services.AppLinks;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.UI.Xaml.Automation.Peers;
using Richasy.WinUIKernel.Share.Base;
using Windows.System;

namespace BiliCopilot.UI.Controls.Settings;

/// <summary>
/// 显示 Windows 把 bilibili 链接交给哪个程序，并打开修改此项的 Windows 页面.
/// </summary>
public sealed partial class AppLinkSettingControl : SettingsPageControlBase
{
    // 在第一个答案到来前占住一行的高度，使下方的卡片不随之移动.
    private const string EmptyLine = "\u200B";

    // 上一个答案比页面存活更久，再次访问时从它开始而不是空行.
    private static AppLinkDefaultStatus? _lastStatus;

    private readonly WindowsAppLinkAssociationSource _source = new();
    private Window? _window;
    private bool _windowWasInactive;
    private bool _opening;
    private int _refreshVersion;

    /// <summary>
    /// Initializes a new instance of the <see cref="AppLinkSettingControl"/> class.
    /// </summary>
    public AppLinkSettingControl()
    {
        InitializeComponent();
        StatusText.Text = _lastStatus is { } known ? Describe(known) : EmptyLine;

        // 基类在首次卸载后停止监听；这张卡片需要在每次访问时刷新.
        Loaded += OnCardLoaded;
        Unloaded += OnCardUnloaded;
    }

    private static string Describe(AppLinkDefaultStatus status)
        => status.State switch
        {
            AppLinkDefaultState.ThisApp => ResourceToolkit.GetLocalizedString(StringNames.AppLinkDefaultThisApp),
            AppLinkDefaultState.OtherApp when status.OtherAppName is { } name
                => ResourceToolkit.GetLocalizedString(StringNames.AppLinkDefaultOtherApp).Replace("{0}", name, StringComparison.Ordinal),
            AppLinkDefaultState.OtherApp => ResourceToolkit.GetLocalizedString(StringNames.AppLinkDefaultOtherAppUnnamed),
            AppLinkDefaultState.RegisteredOnly => ResourceToolkit.GetLocalizedString(StringNames.AppLinkDefaultRegisteredOnly),
            _ => ResourceToolkit.GetLocalizedString(StringNames.AppLinkDefaultUnknown),
        };

    private void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        DetachWindow();
        _window = FindHostWindow();
        if (_window is not null)
        {
            _window.Activated += OnWindowActivated;
        }

        _ = RefreshStatusAsync();
    }

    private void OnCardUnloaded(object sender, RoutedEventArgs e)
    {
        DetachWindow();
        _refreshVersion++; // 仍在运行的查询属于一张不再显示的卡片.
    }

    // 用户在 Windows 设置里修改默认程序，因此在他们返回时重新读取答案.
    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            _windowWasInactive = true;
            return;
        }

        if (!_windowWasInactive)
        {
            return;
        }

        _windowWasInactive = false;
        _ = RefreshStatusAsync();
    }

    private Window? FindHostWindow()
    {
        try
        {
            var app = this.Get<AppViewModel>();
            var root = XamlRoot;
            return app.Windows.Find(window => root is not null && Equals(window.Content?.XamlRoot, root)) ?? app.ActivatedWindow;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private void DetachWindow()
    {
        if (_window is not null)
        {
            _window.Activated -= OnWindowActivated;
        }

        _window = null;
        _windowWasInactive = false;
    }

    private async Task RefreshStatusAsync()
    {
        var version = ++_refreshVersion;
        var source = _source;
        var status = await Task.Run(() => AppLinkDefaultApp.QueryAsync(source));
        if (version != _refreshVersion || !IsLoaded)
        {
            return;
        }

        var changed = _lastStatus is { } previous && previous != status;
        _lastStatus = status;
        var text = Describe(status);
        if (StatusText.Text == text)
        {
            return;
        }

        StatusText.Text = text;

        // 屏幕阅读器只播报真正的变化，比如从 Windows 设置返回之后.
        if (changed)
        {
            FrameworkElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
    }

    private async void OnOpenDefaultAppsButtonClick(object sender, RoutedEventArgs e)
    {
        if (_opening)
        {
            return;
        }

        _opening = true;
        try
        {
            var addresses = AppLinkDefaultApp.BuildSettingsUris(AppLinkDefaultApp.TryGetOwnAppUserModelId(_source), Environment.OSVersion.Version);
            var opened = await AppLinkDefaultApp.OpenSettingsAsync(addresses, static address => Launcher.LaunchUriAsync(address).AsTask());
            if (opened is null)
            {
                this.Get<AppViewModel>().ShowTipCommand.Execute((ResourceToolkit.GetLocalizedString(StringNames.AppLinkDefaultOpenSettingsFailed), InfoType.Error));
            }
        }
        finally
        {
            _opening = false;
        }
    }
}
