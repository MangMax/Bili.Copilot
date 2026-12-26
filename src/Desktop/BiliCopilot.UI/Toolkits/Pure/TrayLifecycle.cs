// Copyright (c) Bili Copilot. All rights reserved.

namespace BiliCopilot.UI.Toolkits;

/// <summary>
/// 在 UI 线程协调托盘常驻；窗口、托盘和设置存储由系统边界提供。
/// </summary>
internal sealed partial class TrayLifecycle : IDisposable
{
    private readonly Action<bool> _writeSetting;
    private readonly Func<ITrayIconSession> _createTray;
    private readonly Action _hideWindow;
    private readonly Action _restoreWindow;
    private readonly Action<Exception> _reportFailure;
    private ITrayIconSession? _tray;
    private bool _enabled;
    private bool _disposed;
    private Task? _exitTask;

    public TrayLifecycle(
        Func<bool> readSetting,
        Action<bool> writeSetting,
        Func<ITrayIconSession> createTray,
        Action hideWindow,
        Action restoreWindow,
        Action<Exception> reportFailure)
    {
        _writeSetting = writeSetting;
        _createTray = createTray;
        _hideWindow = hideWindow;
        _restoreWindow = restoreWindow;
        _reportFailure = reportFailure;
        _enabled = readSetting();
        if (_enabled)
        {
            EnsureTray();
        }
    }

    /// <summary>
    /// 是否由用户关闭主窗口而进入托盘，区别于播放引起的隐藏。
    /// </summary>
    public bool IsResident { get; private set; }

    public bool IsExiting => _exitTask is not null;

    /// <summary>
    /// 在调用系统边界前锁定退出状态，重入共享同一个保存和清理任务。
    /// </summary>
    public Task ExitAsync(Func<Task> saveSettings, Func<Task> cleanupPlayers, Action exitApplication)
    {
        if (_exitTask is not null)
        {
            return _exitTask;
        }

        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _exitTask = completion.Task;
        _ = CompleteExitAsync();
        return _exitTask;

        async Task CompleteExitAsync()
        {
            try
            {
                await TryCompleteAsync(saveSettings);
                await TryCompleteAsync(cleanupPlayers);
                await TryCompleteAsync(() =>
                {
                    Dispose();
                    return Task.CompletedTask;
                });
                exitApplication();
                completion.SetResult();
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        }
    }

    private async Task TryCompleteAsync(Func<Task> operation)
    {
        try
        {
            await operation();
        }
        catch (Exception ex)
        {
            _reportFailure(ex);
        }
    }

    /// <summary>
    /// 保留播放隐藏/集成窗口的原有行为，但主动驻留时不恢复或关闭主窗口。
    /// </summary>
    public async Task ClosePlayerAsync(
        bool hideMainWindowOnPlay,
        bool useIntegrationOperation,
        bool hasOtherVisiblePlayer,
        bool mainWindowVisible,
        Action restoreMainWindow,
        Func<Task> cleanupPlayer,
        Action closeMainWindow)
    {
        if (!_disposed && !IsExiting && !IsResident
            && ((hideMainWindowOnPlay && !useIntegrationOperation)
                || (!hasOtherVisiblePlayer && !mainWindowVisible && !(hideMainWindowOnPlay && useIntegrationOperation))))
        {
            restoreMainWindow();
        }

        await cleanupPlayer();
        if (!_disposed && !IsExiting && !IsResident && useIntegrationOperation)
        {
            closeMainWindow();
        }
    }

    /// <summary>
    /// 保存选择并立即启停托盘；禁用时先恢复主动驻留的窗口。
    /// </summary>
    public void SetEnabled(bool enabled)
    {
        if (_disposed || IsExiting)
        {
            return;
        }

        _writeSetting(enabled);
        _enabled = enabled;
        if (enabled)
        {
            EnsureTray();
        }
        else
        {
            if (IsResident)
            {
                Restore();
            }

            ReleaseTray();
        }
    }

    /// <summary>
    /// 托盘点击、菜单和第二实例激活共用的恢复入口。
    /// </summary>
    public void Restore()
    {
        if (_disposed || IsExiting)
        {
            return;
        }

        IsResident = false;
        _restoreWindow();
    }

    /// <summary>
    /// 处理主窗口关闭。返回 true 时调用方须取消原生关闭；托盘失败也取消关闭，保留窗口。
    /// 返回 false 时继续原有非托盘关闭流程。
    /// </summary>
    public bool HandleClose()
    {
        if (IsExiting)
        {
            return true;
        }

        if (_disposed || !_enabled)
        {
            return false;
        }

        if (!EnsureTray())
        {
            Restore();
            return true;
        }

        IsResident = true;
        _hideWindow();
        return true;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _disposed = true;
        IsResident = false;
        ReleaseTray();
    }

    private bool EnsureTray()
    {
        try
        {
            if (_tray is { IsCreated: false })
            {
                ReleaseTray();
            }

            if (_tray is null)
            {
                _tray = _createTray();
                _tray.HealthChanged += OnTrayHealthChanged;
            }

            if (!_tray.IsCreated)
            {
                ReleaseTray();
                throw new InvalidOperationException("The notification area did not create the tray icon.");
            }

            return true;
        }
        catch (Exception ex)
        {
            _reportFailure(ex);
            return false;
        }
    }

    private void ReleaseTray()
    {
        var tray = _tray;
        _tray = null;
        if (tray is not null)
        {
            tray.HealthChanged -= OnTrayHealthChanged;
            tray.Dispose();
        }
    }

    private void OnTrayHealthChanged(object? sender, EventArgs e)
    {
        if (_disposed || IsExiting || !_enabled || !ReferenceEquals(sender, _tray) || _tray is not { IsCreated: false })
        {
            return;
        }

        // Keep the session alive until the native message has returned. A later close
        // retries with a fresh session; another Shell restart can also recover this one.
        _reportFailure(new InvalidOperationException("The notification area failed to recreate the tray icon after TaskbarCreated."));
        Restore();
    }
}
