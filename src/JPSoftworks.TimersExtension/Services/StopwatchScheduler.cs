// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using JPSoftworks.TimersExtension.Models;

namespace JPSoftworks.TimersExtension.Services;

public sealed partial class StopwatchScheduler : IDisposable
{
    public event EventHandler? StopwatchesChanged;
    public event EventHandler<LapRecordedEventArgs>? LapRecorded;
    internal event EventHandler? StopwatchesRemoved;
    private static readonly TimeSpan UIUpdateInterval = TimeSpan.FromMilliseconds(50);

    private readonly StopwatchStorage _storage;
    private readonly Lock _initializationGate = new();
    private readonly Lock _gate = new();
    private readonly NotificationQueue _notifications;
    private readonly Dictionary<Guid, StopwatchInstance> _stopwatches = [];
    private readonly SchedulerRefreshTimer _uiUpdateTimer;
    private volatile bool _initialized;
    private bool _disposed;

    public StopwatchScheduler(StopwatchStorage storage)
        : this(storage, TimeProvider.System)
    {
    }

    internal StopwatchScheduler(StopwatchStorage storage, TimeProvider timeProvider)
    {
        this._storage = storage;
        this._notifications = new NotificationQueue(this._gate);

        // Keep the centisecond display fluid without attempting a wasteful 100 Hz COM update rate.
        // Internal precision remains based on DateTimeOffset.
        this._uiUpdateTimer = new SchedulerRefreshTimer(timeProvider, UIUpdateInterval, this.RefreshRunningStopwatches);
    }

    private void RefreshRunningStopwatches()
    {
        StopwatchInstance[] running;
        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            running = this._stopwatches.Values.Where(static stopwatch => stopwatch.State == StopwatchState.Running)
                .ToArray();
        }

        foreach (var stopwatch in running)
        {
            stopwatch.NotifyTimeChanged();
        }
    }

    private void UpdateRefreshTimer() =>
        this._uiUpdateTimer.SetEnabled(this._stopwatches.Values.Any(static stopwatch =>
            stopwatch.State == StopwatchState.Running));

    internal bool IsStopwatchStoreReadOnly()
    {
        this.EnsureInitialized();
        return this._storage.IsReadOnly;
    }

    public void Initialize()
    {
        lock (this._initializationGate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (this._initialized)
            {
                return;
            }

            var loaded = this._storage.Load();
            var isReadOnly = this._storage.IsReadOnly;
            var restoredAt = DateTimeOffset.UtcNow;
            lock (this._gate)
            {
                var restoredStateChanged = false;
                foreach (var stopwatch in loaded)
                {
                    restoredStateChanged |= stopwatch.NormalizeAfterRestore();
                    if (isReadOnly && stopwatch.State == StopwatchState.Running)
                    {
                        stopwatch.TransitionToPaused(restoredAt, stopwatch.Elapsed, false);
                    }

                    this._stopwatches[stopwatch.Id] = stopwatch;
                }

                if (restoredStateChanged)
                {
                    this.Persist();
                }

                this.UpdateRefreshTimer();
                this._initialized = true;
            }
        }

        NotificationQueue.Raise(this.StopwatchesChanged, this);
    }

    public IReadOnlyList<StopwatchInstance> GetStopwatchesSnapshot() => this.GetStopwatches(true);

    internal IReadOnlyList<IReadOnlyStopwatch> GetLiveStopwatches() => this.GetStopwatches(false);

    private StopwatchInstance[] GetStopwatches(bool snapshot)
    {
        lock (this._gate)
        {
            var items = this._stopwatches.Values.OrderByDescending(static item => item.CreatedAt);
            if (!snapshot)
            {
                return items.ToArray();
            }

            var capturedAt = DateTimeOffset.UtcNow;
            return items.Select(item => item.CreateSnapshot(capturedAt)).ToArray();
        }
    }

    internal Guid[] GetStopwatchIds()
    {
        lock (this._gate)
        {
            return this._stopwatches.Keys.ToArray();
        }
    }

    public IReadOnlyStopwatch? TryGetStopwatch(Guid stopwatchId)
    {
        lock (this._gate)
        {
            return this._stopwatches.GetValueOrDefault(stopwatchId);
        }
    }

    internal StopwatchInstance? GetStopwatchSnapshot(Guid id)
    {
        lock (this._gate)
        {
            return this._stopwatches.GetValueOrDefault(id)?.CreateSnapshot();
        }
    }

    internal (StopwatchInstance[] Page, Guid[] Ids) GetStopwatchPage(bool all, int offset, int count)
    {
        lock (this._gate)
        {
            var page = this._stopwatches.Values
                .Where(item => all || item.State is StopwatchState.Running or StopwatchState.Paused)
                .OrderByDescending(static item => item.CreatedAt).ThenBy(static item => item.Id)
                .Skip(offset).Take(count).Select(static item => item.CreateSnapshot()).ToArray();
            return (page, this._stopwatches.Keys.ToArray());
        }
    }

    public StopwatchInstance Create(string? name = null)
    {
        this.EnsureInitialized();

        var instance = new StopwatchInstance
        {
            Id = Guid.NewGuid(),
            Name = name ?? string.Empty,
            CreatedAt = DateTimeOffset.UtcNow,
            State = StopwatchState.Pending
        };

        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            this._stopwatches[instance.Id] = instance;
            this.Persist();
        }

        NotificationQueue.Raise(this.StopwatchesChanged, this);
        return instance;
    }

    public StopwatchInstance CreateAndStart(string? name = null) => this.CreateAndStart(name, out _, false);

    internal StopwatchInstance CreateAndStart(string? name, out Task saved, bool snapshot)
    {
        this.EnsureInitialized();

        var now = DateTimeOffset.UtcNow;
        var instance = new StopwatchInstance { Id = Guid.NewGuid(), Name = name ?? string.Empty, CreatedAt = now };
        instance.TransitionToRunning(now);

        StopwatchInstance result;
        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            this._stopwatches[instance.Id] = instance;
            this._uiUpdateTimer.SetEnabled(true);
            saved = this.Persist();
            result = snapshot ? instance.CreateSnapshot() : instance;
        }

        NotificationQueue.Raise(this.StopwatchesChanged, this);
        return result;
    }

    public void Start(Guid stopwatchId) => this.ChangeState(stopwatchId, StopwatchState.Running, out _);

    public void Pause(Guid stopwatchId) => this.ChangeState(stopwatchId, StopwatchState.Paused, out _);

    public void Resume(Guid stopwatchId) => this.Start(stopwatchId);

    public void Stop(Guid stopwatchId) => this.ChangeState(stopwatchId, StopwatchState.Stopped, out _);

    internal (StopwatchInstance? Stopwatch, bool Changed) ChangeState(
        Guid stopwatchId,
        StopwatchState target,
        out Task saved,
        bool snapshot = false)
    {
        saved = Task.CompletedTask;
        this.EnsureInitialized();
        var now = DateTimeOffset.UtcNow;
        StopwatchInstance result;

        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (!this._stopwatches.TryGetValue(stopwatchId, out var stopwatch))
            {
                return (null, false);
            }

            switch (target, stopwatch.State)
            {
                case (StopwatchState.Running, StopwatchState.Pending or StopwatchState.Paused):
                    stopwatch.TransitionToRunning(now, false);
                    this._uiUpdateTimer.SetEnabled(true);
                    break;
                case (StopwatchState.Paused, StopwatchState.Running):
                    stopwatch.TransitionToPaused(now, stopwatch.Elapsed, false);
                    this.UpdateRefreshTimer();
                    break;
                case (StopwatchState.Stopped, StopwatchState.Running or StopwatchState.Paused):
                    stopwatch.TransitionToStopped(now, stopwatch.Elapsed, false);
                    this.UpdateRefreshTimer();
                    break;
                default:
                    return (snapshot ? stopwatch.CreateSnapshot() : stopwatch, false);
            }

            saved = this.Persist();
            this._notifications.Enqueue(stopwatch.NotifyStateChanged);
            result = snapshot ? stopwatch.CreateSnapshot() : stopwatch;
        }

        this._notifications.Drain();
        NotificationQueue.Raise(this.StopwatchesChanged, this);
        return (result, true);
    }

    public void StopAll()
    {
        this.EnsureInitialized();
        var changed = false;
        var now = DateTimeOffset.UtcNow;

        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            foreach (var stopwatch in this._stopwatches.Values)
            {
                if (stopwatch.State is not (StopwatchState.Running or StopwatchState.Paused))
                {
                    continue;
                }

                var elapsed = stopwatch.Elapsed;
                stopwatch.TransitionToStopped(now, elapsed, false);
                this._notifications.Enqueue(stopwatch.NotifyStateChanged);
                changed = true;
            }

            if (changed)
            {
                this._uiUpdateTimer.SetEnabled(false);
                this.Persist();
            }
        }

        if (changed)
        {
            this._notifications.Drain();
            NotificationQueue.Raise(this.StopwatchesChanged, this);
        }
    }

    public void Reset(Guid stopwatchId) => this.Reset(stopwatchId, false);

    internal void ResetPausedOrStopped(Guid stopwatchId) => this.Reset(stopwatchId, true);

    private void Reset(Guid stopwatchId, bool whenPausedOrStopped)
    {
        this.EnsureInitialized();

        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (!this._stopwatches.TryGetValue(stopwatchId, out var stopwatch)
                || (whenPausedOrStopped && stopwatch.State is not (StopwatchState.Paused or StopwatchState.Stopped)))
            {
                return;
            }

            stopwatch.TransitionToReset(false);
            this.UpdateRefreshTimer();
            this.Persist();
            this._notifications.Enqueue(stopwatch.NotifyStateChanged);
            this._notifications.Enqueue(stopwatch.NotifyLapsChanged);
        }

        this._notifications.Drain();
        NotificationQueue.Raise(this.StopwatchesChanged, this);
    }

    public LapRecord? RecordLap(Guid stopwatchId) => this.RecordLap(stopwatchId, out _, false).Lap;

    internal (StopwatchInstance? Stopwatch, LapRecord? Lap) RecordLap(Guid stopwatchId, out Task saved, bool snapshot)
    {
        saved = Task.CompletedTask;
        this.EnsureInitialized();
        var now = DateTimeOffset.UtcNow;
        LapRecord lap;
        StopwatchInstance? stopwatch;
        StopwatchInstance result;

        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (!this._stopwatches.TryGetValue(stopwatchId, out stopwatch))
            {
                return (null, null);
            }

            if (stopwatch.State != StopwatchState.Running)
            {
                return (snapshot ? stopwatch.CreateSnapshot() : stopwatch, null);
            }

            lap = stopwatch.RecordLap(now, false);
            saved = this.Persist();
            this._notifications.Enqueue(stopwatch.NotifyLapsChanged);
            result = snapshot ? stopwatch.CreateSnapshot() : stopwatch;
        }

        this._notifications.Drain();
        NotificationQueue.Raise(this.StopwatchesChanged, this);

        this.LapRecorded?.Invoke(this, new LapRecordedEventArgs(stopwatch, lap));
        return (result, lap);
    }

    public void Remove(Guid stopwatchId)
    {
        this.EnsureInitialized();

        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (!this._stopwatches.Remove(stopwatchId))
            {
                return;
            }

            this.UpdateRefreshTimer();
            this.Persist();
        }

        NotificationQueue.Raise(this.StopwatchesChanged, this);
        NotificationQueue.Raise(this.StopwatchesRemoved, this);
    }

    public void ClearAll()
    {
        this.EnsureInitialized();

        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (this._stopwatches.Count == 0)
            {
                return;
            }

            this._stopwatches.Clear();
            this._uiUpdateTimer.SetEnabled(false);
            this.Persist();
        }

        NotificationQueue.Raise(this.StopwatchesChanged, this);
        NotificationQueue.Raise(this.StopwatchesRemoved, this);
    }

    private Task Persist()
    {
        var stopwatches = this._stopwatches.Values.Select(static item => item.CreateSnapshot()).ToArray();
        return this._storage.Save(stopwatches);
    }

    private void EnsureInitialized()
    {
        if (!this._initialized)
        {
            this.Initialize();
        }
    }

    public void Dispose()
    {
        lock (this._initializationGate)
        {
            if (this._disposed)
            {
                return;
            }

            lock (this._gate)
            {
                this._disposed = true;
                this._uiUpdateTimer.Dispose();
            }
        }
    }
}

public sealed class LapRecordedEventArgs : EventArgs
{
    public StopwatchInstance Stopwatch { get; }
    public LapRecord Lap { get; }

    public LapRecordedEventArgs(StopwatchInstance stopwatch, LapRecord lap)
    {
        this.Stopwatch = stopwatch;
        this.Lap = lap;
    }
}