// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Models;

public sealed partial class TimerInstance : IReadOnlyTimer
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private readonly string _name = string.Empty;
    private readonly TimeSpan _duration;
    private readonly bool _isTemplate;
    private DateTimeOffset? _capturedAt;
    private DateTimeOffset? _startedAt;
    private DateTimeOffset? _pausedAt;
    private TimeSpan _elapsedBeforePause;
    private TimerState _state = TimerState.Pending;

    public Guid Id { get; init; } = Guid.NewGuid();

    public string Name
    {
        get => this._name;
        init => this.SetProperty(ref this._name, value);
    }

    public TimeSpan Duration
    {
        get => this._duration;
        init
        {
            if (this.SetProperty(ref this._duration, value))
            {
                this.OnPropertyChanged(nameof(this.Remaining));
            }
        }
    }

    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeSpan? SnoozeDuration { get; internal set; }

    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal TimeSpan? RunDuration { get; set; }

    [JsonInclude]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? AlarmSoundId { get; internal set; }

    [JsonIgnore]
    public TimeSpan CountdownDuration => this.RunDuration ?? this.SnoozeDuration ?? this.Duration;

    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    [JsonInclude]
    public DateTimeOffset? StartedAt
    {
        get => this._startedAt;
        internal set
        {
            if (this.SetProperty(ref this._startedAt, value))
            {
                this.OnPropertyChanged(nameof(this.ExpectedEnd));
                this.OnPropertyChanged(nameof(this.Remaining));
            }
        }
    }

    [JsonInclude]
    public DateTimeOffset? PausedAt
    {
        get => this._pausedAt;
        internal set => this.SetProperty(ref this._pausedAt, value);
    }

    [JsonInclude]
    public TimeSpan ElapsedBeforePause
    {
        get => this._elapsedBeforePause;
        internal set
        {
            if (this.SetProperty(ref this._elapsedBeforePause, value))
            {
                this.OnPropertyChanged(nameof(this.ExpectedEnd));
                this.OnPropertyChanged(nameof(this.Remaining));
            }
        }
    }

    [JsonInclude]
    public TimerState State
    {
        get => this._state;
        internal set
        {
            if (this.SetProperty(ref this._state, value))
            {
                this.OnPropertyChanged(nameof(this.ExpectedEnd));
                this.OnPropertyChanged(nameof(this.Remaining));
            }
        }
    }

    public bool IsTemplate
    {
        get => this._isTemplate;
        init => this.SetProperty(ref this._isTemplate, value);
    }

    public DateTimeOffset? ExpectedEnd
    {
        get
        {
            if (this.State != TimerState.Running || this.StartedAt is not { } start)
            {
                return null;
            }

            try
            {
                return start + (this.CountdownDuration - this.ElapsedBeforePause);
            }
            catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
            {
                // Keep older out-of-range timers readable and serializable.
                return null;
            }
        }
    }

    public TimeSpan Remaining
    {
        get
        {
            if (this.State == TimerState.Finished)
            {
                return TimeSpan.Zero;
            }

            if (this.State == TimerState.Pending)
            {
                return this.Duration;
            }

            var now = this._capturedAt ?? DateTimeOffset.UtcNow;
            var elapsed = this.State switch
            {
                TimerState.Running when this.StartedAt is { } started => now - started + this.ElapsedBeforePause,
                _ => this.ElapsedBeforePause
            };

            var remaining = this.CountdownDuration - elapsed;
            return remaining < TimeSpan.Zero ? TimeSpan.Zero : remaining;
        }
    }

    internal static bool IsValidDuration(TimeSpan duration, DateTimeOffset start)
    {
        return duration > TimeSpan.Zero
               && duration.Ticks <= DateTime.MaxValue.Ticks - Math.Max(start.Ticks, start.UtcTicks);
    }

    // Helper to trigger logic dependent on time passing
    internal void NotifyTimeChanged()
    {
        this.OnPropertyChanged(nameof(this.Remaining));
    }

    internal void TransitionToPaused(DateTimeOffset pausedAt, TimeSpan elapsedBeforePause) =>
        this.TransitionToPaused(pausedAt, elapsedBeforePause, true);

    internal void TransitionToPaused(DateTimeOffset pausedAt, TimeSpan elapsedBeforePause, bool notify)
    {
        this._state = TimerState.Paused;
        this._pausedAt = pausedAt;
        this._elapsedBeforePause = elapsedBeforePause;
        if (notify)
        {
            this.NotifyStateChanged();
        }
    }

    internal void TransitionToRunning(DateTimeOffset startedAt) => this.TransitionToRunning(startedAt, true);

    internal void TransitionToRunning(DateTimeOffset startedAt, bool notify)
    {
        this._state = TimerState.Running;
        this._startedAt = startedAt;
        this._pausedAt = null;
        if (notify)
        {
            this.NotifyStateChanged();
        }
    }

    internal void TransitionToRestarted(DateTimeOffset startedAt) => this.TransitionToRestarted(startedAt, true);

    internal void TransitionToRestarted(DateTimeOffset startedAt, bool notify, TimeSpan? snoozeDuration = null)
    {
        this._state = TimerState.Running;
        this._startedAt = startedAt;
        this._pausedAt = null;
        this._elapsedBeforePause = TimeSpan.Zero;
        this.SnoozeDuration = snoozeDuration;
        this.RunDuration = null;
        if (notify)
        {
            this.NotifyStateChanged();
        }
    }

    internal void TransitionToCancelled(DateTimeOffset pausedAt, TimeSpan elapsedBeforePause) =>
        this.TransitionToCancelled(pausedAt, elapsedBeforePause, true);

    internal void TransitionToCancelled(DateTimeOffset pausedAt, TimeSpan elapsedBeforePause, bool notify)
    {
        this._state = TimerState.Cancelled;
        this._pausedAt = pausedAt;
        this._elapsedBeforePause = elapsedBeforePause;
        if (notify)
        {
            this.NotifyStateChanged();
        }
    }

    internal void TransitionToFinished(DateTimeOffset pausedAt, TimeSpan elapsedBeforePause) =>
        this.TransitionToFinished(pausedAt, elapsedBeforePause, true);

    internal void TransitionToFinished(DateTimeOffset pausedAt, TimeSpan elapsedBeforePause, bool notify)
    {
        this._state = TimerState.Finished;
        this._pausedAt = pausedAt;
        this._elapsedBeforePause = elapsedBeforePause;
        if (notify)
        {
            this.NotifyStateChanged();
        }
    }

    internal TimerInstance CreateSnapshot(DateTimeOffset? capturedAt = null) => new()
    {
        _capturedAt = capturedAt ?? DateTimeOffset.UtcNow,
        Id = this.Id,
        Name = this._name,
        Duration = this._duration,
        SnoozeDuration = this.SnoozeDuration,
        RunDuration = this.RunDuration,
        AlarmSoundId = this.AlarmSoundId,
        CreatedAt = this.CreatedAt,
        StartedAt = this._startedAt,
        PausedAt = this._pausedAt,
        ElapsedBeforePause = this._elapsedBeforePause,
        State = this._state,
        IsTemplate = this._isTemplate
    };

    internal void NotifyStateChanged()
    {
        this.OnPropertyChanged(nameof(this.State));
        this.OnPropertyChanged(nameof(this.StartedAt));
        this.OnPropertyChanged(nameof(this.PausedAt));
        this.OnPropertyChanged(nameof(this.ElapsedBeforePause));
        this.NotifyCountdownDurationChanged();
    }

    internal void NotifyCountdownDurationChanged()
    {
        this.OnPropertyChanged(nameof(this.CountdownDuration));
        this.OnPropertyChanged(nameof(this.ExpectedEnd));
        this.OnPropertyChanged(nameof(this.Remaining));
    }

    internal void NotifyAlarmSoundChanged() => this.OnPropertyChanged(nameof(this.AlarmSoundId));

    private void OnPropertyChanged(string propertyName) =>
        NotificationQueue.RaisePropertyChanged(this.PropertyChanged, this, propertyName);

    private bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        this.OnPropertyChanged(propertyName!);
        return true;
    }
}