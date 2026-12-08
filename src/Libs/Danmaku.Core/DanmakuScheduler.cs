// Copyright (c) Richasy. All rights reserved.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Richasy.Danmaku.Enums;
using Richasy.Danmaku.Models;

namespace Richasy.Danmaku;

internal sealed class DanmakuScheduler : IDisposable
{
    private static long _nextInstance;

    private readonly long _instance = Interlocked.Increment(ref _nextInstance);

    private readonly object _admission = new object();

    private readonly object _collection = new object();

    private readonly Queue<SchedulerWork> _updateTimeQueue = new Queue<SchedulerWork>();

    private readonly AutoResetEvent _updateEvent = new AutoResetEvent(initialState: false);

    private readonly TaskCompletionSource<bool> _completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly Action<SchedulerSelection> _prepare;

    private readonly Action<long, bool> _applyIntent;

    private List<DanmakuItem> _danmakuList = new List<DanmakuItem>();

    private readonly Thread _updateThread;

    private long _scene;

    private long _generation;

    private long _intentRevision;

    private long _intentApplied;

    private bool _playing;

    private bool _stopped;

    private bool _isClosing;

    private Exception _fault;

    private int _pending;

    private int _lastIndex;

    private uint _lastTimeMs;

    private volatile bool _isTopEnabled = true;

    private volatile bool _isBottomEnabled = true;

    private volatile bool _isRollingEnabled = true;

    internal Task Completion => _completion.Task;

    public event Action<uint, DanmakuItem> DanmakuRendered;

    public event Action PauseRequested;

    public event Action ResumeRequested;

    public event Action StopRequested;

    public DanmakuScheduler()
        : this(null)
    {
    }

    internal DanmakuScheduler(Action<SchedulerSelection> prepare, Action<long, bool> applyIntent = null)
    {
        _prepare = prepare;
        _applyIntent = applyIntent;
        _updateThread = new Thread(UpdaterWorker)
        {
            IsBackground = true,
            Name = "DanmakuScheduler",
        };
        _updateThread.Start();
    }

    internal SchedulerCurrent ReadCurrent()
    {
        lock (_admission)
        {
            return new SchedulerCurrent(_instance, _generation, _scene, _intentRevision, _playing, _stopped, _pending != 0, _isClosing, _fault);
        }
    }

    internal SchedulerOutcome? ValidateSelection(SchedulerSelection selection)
    {
        lock (_admission)
        {
            SchedulerWork work = selection.Work;
            if (_isClosing)
            {
                return SchedulerOutcome.Closed;
            }

            if (_fault != null)
            {
                return SchedulerOutcome.Faulted;
            }

            if (work.Instance != _instance || work.AdmissionScene != _generation || work.Scene != _scene || _pending != 0 || work.Selection != selection || !work.Completion.Task.IsCompletedSuccessfully)
            {
                return SchedulerOutcome.Superseded;
            }

            return null;
        }
    }

    public void SetDanmakuEnabledType(bool? isRollingEnabled, bool? isTopEnabled, bool? isBottomEnabled)
    {
        if (isRollingEnabled.HasValue)
        {
            _isRollingEnabled = isRollingEnabled.Value;
        }

        if (isTopEnabled.HasValue)
        {
            _isTopEnabled = isTopEnabled.Value;
        }

        if (isBottomEnabled.HasValue)
        {
            _isBottomEnabled = isBottomEnabled.Value;
        }
    }

    private SchedulerOutcome? Invalid(SchedulerWork work)
    {
        if (!_isClosing)
        {
            if (_fault == null)
            {
                if (work.AdmissionScene == _generation)
                {
                    return null;
                }

                return SchedulerOutcome.Superseded;
            }

            return SchedulerOutcome.Faulted;
        }

        return SchedulerOutcome.Closed;
    }

    internal SchedulerWork Enqueue(uint target, bool seek)
    {
        lock (_admission)
        {
            if ((!_isClosing && _fault == null) && seek)
            {
                _scene++;
                _generation++;
            }

            SchedulerWork schedulerWork = new SchedulerWork(_instance, _generation, _scene, target, seek);
            SchedulerOutcome? schedulerOutcome = Invalid(schedulerWork);
            if (schedulerOutcome.HasValue)
            {
                schedulerWork.Completion.TrySetResult(schedulerOutcome.Value);
            }
            else
            {
                _updateTimeQueue.Enqueue(schedulerWork);
                _updateEvent.Set();
            }

            return schedulerWork;
        }
    }

    public void UpdateTime(uint currentMs)
    {
        Enqueue(currentMs, seek: false);
    }

    public void Seek(uint targetMs)
    {
        Enqueue(targetMs, seek: true);
    }

    public void Restart()
    {
        Resume();
        Seek(0u);
    }

    private long Intent(bool playing, Action callback)
    {
        long revision;
        lock (_admission)
        {
            if (_isClosing || _fault != null)
            {
                return _intentRevision;
            }

            revision = ++_intentRevision;
            _playing = playing;
            if (playing)
            {
                _stopped = false;
            }

            _updateEvent.Set();
        }

        try
        {
            callback?.Invoke();
        }
        catch (Exception error)
        {
            lock (_admission)
            {
                if (!_isClosing && revision == _intentRevision)
                {
                    Fault(error);
                }
            }

            throw;
        }

        return revision;
    }

    internal long PauseTracked()
    {
        return Intent(playing: false, PauseRequested);
    }

    internal long ResumeTracked()
    {
        return Intent(playing: true, ResumeRequested);
    }

    public void Pause()
    {
        Intent(playing: false, PauseRequested);
    }

    public void Resume()
    {
        Intent(playing: true, ResumeRequested);
    }

    public void Stop()
    {
        StopTracked();
    }

    internal (long Scene, long Intent) StopTracked()
    {
        long scene;
        lock (_admission)
        {
            if (_isClosing || _fault != null)
            {
                return (Scene: _scene, Intent: _intentRevision);
            }

            scene = ++_scene;
            _generation++;
            _stopped = true;
            Drain(SchedulerOutcome.Superseded);
        }

        try
        {
            long intent = PauseTracked();
            StopRequested?.Invoke();
            return (Scene: scene, Intent: intent);
        }
        catch (Exception error)
        {
            lock (_admission)
            {
                if (!_isClosing && _scene == scene)
                {
                    Fault(error);
                }
            }

            throw;
        }
    }

    private long BeginCollection()
    {
        lock (_admission)
        {
            if (_isClosing || _fault != null)
            {
                return -1L;
            }

            _pending++;
            _stopped = true;
            _generation++;
            return ++_scene;
        }
    }

    private void EndCollection(long scene, Exception error)
    {
        lock (_admission)
        {
            _pending--;
            if (!_isClosing && error != null && scene == _scene)
            {
                Fault(error);
            }

            if (!_isClosing && _fault == null)
            {
                _updateEvent.Set();
            }
        }
    }

    public void Clear()
    {
        Replace(null, replace: false);
    }

    public void SetDanmakuList(List<DanmakuItem> danmakuList)
    {
        Replace(danmakuList, replace: true);
    }

    internal long ClearTracked()
    {
        return Replace(null, replace: false);
    }

    internal long SetTracked(List<DanmakuItem> list)
    {
        return Replace(list, replace: true);
    }

    private long Replace(List<DanmakuItem> list, bool replace)
    {
        long scene = BeginCollection();
        if (scene < 0)
        {
            return scene;
        }

        Exception error = null;
        try
        {
            lock (_collection)
            {
                _danmakuList.Clear();
            }

            StopRequested?.Invoke();
            if (replace)
            {
                lock (_collection)
                {
                    _danmakuList = list ?? new List<DanmakuItem>();
                }

                lock (_admission)
                {
                    if (!_isClosing && scene == _scene)
                    {
                        _stopped = false;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            error = ex;
            throw;
        }
        finally
        {
            EndCollection(scene, error);
        }

        return scene;
    }

    public List<DanmakuItem> GetDanmakuList()
    {
        lock (_collection)
        {
            return _danmakuList.ToList();
        }
    }

    public void AddDanmakuList(List<DanmakuItem> danmakuList)
    {
        lock (_admission)
        {
            if (_isClosing || _fault != null)
            {
                return;
            }
        }

        lock (_collection)
        {
            IEnumerable<DanmakuItem> collection = danmakuList.Where(p => !_danmakuList.Any(v => v.Id == p.Id));
            _danmakuList.AddRange(collection);
        }
    }

    public void Dispose()
    {
        lock (_admission)
        {
            if (!_isClosing)
            {
                _isClosing = true;
                _scene++;
                _generation++;
                Drain(SchedulerOutcome.Closed);
                if (!_completion.Task.IsCompleted)
                {
                    _updateEvent.Set();
                }
            }
        }
    }

    private void Drain(SchedulerOutcome outcome)
    {
        while (_updateTimeQueue.Count > 0)
        {
            _updateTimeQueue.Dequeue().Completion.TrySetResult(outcome);
        }
    }

    private void Fault(Exception error)
    {
        if (_fault == null)
        {
            _fault = error;
        }

        Drain(SchedulerOutcome.Faulted);
        if (!_completion.Task.IsCompleted)
        {
            _updateEvent.Set();
        }
    }

    private bool Current(SchedulerWork work)
    {
        lock (_admission)
        {
            return !Invalid(work).HasValue && _pending == 0;
        }
    }

    private void ApplyIntent()
    {
        while (true)
        {
            long intentRevision;
            bool playing;
            lock (_admission)
            {
                if (_isClosing || _fault != null || _intentApplied == _intentRevision)
                {
                    break;
                }

                intentRevision = _intentRevision;
                playing = _playing;
            }

            _applyIntent?.Invoke(intentRevision, playing);
            lock (_admission)
            {
                if (_isClosing || _fault != null)
                {
                    break;
                }

                if (intentRevision == _intentRevision)
                {
                    _intentApplied = intentRevision;
                    break;
                }
            }
        }
    }

    private SchedulerSelection Select(SchedulerWork work)
    {
        int cursor;
        lock (_admission)
        {
            cursor = !work.Seek ? _lastIndex : 0;
        }

        List<DanmakuItem> list = new List<DanmakuItem>();
        while (Current(work))
        {
            DanmakuItem item;
            lock (_collection)
            {
                if (!Current(work) || cursor >= _danmakuList.Count)
                {
                    break;
                }

                item = _danmakuList[cursor];
            }

            if (item.StartMs > work.Target)
            {
                break;
            }

            if (work.Seek)
            {
                bool enabled = item.Mode == DanmakuMode.Bottom
                    ? _isBottomEnabled
                    : item.Mode == DanmakuMode.Top ? _isTopEnabled : _isRollingEnabled;
                if (enabled)
                {
                    list.Add(item);
                }
            }
            else if (item.IsRealtime)
            {
                item.IsRealtime = false;
            }
            else
            {
                bool enabled = item.Mode == DanmakuMode.Bottom
                    ? _isBottomEnabled
                    : item.Mode == DanmakuMode.Top ? _isTopEnabled : _isRollingEnabled;
                if (enabled)
                {
                    list.Add(item);
                }
            }

            cursor++;
        }

        return new SchedulerSelection(work, list, cursor);
    }

    private void UpdaterWorker()
    {
        SchedulerWork schedulerWork = null;
        try
        {
            while (true)
            {
                _updateEvent.WaitOne();
                while (true)
                {
                    ApplyIntent();
                    lock (_admission)
                    {
                        if (_isClosing || _fault != null)
                        {
                            return;
                        }

                        if (_pending != 0 || _updateTimeQueue.Count == 0)
                        {
                            break;
                        }

                        schedulerWork = _updateTimeQueue.Dequeue();
                        if (!Invalid(schedulerWork).HasValue && !schedulerWork.Seek)
                        {
                            schedulerWork.Scene = _scene;
                        }

                        if (!Invalid(schedulerWork).HasValue && !schedulerWork.Seek && (schedulerWork.Target < _lastTimeMs || schedulerWork.Target - _lastTimeMs > 5000))
                        {
                            schedulerWork.Scene = ++_scene;
                            schedulerWork.Seek = true;
                        }
                    }

                    SchedulerSelection schedulerSelection = Select(schedulerWork);
                    bool canRender;
                    lock (_admission)
                    {
                        canRender = schedulerWork.Seek || !_stopped;
                    }

                    if (Current(schedulerWork) && canRender)
                    {
                        if (_prepare != null)
                        {
                            _prepare(schedulerSelection);
                        }
                        else
                        {
                            foreach (DanmakuItem item in schedulerSelection.Items)
                            {
                                if (!Current(schedulerWork))
                                {
                                    break;
                                }

                                DanmakuRendered?.Invoke(GetLayerId(item.Mode), item);
                            }
                        }
                    }

                    ApplyIntent();
                    lock (_admission)
                    {
                        SchedulerOutcome? schedulerOutcome = Invalid(schedulerWork);
                        if (!schedulerOutcome.HasValue && _pending != 0)
                        {
                            schedulerOutcome = SchedulerOutcome.Superseded;
                        }

                        if (!schedulerOutcome.HasValue)
                        {
                            _lastIndex = schedulerSelection.Cursor;
                            _lastTimeMs = schedulerWork.Target;
                            if (schedulerWork.Seek)
                            {
                                _stopped = false;
                            }

                            schedulerWork.Selection = schedulerSelection;
                        }

                        schedulerWork.Completion.TrySetResult(schedulerOutcome.GetValueOrDefault());
                    }

                    schedulerWork = null;
                }
            }
        }
        catch (Exception error)
        {
            lock (_admission)
            {
                schedulerWork?.Completion.TrySetResult(_isClosing ? SchedulerOutcome.Closed : SchedulerOutcome.Faulted);
                Fault(error);
            }
        }
        finally
        {
            lock (_admission)
            {
                schedulerWork?.Completion.TrySetResult(_isClosing ? SchedulerOutcome.Closed : SchedulerOutcome.Faulted);
                Drain(_isClosing ? SchedulerOutcome.Closed : SchedulerOutcome.Faulted);
                _updateEvent.Dispose();
                _completion.TrySetResult(result: true);
            }
        }
    }

    public void AddRealtimeDanmaku(DanmakuItem item, bool insertToList)
    {
        lock (_admission)
        {
            if (_isClosing || _fault != null)
            {
                return;
            }
        }

        item.AllowDensityControl = false;
        item.IsRealtime = true;
        uint layerId = GetLayerId(item.Mode);
        DanmakuRendered?.Invoke(layerId, item);
        if (!insertToList)
        {
            return;
        }

        lock (_collection)
        {
            var inserted = false;
            for (var i = 0; i < _danmakuList.Count; i++)
            {
                if (_danmakuList[i].StartMs > item.StartMs)
                {
                    _danmakuList.Insert(i, item);
                    inserted = true;
                    break;
                }
            }

            if (!inserted)
            {
                _danmakuList.Add(item);
            }
        }
    }

    private static uint GetLayerId(DanmakuMode mode)
    {
        return mode switch
        {
            DanmakuMode.Bottom => 3u,
            DanmakuMode.Top => 2u,
            DanmakuMode.ReverseRolling => 1u,
            DanmakuMode.Advanced => 4u,
            _ => 0u,
        };
    }
}
