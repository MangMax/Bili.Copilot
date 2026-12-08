// Copyright (c) Richasy. All rights reserved.

using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Richasy.Danmaku.Enums;
using Richasy.Danmaku.Models;

namespace Richasy.Danmaku;

internal sealed class CoreExecutionBridge : IDisposable
{
    private sealed class RealtimeReceipt
    {
        internal Task<CoreResourceOutcome> Completion = Task.FromResult(CoreResourceOutcome.Superseded);
    }

    private sealed record Realtime(SchedulerCurrent State, uint Layer, DanmakuItem Preparation, DanmakuItem Live, DanmakuConfiguration Configuration);

    private readonly CoreResourceOwner owner;

    private readonly DanmakuScheduler scheduler;

    private readonly CorePlaybackClock clock;

    private readonly object configurationGate = new object();

    private DanmakuConfiguration configuration = DanmakuConfiguration.CreateDefault();

    private long configurationRevision;

    private bool debug;

    private readonly Dictionary<uint, bool> layers = new Dictionary<uint, bool>();

    private readonly AsyncLocal<RealtimeReceipt> realtimeReceipt = new AsyncLocal<RealtimeReceipt>();

    private readonly object selectionGate = new object();

    private Task selectionTail = Task.CompletedTask;

    private float? appliedAreaRatio;

    private long configuredEpoch = -1L;

    private SchedulerSelection preparedTarget;

    private long targetConfiguration = -1L;

    private long targetEpoch = -1L;

    internal DanmakuScheduler Scheduler => scheduler;

    internal Task SchedulerCompletion => scheduler.Completion;

    internal Task Retirement => owner.Retirement;

    internal Task<CoreResourceOutcome> SetDebugAsync(bool value)
    {
        long revision;
        lock (configurationGate)
        {
            debug = value;
            revision = ++configurationRevision;
        }

        long? requestedConfiguration = revision;
        return RenderAsync(null, null, null, null, requestedConfiguration);
    }

    internal Task<CoreResourceOutcome> SetLayerAsync(uint layer, bool value)
    {
        long revision;
        lock (configurationGate)
        {
            layers[layer] = value;
            revision = ++configurationRevision;
        }

        long? requestedConfiguration = revision;
        return RenderAsync(null, null, null, null, requestedConfiguration);
    }

    private void ApplyConfiguration(ICoreExecutionSurface surface, DanmakuConfiguration config, long epoch)
    {
        DanmakuConfiguration applied = config.Clone();
        if (configuredEpoch == epoch && appliedAreaRatio == config.RollingAreaRatio)
        {
            applied.RollingAreaRatio = null;
        }

        surface.Configure(applied);
        if (surface is CoreRenderSurface renderSurface)
        {
            lock (configurationGate)
            {
                renderSurface.SetDebug(debug);
                foreach (KeyValuePair<uint, bool> layer in layers)
                {
                    renderSurface.SetLayer(layer.Key, layer.Value);
                }
            }
        }

        configuredEpoch = epoch;
        appliedAreaRatio = config.RollingAreaRatio;
    }

    internal CoreExecutionBridge(CoreResourceOwner owner, TimeProvider time = null)
    {
        this.owner = owner;
        clock = new CorePlaybackClock(time);
        scheduler = new DanmakuScheduler((SchedulerSelection _) =>
        {
        });
        scheduler.DanmakuRendered += CaptureRealtime;
    }

    private SchedulerCurrent PublishCurrent()
    {
        SchedulerCurrent result = scheduler.ReadCurrent();
        owner.PublishScene(result.Scene);
        owner.PublishIntent(result.Intent);
        if (result.Closed)
        {
            owner.Close();
        }

        if (result.Error != null)
        {
            owner.ReportUnconfirmed(result.Error);
        }

        return result;
    }

    internal Task<CoreResourceOutcome> FrameAsync()
    {
        return RenderAsync(null, null);
    }

    internal Task<CoreResourceOutcome> PauseAsync()
    {
        long value;
        try
        {
            value = scheduler.PauseTracked();
        }
        catch
        {
            PublishCurrent();
            throw;
        }

        return RenderAsync(null, null, value);
    }

    internal Task<CoreResourceOutcome> ResumeAsync()
    {
        long value;
        try
        {
            value = scheduler.ResumeTracked();
        }
        catch
        {
            PublishCurrent();
            throw;
        }

        return RenderAsync(null, null, value);
    }

    internal Task<CoreResourceOutcome> StopAsync()
    {
        (long, long) tuple;
        try
        {
            tuple = scheduler.StopTracked();
        }
        catch
        {
            PublishCurrent();
            throw;
        }

        return RenderAsync(null, null, tuple.Item2, tuple.Item1);
    }

    internal Task<CoreResourceOutcome> SetListAsync(List<DanmakuItem> items)
    {
        long value;
        try
        {
            value = scheduler.SetTracked(items);
        }
        catch
        {
            PublishCurrent();
            throw;
        }

        return RenderAsync(null, null, null, value);
    }

    internal Task<CoreResourceOutcome> ClearAsync()
    {
        long value;
        try
        {
            value = scheduler.ClearTracked();
        }
        catch
        {
            PublishCurrent();
            throw;
        }

        return RenderAsync(null, null, null, value);
    }

    internal Task<CoreResourceOutcome> SeekAsync(uint target)
    {
        return SelectAsync(target, seek: true);
    }

    internal Task<CoreResourceOutcome> UpdateTimeAsync(uint target)
    {
        return SelectAsync(target, seek: false);
    }

    private Task<CoreResourceOutcome> SelectAsync(uint target, bool seek)
    {
        lock (selectionGate)
        {
            SchedulerWork work = scheduler.Enqueue(target, seek);
            PublishCurrent();
            var delivery = DeliverSelectionAsync(selectionTail, work);
            selectionTail = delivery;
            return delivery;
        }
    }

    private async Task<CoreResourceOutcome> DeliverSelectionAsync(Task previous, SchedulerWork work)
    {
        await previous.ConfigureAwait(continueOnCapturedContext: false);
        SchedulerOutcome schedulerOutcome = await work.Completion.Task.ConfigureAwait(continueOnCapturedContext: false);
        if (schedulerOutcome != SchedulerOutcome.Applied)
        {
            return Convert(schedulerOutcome);
        }

        return await RenderAsync(work.Selection, null).ConfigureAwait(continueOnCapturedContext: false);
    }

    internal Task<CoreResourceOutcome> AddRealtimeAsync(DanmakuItem item, bool insertToList)
    {
        RealtimeReceipt previous = realtimeReceipt.Value;
        RealtimeReceipt receipt = new RealtimeReceipt();
        realtimeReceipt.Value = receipt;
        try
        {
            AddRealtime(item, insertToList);
            SchedulerCurrent schedulerCurrent = scheduler.ReadCurrent();
            if (schedulerCurrent.Closed)
            {
                return Task.FromResult(CoreResourceOutcome.Closed);
            }

            if (schedulerCurrent.Error != null || owner.Error != null)
            {
                return Task.FromResult(CoreResourceOutcome.Faulted);
            }

            return receipt.Completion;
        }
        finally
        {
            realtimeReceipt.Value = previous;
        }
    }

    internal void AddRealtime(DanmakuItem item, bool insertToList)
    {
        try
        {
            scheduler.AddRealtimeDanmaku(item, insertToList);
        }
        finally
        {
            PublishCurrent();
        }
    }

    private void CaptureRealtime(uint layer, DanmakuItem item)
    {
        SchedulerCurrent state = scheduler.ReadCurrent();
        DanmakuItem preparation = item.Clone();
        if (preparation.BaseFontSize <= 0f)
        {
            preparation.BaseFontSize = DanmakuItem.DefaultBaseFontSize;
        }

        if (!state.Closed && state.Error == null && !state.Stopped)
        {
            DanmakuConfiguration snapshot;
            lock (configurationGate)
            {
                snapshot = configuration.Clone();
            }

            Task<CoreResourceOutcome> completion = RenderAsync(null, new Realtime(state, layer, preparation, item, snapshot));
            RealtimeReceipt value = realtimeReceipt.Value;
            if (value != null)
            {
                value.Completion = completion;
            }
        }
    }

    private static CoreResourceOutcome Convert(SchedulerOutcome outcome)
    {
        return outcome switch
        {
            SchedulerOutcome.Closed => CoreResourceOutcome.Closed,
            SchedulerOutcome.Faulted => CoreResourceOutcome.Faulted,
            SchedulerOutcome.Applied => CoreResourceOutcome.Applied,
            _ => CoreResourceOutcome.Superseded,
        };
    }

    private async Task<CoreResourceOutcome> RenderAsync(SchedulerSelection selection, Realtime realtime, long? requestedIntent = null, long? requestedScene = null, long? requestedConfiguration = null)
    {
        bool started = false;
        await owner.Ready.ConfigureAwait(continueOnCapturedContext: false);
        CoreResourceOutcome coreResourceOutcome;
        while (true)
        {
            SchedulerCurrent state = PublishCurrent();
            SchedulerCurrent schedulerCurrent = realtime?.State ?? state;
            if (state.Closed)
            {
                return CoreResourceOutcome.Closed;
            }

            if (state.Error != null || owner.Error != null)
            {
                return CoreResourceOutcome.Faulted;
            }

            if (requestedIntent.HasValue && state.Intent != requestedIntent.Value)
            {
                return CoreResourceOutcome.Superseded;
            }

            if (requestedScene.HasValue && state.Scene != requestedScene.Value)
            {
                return CoreResourceOutcome.Superseded;
            }

            lock (configurationGate)
            {
                if (requestedConfiguration.HasValue && requestedConfiguration.Value != configurationRevision)
                {
                    return CoreResourceOutcome.Superseded;
                }
            }

            if (schedulerCurrent.Instance != state.Instance || schedulerCurrent.Generation != state.Generation || schedulerCurrent.Scene != state.Scene)
            {
                return CoreResourceOutcome.Superseded;
            }

            if (selection != null)
            {
                SchedulerOutcome? validation = scheduler.ValidateSelection(selection);
                if (validation.HasValue)
                {
                    return Convert(validation.GetValueOrDefault());
                }
            }

            CoreResourceStamp stamp = owner.Capture();
            if (stamp.Epoch == 0L || stamp.Scene != state.Scene)
            {
                return CoreResourceOutcome.Superseded;
            }

            DanmakuConfiguration config;
            long revision;
            lock (configurationGate)
            {
                if (requestedConfiguration.HasValue && requestedConfiguration.Value != configurationRevision)
                {
                    return CoreResourceOutcome.Superseded;
                }

                config = configuration.Clone();
                revision = configurationRevision;
            }

            coreResourceOutcome = await owner.RenderAsync(stamp, Current, (ICoreOwnedSurface surface) =>
            {
                started = true;
                ICoreExecutionSurface executionSurface = (ICoreExecutionSurface)surface;
                ApplyConfiguration(executionSurface, config, stamp.Epoch);
                executionSurface.SetPlayback(state.Playing && !state.Stopped);
                (TimeSpan step, TimeSpan total) = clock.Frame(state);
                if (preparedTarget != null && (preparedTarget.Work.Scene != state.Scene || total > TimeSpan.Zero || realtime != null || (selection != null && !selection.Work.Seek)))
                {
                    preparedTarget = null;
                }

                SchedulerSelection schedulerSelection = selection;
                if (schedulerSelection == null && preparedTarget != null && (targetConfiguration != revision || targetEpoch != stamp.Epoch) && !scheduler.ValidateSelection(preparedTarget).HasValue)
                {
                    schedulerSelection = preparedTarget;
                }

                if (!state.Stopped)
                {
                    if (schedulerSelection != null && schedulerSelection.Work.Seek)
                    {
                        preparedTarget = schedulerSelection;
                        targetConfiguration = revision;
                        targetEpoch = stamp.Epoch;
                        executionSurface.BeginRebuild(schedulerSelection.Work.Target, total);
                        try
                        {
                            foreach (DanmakuItem item in schedulerSelection.Items)
                            {
                                if (scheduler.ValidateSelection(schedulerSelection).HasValue)
                                {
                                    break;
                                }

                                executionSurface.Add(Layer(item.Mode), item);
                            }

                            executionSurface.AdvanceRebuild(TimeSpan.Zero, total);
                        }
                        finally
                        {
                            executionSurface.EndRebuild();
                        }
                    }
                    else if (selection != null)
                    {
                        foreach (DanmakuItem item in selection.Items)
                        {
                            if (scheduler.ValidateSelection(selection).HasValue)
                            {
                                break;
                            }

                            executionSurface.Add(Layer(item.Mode), item);
                        }
                    }

                    if (realtime != null && !Current().HasValue)
                    {
                        ApplyConfiguration(executionSurface, realtime.Configuration, stamp.Epoch);
                        executionSurface.AddCaptured(realtime.Layer, realtime.Preparation, realtime.Live);
                        ApplyConfiguration(executionSurface, config, stamp.Epoch);
                    }
                }

                executionSurface.SetTime(step, total);
            }).ConfigureAwait(continueOnCapturedContext: false);
            SchedulerCurrent afterRender = scheduler.ReadCurrent();
            if (((coreResourceOutcome != CoreResourceOutcome.Superseded) | started) || owner.Capture().Epoch != stamp.Epoch || afterRender.Scene != state.Scene || afterRender.Generation != state.Generation || (afterRender.Intent == state.Intent && revision == configurationRevision))
            {
                break;
            }

            continue;

            CoreResourceOutcome? Current()
            {
                SchedulerCurrent current = scheduler.ReadCurrent();
                if (current.Closed)
                {
                    return CoreResourceOutcome.Closed;
                }

                if (current.Error != null)
                {
                    return CoreResourceOutcome.Faulted;
                }

                if (current.Instance != state.Instance || current.Generation != state.Generation || current.Scene != state.Scene || current.Intent != state.Intent || current.Pending)
                {
                    return CoreResourceOutcome.Superseded;
                }

                lock (configurationGate)
                {
                    if (realtime == null && revision != configurationRevision)
                    {
                        return CoreResourceOutcome.Superseded;
                    }
                }

                if (selection != null)
                {
                    SchedulerOutcome? validation = scheduler.ValidateSelection(selection);
                    if (!validation.HasValue)
                    {
                        return null;
                    }

                    return Convert(validation.GetValueOrDefault());
                }

                return null;
            }
        }

        return coreResourceOutcome;
    }

    private static uint Layer(DanmakuMode mode)
    {
        return mode switch
        {
            DanmakuMode.Top => 2u,
            DanmakuMode.Bottom => 3u,
            DanmakuMode.ReverseRolling => 1u,
            DanmakuMode.Advanced => 4u,
            _ => 0u,
        };
    }

    internal Task<CoreResourceOutcome> ConfigureAsync(DanmakuConfiguration value)
    {
        if (value == null)
        {
            return FrameAsync();
        }

        DanmakuConfiguration update = value.Clone();
        long revision;
        lock (configurationGate)
        {
            if (update.AutoControlDensity.HasValue)
            {
                configuration.AutoControlDensity = update.AutoControlDensity;
            }

            if (update.IsTextBold.HasValue)
            {
                configuration.IsTextBold = update.IsTextBold;
            }

            if (update.NoOverlapSubtitle.HasValue)
            {
                configuration.NoOverlapSubtitle = update.NoOverlapSubtitle;
            }

            if (update.EnableParallelUpdate.HasValue)
            {
                configuration.EnableParallelUpdate = update.EnableParallelUpdate;
            }

            if (update.RollingDensity.HasValue)
            {
                configuration.RollingDensity = update.RollingDensity;
            }

            if (update.FontSizeScale.HasValue)
            {
                configuration.FontSizeScale = update.FontSizeScale;
            }

            float? rollingAreaRatio = update.RollingAreaRatio;
            if (rollingAreaRatio.HasValue)
            {
                float ratio = rollingAreaRatio.GetValueOrDefault();
                if (ratio > 0f && ratio <= 1f)
                {
                    configuration.RollingAreaRatio = update.RollingAreaRatio;
                }
            }

            if (update.RollingSpeedBase.HasValue)
            {
                configuration.RollingSpeedBase = update.RollingSpeedBase;
            }

            double? textOpacity = update.TextOpacity;
            if (textOpacity.HasValue)
            {
                double opacity = textOpacity.GetValueOrDefault();
                if (opacity > 0.0 && opacity <= 1.0)
                {
                    configuration.TextOpacity = update.TextOpacity;
                }
            }

            double? outlineSize = update.OutlineSize;
            if (outlineSize.HasValue && outlineSize.GetValueOrDefault() >= 0.0)
            {
                configuration.OutlineSize = update.OutlineSize;
            }

            if (update.BorderColor.HasValue)
            {
                configuration.BorderColor = update.BorderColor;
            }

            if (!string.IsNullOrEmpty(update.FontFamilyName))
            {
                configuration.FontFamilyName = update.FontFamilyName;
            }

            revision = ++configurationRevision;
        }

        long? requestedConfiguration = revision;
        return RenderAsync(null, null, null, null, requestedConfiguration);
    }

    public void Dispose()
    {
        scheduler.Dispose();
        owner.Close();
    }
}
