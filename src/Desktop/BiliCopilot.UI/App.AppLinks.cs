// Copyright (c) Bili Copilot. All rights reserved.

using BiliCopilot.UI.Models.Constants;
using BiliCopilot.UI.Services.AppLinks;
using BiliCopilot.UI.Toolkits;
using BiliCopilot.UI.ViewModels.Core;
using Microsoft.Windows.AppLifecycle;
using Richasy.WinUIKernel.Share.Base;
using System.ComponentModel;

namespace BiliCopilot.UI;

public partial class App
{
    private readonly AppLinkActivationGate _appLinks = new();
    private object? _appLinkRoot;
    private Func<bool>? _appLinkRootIsCurrent;
    private int _appLinkDispatchQueued;

    /// <summary>
    /// 接管一次协议激活。激活原文只在捕获瞬间进入门控，界面唤醒不持有载荷.
    /// </summary>
    internal void CaptureAppLinkActivation(AppActivationArguments arguments)
    {
        if (arguments.Kind != ExtendedActivationKind.Protocol)
        {
            return;
        }

        try
        {
            var address = (arguments.Data as IProtocolActivatedEventArgs)?.Uri?.OriginalString;
            var capture = _appLinks.Capture(address);
            if (capture.SupersededKind is { } previous)
            {
                LogAppLink(previous, "dropped-superseded");
            }

            LogAppLink(capture.Kind, capture.Result);
            if (capture.Result == "pending")
            {
                QueueAppLinkDispatch();
            }
        }
        catch (Exception)
        {
            _appLinks.DropPending();
            LogAppLink("invalid", "failed-capture");
        }
    }

    internal void InitializeAppLinkRouting()
        => this.Get<AppViewModel>().PropertyChanged += OnAppLinkAppChanged;

    internal void QueueAppLinkDispatch()
    {
        if (Interlocked.CompareExchange(ref _appLinkDispatchQueued, 1, 0) != 0)
        {
            return;
        }

        try
        {
            if (_dispatcherQueue.TryEnqueue(DispatchPendingAppLink))
            {
                return;
            }

            LogAppLink("invalid", "failed-dispatch");
        }
        catch (Exception)
        {
            LogAppLink("invalid", "failed-dispatch");
        }

        Volatile.Write(ref _appLinkDispatchQueued, 0);
    }

    internal void BeginAppLinkRoot(object owner, Func<bool> isCurrent)
    {
        _appLinkRoot = owner;
        _appLinkRootIsCurrent = isCurrent;
        _appLinks.BeginRoot(owner);
    }

    internal void CompleteAppLinkNavigation(object owner)
    {
        _appLinks.CompleteNavigation(owner);
        QueueAppLinkDispatch();
    }

    internal void RetireAppLinkRoot(object owner)
    {
        _appLinks.RetireRoot(owner);
        if (!ReferenceEquals(_appLinkRoot, owner))
        {
            return;
        }

        _appLinkRoot = null;
        _appLinkRootIsCurrent = null;
    }

    internal static void DiscardPendingAppLinkForRestart()
    {
        if (Current is not App app || !app._appLinks.DropPending())
        {
            return;
        }

        try
        {
            Serilog.Log.Information("AppLink | result=dropped-restart");
        }
        catch
        {
            // 诊断失败不能改变重启契约.
        }
    }

    private void RefreshAppLinkReadiness()
    {
        try
        {
            var signedIn = GlobalDependencies.Accounts.Current?.Credentials.GetToken() is { UserId: > 0 };
            var app = GlobalDependencies.Kernel?.GetRequiredService<AppViewModel>();
            _appLinks.UpdateReadiness(
                signedIn,
                app?.IsInitialLoading != false,
                app?.IsClosed == true,
                _appLinkRootIsCurrent?.Invoke() == true);
        }
        catch (Exception)
        {
            _appLinks.UpdateReadiness(false, true, false, false);
            LogAppLink("invalid", "failed-context");
        }
    }

    private async void DispatchPendingAppLink()
    {
        try
        {
            if (_appLinks.HasPending)
            {
                ForegroundAppLinkWindow();
            }

            while (true)
            {
                RefreshAppLinkReadiness();
                if (_appLinks.TakePending() is not { } request)
                {
                    break;
                }

                if (!_appLinks.TryConsume(request))
                {
                    LogAppLink(request.Resolution.Kind, "dropped-superseded");
                    continue;
                }

                ForegroundAppLinkWindow();
                if (request.Resolution.Destination is not { } destination)
                {
                    await this.Get<AppViewModel>().ShowTipCommand.ExecuteAsync(
                        (ResourceToolkit.GetLocalizedString(StringNames.AppLinkUnsupported), InfoType.Warning));
                    LogAppLink("unsupported", "notified");
                }
                else
                {
                    await TextLinkNavigator.OpenAsync(
                        this,
                        destination,
                        isStillShown: () => _appLinks.IsCurrent(request),
                        waitForPlayback: false);
                    LogAppLink(request.Resolution.Kind, _appLinks.IsCurrent(request) ? "dispatched" : "dropped-superseded");
                }
            }
        }
        catch (Exception)
        {
            LogAppLink("invalid", "failed-navigation");
        }
        finally
        {
            // 顺序是协议：先把队列标志清零，再读信箱。激活线程的写入在门控锁内完成，
            // 所以任一交错下「新 pending」要么在检查时已可见（此处重排），
            // 要么其入队发生在清零之后（捕获方自行入队）——不存在既不重排也不入队的窗口。
            // 反转这个顺序会重新打开丢失窗口，请勿调整。
            Volatile.Write(ref _appLinkDispatchQueued, 0);
            if (_appLinks.CanDispatchPending)
            {
                QueueAppLinkDispatch();
            }
        }
    }

    private void OnAppLinkAppChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(AppViewModel.IsInitialLoading) or nameof(AppViewModel.IsClosed))
        {
            QueueAppLinkDispatch();
        }
    }

    private static void ForegroundAppLinkWindow()
    {
        try
        {
            RestoreMainWindow();
        }
        catch (Exception)
        {
            LogAppLink("invalid", "failed-foreground");
        }
    }

    private static void LogAppLink(string kind, string result)
    {
        try
        {
            Serilog.Log.Information("AppLink | kind={Kind:l} result={Result:l}", kind, result);
        }
        catch
        {
            // 激活载荷与异常细节不进入诊断.
        }
    }
}
