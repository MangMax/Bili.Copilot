// Copyright (c) Richasy. All rights reserved.

using Microsoft.UI.Dispatching;
using System.Collections.Concurrent;
using Windows.Foundation.Diagnostics;

namespace Richasy.Danmaku;

/// <summary>
/// 游戏循环线程实现 - 为 DirectX 渲染提供专用的线程和调度器.
/// </summary>
internal sealed class GameLoopThread : IGameLoopThread, IDisposable
{
    /// <summary>
    /// 待处理的操作.
    /// </summary>
    private sealed class PendingAction
    {
        public Action Action { get; set; }

        public TaskCompletionSource<bool> CompletionSource { get; set; }
    }

    private readonly IGameLoopClient _client;

    private readonly object _lock = new object();

    private readonly ManualResetEventSlim _startedEvent = new ManualResetEventSlim(initialState: false);

    private readonly ManualResetEventSlim _shutdownEvent = new ManualResetEventSlim(initialState: false);

    private readonly ManualResetEventSlim _dispatcherStartedEvent = new ManualResetEventSlim(initialState: false);

    private readonly ManualResetEventSlim _dispatcherStoppedEvent = new ManualResetEventSlim(initialState: false);

    private readonly ConcurrentQueue<PendingAction> _pendingActions = new ConcurrentQueue<PendingAction>();

    private DispatcherQueueController _dispatcherQueueController;

    private DispatcherQueue _dispatcherQueue;

    private readonly Thread _thread;

    private volatile bool _startDispatcher;

    private volatile bool _dispatcherStarted;

    private volatile bool _shutdownRequested;

    private volatile bool _isDisposed;

    public GameLoopThread(object swapChainPanel, IGameLoopClient client)
    {
        _client = client ?? throw new ArgumentNullException("client");
        _thread = new Thread(ThreadMain)
        {
            Name = "DanmakuGameLoopThread",
            IsBackground = true,
            Priority = ThreadPriority.Normal,
        };
        _thread.Start(swapChainPanel);
        _startedEvent.Wait();
    }

    public void StartDispatcher()
    {
        lock (_lock)
        {
            if (_isDisposed || _shutdownRequested)
            {
                return;
            }

            _startDispatcher = true;
            _dispatcherStoppedEvent.Reset();
            Monitor.PulseAll(_lock);
        }

        _dispatcherStartedEvent.Wait();
    }

    public void StopDispatcher()
    {
        lock (_lock)
        {
            if (_isDisposed || !_startDispatcher)
            {
                return;
            }

            _startDispatcher = false;
            if (_dispatcherStarted)
            {
                _ = _dispatcherQueue != null;
            }

            Monitor.PulseAll(_lock);
        }

        _dispatcherStoppedEvent.Wait();
    }

    public Task RunAsync(Action action)
    {
        if (_isDisposed)
        {
            return Task.CompletedTask;
        }

        TaskCompletionSource<bool> tcs = new TaskCompletionSource<bool>();
        PendingAction item = new PendingAction
        {
            Action = action,
            CompletionSource = tcs,
        };
        lock (_lock)
        {
            if (_startDispatcher && _dispatcherQueue != null)
            {
                _dispatcherQueue.TryEnqueue(DispatcherQueuePriority.Normal, () =>
                {
                    try
                    {
                        action?.Invoke();
                        tcs.TrySetResult(result: true);
                    }
                    catch (Exception exception)
                    {
                        tcs.TrySetException(exception);
                    }
                });
            }
            else
            {
                _pendingActions.Enqueue(item);
                Monitor.PulseAll(_lock);
            }
        }

        return tcs.Task;
    }

    public bool HasThreadAccess()
    {
        if (_isDisposed || _dispatcherQueue == null)
        {
            return false;
        }

        return _dispatcherQueue.HasThreadAccess;
    }

    public void Dispose()
    {
        if (!_isDisposed)
        {
            lock (_lock)
            {
                _isDisposed = true;
                _shutdownRequested = true;
                Monitor.PulseAll(_lock);
            }

            _shutdownEvent.Wait(TimeSpan.FromSeconds(5L));
            _startedEvent?.Dispose();
            _shutdownEvent?.Dispose();
            _dispatcherStartedEvent?.Dispose();
            _dispatcherStoppedEvent?.Dispose();
        }
    }

    private void ThreadMain(object state)
    {
        try
        {
            _dispatcherQueueController = DispatcherQueueController.CreateOnDedicatedThread();
            _dispatcherQueue = _dispatcherQueueController.DispatcherQueue;
            _client.OnGameLoopStarting();
            _startedEvent.Set();
            while (!_shutdownRequested)
            {
                lock (_lock)
                {
                    while (!_shutdownRequested && _pendingActions.IsEmpty && !_startDispatcher)
                    {
                        Monitor.Wait(_lock);
                    }

                    if (_shutdownRequested)
                    {
                        break;
                    }

                    if (!_pendingActions.IsEmpty)
                    {
                        ProcessPendingActions();
                    }

                    if (_startDispatcher && !_dispatcherStarted)
                    {
                        _dispatcherStarted = true;
                        _dispatcherStartedEvent.Set();
                    }
                }

                if (!_dispatcherStarted)
                {
                    continue;
                }

                try
                {
                    while (_startDispatcher && !_shutdownRequested)
                    {
                        Thread.Sleep(1);
                    }
                }
                finally
                {
                    lock (_lock)
                    {
                        _dispatcherStarted = false;
                        _dispatcherStoppedEvent.Set();
                    }
                }
            }

            CancelPendingActions();
            if (_dispatcherQueueController != null)
            {
                try
                {
                    WindowsRuntimeSystemExtensions.AsTask(_dispatcherQueueController.ShutdownQueueAsync()).Wait(TimeSpan.FromSeconds(2L));
                }
                catch
                {
                }
            }

            _client.OnGameLoopStopped();
        }
        catch (Exception ex)
        {
            Logger.Log("GameLoopThread error: " + ex.Message);
        }
        finally
        {
            _shutdownEvent.Set();
        }
    }

    private void ProcessPendingActions()
    {
        while (_pendingActions.TryDequeue(out PendingAction result))
        {
            try
            {
                result.Action?.Invoke();
                result.CompletionSource?.TrySetResult(result: true);
            }
            catch (Exception exception)
            {
                result.CompletionSource?.TrySetException(exception);
            }
        }
    }

    private void CancelPendingActions()
    {
        while (_pendingActions.TryDequeue(out PendingAction result))
        {
            result.CompletionSource?.TrySetCanceled();
        }
    }
}
