// Copyright (c) Richasy. All rights reserved.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Richasy.Danmaku;

internal sealed class CoreResourceOwner
{
    private readonly CoreResourceHost host;

    private readonly ICoreSurfaceBinding binding;

    private readonly Func<ICoreOwnedSurface> factory;

    private readonly object admission = new object();

    private readonly AutoResetEvent wake = new AutoResetEvent(initialState: false);

    private readonly TaskCompletionSource retirement = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    private CoreSurfaceSize size;

    private bool closed;

    private bool exited;

    private readonly ConcurrentQueue<Action> acknowledgements = new ConcurrentQueue<Action>();

    private volatile bool attachSent;

    private bool attached;

    private bool detachSent;

    private volatile bool leaseReturned;

    private bool hasLease;

    private ICoreOwnedSurface surface;

    private bool uiAttempted;

    private bool uiDetached;

    private readonly Guid instance = Guid.NewGuid();

    private long scene;

    private long intent;

    private long epoch;

    private long sizeRevision;

    private long appliedSizeRevision;

    private readonly Queue<(CoreResourceStamp stamp, TaskCompletionSource<CoreResourceOutcome> receipt, Action<ICoreOwnedSurface> operation)> frames = new Queue<(CoreResourceStamp, TaskCompletionSource<CoreResourceOutcome>, Action<ICoreOwnedSurface>)>();

    private long appliedScene = -1L;

    private readonly TaskCompletionSource ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    internal Task Ready => ready.Task;

    internal Task Retirement => retirement.Task;

    internal Exception Error { get; private set; }

    private bool Closed
    {
        get
        {
            lock (admission)
            {
                return closed;
            }
        }
    }

    internal CoreResourceStamp Capture()
    {
        lock (admission)
        {
            return new CoreResourceStamp(instance, scene, intent, epoch);
        }
    }

    private CoreResourceOutcome? Invalid(CoreResourceStamp stamp)
    {
        if (Error == null)
        {
            if (!closed)
            {
                if (!(stamp.Instance != instance) && stamp.Scene == scene && stamp.Intent == intent && stamp.Epoch == epoch && epoch != 0L && sizeRevision == appliedSizeRevision)
                {
                    return null;
                }

                return CoreResourceOutcome.Superseded;
            }

            return CoreResourceOutcome.Closed;
        }

        return CoreResourceOutcome.Faulted;
    }

    internal Task<CoreResourceOutcome> SubmitAsync(CoreResourceStamp stamp)
    {
        return EnqueueAsync(stamp, null);
    }

    internal Task<CoreResourceOutcome> ExecuteAsync(CoreResourceStamp stamp, Action<ICoreOwnedSurface> operation)
    {
        return EnqueueAsync(stamp, operation ?? throw new ArgumentNullException("operation"));
    }

    private Task<CoreResourceOutcome> EnqueueAsync(CoreResourceStamp stamp, Action<ICoreOwnedSurface> operation)
    {
        lock (admission)
        {
            CoreResourceOutcome? invalid = Invalid(stamp);
            if (invalid.HasValue)
            {
                return Task.FromResult(invalid.GetValueOrDefault());
            }

            var receipt = new TaskCompletionSource<CoreResourceOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
            frames.Enqueue((stamp, receipt, operation));
            wake.Set();
            return receipt.Task;
        }
    }

    internal async Task<CoreResourceOutcome> RenderAsync(CoreResourceStamp stamp, Func<CoreResourceOutcome?> current, Action<ICoreOwnedSurface> prepare)
    {
        CoreResourceOutcome? rejected = null;
        CoreResourceOutcome? rejectedBefore = InvalidExecution();
        if (rejectedBefore.HasValue)
        {
            return rejectedBefore.GetValueOrDefault();
        }

        CoreResourceOutcome executed = await ExecuteAsync(stamp, (ICoreOwnedSurface target) =>
        {
            rejected = InvalidExecution();
            if (!rejected.HasValue)
            {
                prepare(target);
                rejected = InvalidExecution();
                if (!rejected.HasValue)
                {
                    target.Prepare();
                    rejected = InvalidExecution();
                    if (!rejected.HasValue)
                    {
                        target.Present();
                        rejected = InvalidExecution();
                    }
                }
            }
        }).ConfigureAwait(continueOnCapturedContext: false);
        return executed == CoreResourceOutcome.Applied ? rejected ?? executed : executed;

        CoreResourceOutcome? InvalidExecution()
        {
            lock (admission)
            {
                CoreResourceOutcome? invalid = Invalid(stamp);
                if (invalid.HasValue)
                {
                    return invalid.GetValueOrDefault();
                }
            }

            return current();
        }
    }

    internal void PublishScene(long revision)
    {
        lock (admission)
        {
            if (!closed && revision > scene)
            {
                scene = revision;
                wake.Set();
            }
        }
    }

    internal void PublishIntent(long revision)
    {
        lock (admission)
        {
            if (!closed && revision > intent)
            {
                intent = revision;
                wake.Set();
            }
        }
    }

    internal void RetryExactDetach()
    {
        if (Closed && attachSent)
        {
            Detach();
        }
    }

    internal void ReportUnconfirmed(Exception error)
    {
        Fault(error);
    }

    internal CoreResourceOwner(CoreResourceHost host, ICoreSurfaceBinding binding, Func<ICoreOwnedSurface> factory, Task predecessor = null)
    {
        this.host = host;
        this.binding = binding;
        this.factory = factory;
        if (predecessor == null)
        {
            Start();
        }
        else
        {
            _ = StartAfterAsync(predecessor);
        }
    }

    private async Task StartAfterAsync(Task predecessor)
    {
        try
        {
            await predecessor.ConfigureAwait(continueOnCapturedContext: false);
            Start();
        }
        catch (Exception error)
        {
            Fault(error);
        }
    }

    private void Start()
    {
        host.Register(this);
        var thread = new Thread(Run);
        thread.IsBackground = true;
        thread.Name = "Core resource owner";
        thread.Start();
    }

    internal void Resize(float width, float height, float scale)
    {
        lock (admission)
        {
            if (!closed)
            {
                size = new CoreSurfaceSize(width, height, scale);
                sizeRevision++;
                wake.Set();
            }
        }
    }

    internal void Close()
    {
        lock (admission)
        {
            closed = true;
            ready.TrySetResult();
            if (exited)
            {
                return;
            }

            wake.Set();
        }

        if (attachSent && !leaseReturned)
        {
            try
            {
                Detach();
            }
            catch (Exception error)
            {
                Fault(error);
            }
        }
    }

    private void Ack(Action action)
    {
        lock (admission)
        {
            if (!exited)
            {
                acknowledgements.Enqueue(action);
                wake.Set();
            }
        }
    }

    private void Attach(ICoreOwnedSurface surface)
    {
        surface.AcquireLease();
        hasLease = true;
        attachSent = true;
        nint exactPointer = surface.Pointer;
        int invoked = 0;
        if (!binding.TryEnqueue(() =>
        {
            if (Interlocked.Exchange(ref invoked, 1) == 0)
            {
                if (!Closed)
                {
                    try
                    {
                        uiAttempted = true;
                        binding.Bind(exactPointer);
                        Ack(() =>
                        {
                            attached = true;
                        });
                        return;
                    }
                    catch (Exception error)
                    {
                        Fault(error);
                        Ack(() =>
                        {
                            attached = true;
                            detachSent = true;
                        });
                        try
                        {
                            binding.Bind(0);
                            uiDetached = true;
                            Ack(() =>
                            {
                                leaseReturned = true;
                            });
                            return;
                        }
                        catch (Exception error2)
                        {
                            Fault(error2);
                            return;
                        }
                    }
                }

                Ack(() =>
                {
                    leaseReturned = true;
                });
            }
        }))
        {
            leaseReturned = true;
        }
    }

    private void Detach()
    {
        detachSent = true;
        int invoked = 0;
        if (binding.TryEnqueue(() =>
        {
            if (Interlocked.Exchange(ref invoked, 1) != 0 || !uiAttempted || uiDetached)
            {
                return;
            }

            try
            {
                binding.Bind(0);
                uiDetached = true;
                Ack(() =>
                {
                    leaseReturned = true;
                });
            }
            catch (Exception error)
            {
                Fault(error);
            }
        }))
        {
            return;
        }

        Ack(() =>
        {
            if (!leaseReturned)
            {
                Fault(new InvalidOperationException("UI detach enqueue rejected"));
            }
        });
    }

    private void Fault(Exception error)
    {
        host.Fault();
        lock (admission)
        {
            if (Error == null)
            {
                Error = error;
            }

            closed = true;
            ready.TrySetResult();
            if (!exited)
            {
                wake.Set();
            }
        }
    }

    private void Run()
    {
        try
        {
            while (true)
            {
                if (acknowledgements.TryDequeue(out Action acknowledgement))
                {
                    acknowledgement();
                    continue;
                }

                CoreSurfaceSize currentSize;
                long currentSizeRevision;
                lock (admission)
                {
                    currentSize = size;
                    currentSizeRevision = sizeRevision;
                }

                if (Closed)
                {
                    lock (admission)
                    {
                        while (frames.TryDequeue(out var pending))
                        {
                            pending.receipt.TrySetResult(Error != null ? CoreResourceOutcome.Faulted : CoreResourceOutcome.Closed);
                        }
                    }

                    if (!attachSent || leaseReturned)
                    {
                        break;
                    }

                    if (attached && !detachSent)
                    {
                        Detach();
                    }

                    wake.WaitOne();
                    continue;
                }

                if (surface == null && currentSize.Positive)
                {
                    try
                    {
                        surface = factory();
                        surface.Initialize(currentSize);
                        lock (admission)
                        {
                            epoch++;
                            appliedSizeRevision = currentSizeRevision;
                        }

                        if (!Closed)
                        {
                            Attach(surface);
                        }

                        ready.TrySetResult();
                    }
                    catch (Exception error)
                    {
                        Fault(error);
                    }
                }
                else if (surface != null && currentSize.Positive && currentSizeRevision != appliedSizeRevision)
                {
                    try
                    {
                        surface.Resize(currentSize);
                        lock (admission)
                        {
                            epoch++;
                            appliedSizeRevision = currentSizeRevision;
                        }
                    }
                    catch (Exception error)
                    {
                        Fault(error);
                    }
                }

                while (surface != null)
                {
                    (CoreResourceStamp stamp, TaskCompletionSource<CoreResourceOutcome> receipt, Action<ICoreOwnedSurface> operation) frame;
                    lock (admission)
                    {
                        if (!frames.TryDequeue(out frame))
                        {
                            break;
                        }

                        CoreResourceOutcome? invalid = Invalid(frame.stamp);
                        if (invalid.HasValue)
                        {
                            frame.receipt.TrySetResult(invalid.GetValueOrDefault());
                            continue;
                        }
                    }

                    try
                    {
                        if (appliedScene != frame.stamp.Scene)
                        {
                            if (surface is ICoreSceneSurface sceneSurface)
                            {
                                sceneSurface.ChangeScene(frame.stamp.Scene);
                            }

                            appliedScene = frame.stamp.Scene;
                        }

                        lock (admission)
                        {
                            CoreResourceOutcome? invalid = Invalid(frame.stamp);
                            if (invalid.HasValue)
                            {
                                frame.receipt.TrySetResult(invalid.GetValueOrDefault());
                                continue;
                            }
                        }

                        if (frame.operation != null)
                        {
                            frame.operation(surface);
                            lock (admission)
                            {
                                frame.receipt.TrySetResult(Invalid(frame.stamp).GetValueOrDefault());
                            }

                            continue;
                        }

                        surface.Prepare();
                        lock (admission)
                        {
                            CoreResourceOutcome? invalid = Invalid(frame.stamp);
                            if (invalid.HasValue)
                            {
                                frame.receipt.TrySetResult(invalid.GetValueOrDefault());
                                continue;
                            }
                        }

                        lock (admission)
                        {
                            CoreResourceOutcome? invalid = Invalid(frame.stamp);
                            if (invalid.HasValue)
                            {
                                frame.receipt.TrySetResult(invalid.GetValueOrDefault());
                                continue;
                            }
                        }

                        surface.Present();
                        lock (admission)
                        {
                            frame.receipt.TrySetResult(Invalid(frame.stamp).GetValueOrDefault());
                        }
                    }
                    catch (Exception error)
                    {
                        Fault(error);
                        frame.receipt.TrySetResult(CoreResourceOutcome.Faulted);
                    }
                }

                wake.WaitOne();
            }

            if (hasLease)
            {
                surface.ReleaseLease();
                hasLease = false;
            }

            surface?.Dispose();
            surface = null;
            host.Retire(this);
            lock (admission)
            {
                exited = true;
                wake.Dispose();
            }

            retirement.TrySetResult();
        }
        catch (Exception error)
        {
            Fault(error);
        }
    }
}
