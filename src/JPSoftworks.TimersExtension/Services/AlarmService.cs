// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using Windows.Data.Xml.Dom;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.System;
using Windows.UI.Notifications;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Resources;

namespace JPSoftworks.TimersExtension.Services;

public sealed partial class AlarmService : IAsyncDisposable, IDisposable
{
    public event Action<AlarmResult>? AlarmClosed;
    internal event EventHandler? RingingAlarmChanged;
    internal const int DefaultAlarmRingSeconds = 30;
    private static readonly TimeSpan MinimumReminderDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan MaximumReminderDelay = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ReminderRingDuration = TimeSpan.FromSeconds(5);

    private readonly DispatcherQueue _dispatcherQueue;
    private readonly Action<ToastNotification> _showToast;
    private readonly Action<Guid> _removeToast;
    private readonly TimeProvider _timeProvider;
    private readonly Lock _gate = new();
    private readonly TaskCompletionSource _playersStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Dictionary<Guid, AlarmRequest> _requests = [];
    private MediaPlayer? _player;
    private MediaPlayer? _previewPlayer;
    private ITimer? _reminderTimer;
    private Guid? _currentAudioAlarmId;
    private volatile bool _isPlaying;
    private bool _disposed;
    public static TimeSpan SnoozeDuration { get; } = TimeSpan.FromMinutes(5);

    public bool IsPlaying => this._isPlaying;

    public AlarmService(DispatcherQueue dispatcher)
        : this(dispatcher, static toast => ToastNotificationManager.CreateToastNotifier().Show(toast),
            static id => ToastNotificationManager.History.Remove(id.ToString(), "timers"))
    {
    }

    internal AlarmService(
        DispatcherQueue dispatcher,
        Action<ToastNotification> showToast,
        Action<Guid> removeToast,
        TimeProvider? timeProvider = null)
    {
        this._showToast = showToast;
        this._removeToast = removeToast;
        this._timeProvider = timeProvider ?? TimeProvider.System;
        this._dispatcherQueue = dispatcher;
    }

    public void ShowAlarm(AlarmRequest request) =>
        this.ShowAlarm(request, TimeSpan.FromSeconds(DefaultAlarmRingSeconds));

    internal void ShowAlarm(AlarmRequest request, TimeSpan? initialRingDuration)
    {
        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (!request.IsMissed)
            {
                if (!this._requests.TryAdd(request.AlarmId, request))
                {
                    return;
                }

                if (!request.IsSilent)
                {
                    this._currentAudioAlarmId = request.AlarmId;
                    this.QueueAlarmAudio(request, initialRingDuration);
                }
            }
        }

        if (!request.IsMissed && !request.IsSilent)
        {
            NotificationQueue.Raise(this.RingingAlarmChanged, this);
        }

        this.ShowToast(request);
    }

    private void QueueAlarmAudio(AlarmRequest request, TimeSpan? initialRingDuration)
    {
        var audioSource = request.SoundUri ?? AlarmSoundCatalog.GetSoundUri(AlarmSoundCatalog.FallbackFileName);

        this._dispatcherQueue.TryEnqueue(() =>
        {
            lock (this._gate)
            {
                if (this._disposed || this._currentAudioAlarmId != request.AlarmId
                                   || !this._requests.ContainsKey(request.AlarmId))
                {
                    return;
                }

                this.StopPreviewPlayerCore();
                this.StopPlayerCore();

                this._player = new MediaPlayer
                {
                    IsLoopingEnabled = true, Volume = Math.Clamp(request.Volume, 0.0, 1.0)
                };

                if (initialRingDuration is not null)
                {
                    // System media controls could resume a paused alarm before its reminder.
                    this._player.CommandManager.IsEnabled = false;
                }

                this._player.Source = MediaSource.CreateFromUri(new Uri(audioSource));
                this._player.MediaFailed += this.OnMediaFailed;
                this._player.Play();
                if (initialRingDuration is { } duration)
                {
                    this.ScheduleReminder(request, duration);
                }

                this._isPlaying = true;
            }
        });
    }

    private void ScheduleReminder(AlarmRequest request, TimeSpan initialRingDuration)
    {
        var alarmId = request.AlarmId;
        var reminderDelay = TimeSpan.FromTicks(Math.Clamp(request.OriginalDuration.Ticks / 4,
            MinimumReminderDelay.Ticks, MaximumReminderDelay.Ticks));
        var phase = RingPhase.InitialRing;
        ITimer? reminder = null;
        reminder = this._timeProvider.CreateTimer(_ => this._dispatcherQueue.TryEnqueue(Advance), null,
            initialRingDuration, Timeout.InfiniteTimeSpan);
        this._reminderTimer = reminder;

        void Advance()
        {
            lock (this._gate)
            {
                if (reminder is null || reminder != this._reminderTimer || this._currentAudioAlarmId != alarmId
                    || !this._requests.ContainsKey(alarmId) || this._player is not { } player)
                {
                    return;
                }

                switch (phase)
                {
                    case RingPhase.InitialRing:
                        // Keep the alarm available to dismiss while the sound is paused.
                        player.Pause();
                        phase = RingPhase.Quiet;
                        reminder.Change(reminderDelay, Timeout.InfiniteTimeSpan);
                        this._isPlaying = false;
                        return;
                    case RingPhase.Quiet:
                        player.PlaybackSession.Position = TimeSpan.Zero;
                        player.Play();
                        phase = RingPhase.Reminder;
                        reminder.Change(ReminderRingDuration, Timeout.InfiniteTimeSpan);
                        this._isPlaying = true;
                        return;
                    case RingPhase.Reminder:
                        this._currentAudioAlarmId = null;
                        this.StopPlayerCore();
                        break;
                }
            }

            NotificationQueue.Raise(this.RingingAlarmChanged, this);
        }
    }

    public void PreviewSound(string soundUri, double volume = 1.0)
    {
        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (this._currentAudioAlarmId is not null)
            {
                return;
            }
        }

        this._dispatcherQueue.TryEnqueue(() =>
        {
            lock (this._gate)
            {
                if (this._disposed || this._currentAudioAlarmId is not null)
                {
                    return;
                }
            }

            this.StopPreviewPlayerCore();

            this._previewPlayer = new MediaPlayer
            {
                Source = MediaSource.CreateFromUri(new Uri(soundUri)),
                IsLoopingEnabled = false,
                Volume = Math.Clamp(volume, 0.0, 1.0)
            };

            this._previewPlayer.MediaEnded += this.OnPreviewEnded;
            this._previewPlayer.MediaFailed += this.OnPreviewFailed;
            this._previewPlayer.Play();
        });
    }

    private void ShowToast(AlarmRequest request)
    {
        var toast = CreateAlarmToast(request);
        toast.Tag = request.AlarmId.ToString();
        toast.Group = "timers";
        toast.ExpiresOnReboot = true;
        if (!request.IsMissed)
        {
            toast.Dismissed += this.OnToastDismissed;
            toast.Failed += this.OnToastFailed;
        }

        this._showToast(toast);

        if (!request.IsMissed)
        {
            lock (this._gate)
            {
                if (this._requests.ContainsKey(request.AlarmId))
                {
                    return;
                }
            }

            // The alarm can be dismissed while Windows is displaying its notification.
            NotificationQueue.InvokeSafely(() => this._removeToast(request.AlarmId));
        }
    }

    internal static ToastNotification CreateAlarmToast(AlarmRequest request)
    {
        if (request.IsMissed)
        {
            return CreateToast(request.Title, request.Message);
        }

        var stopLabel = SecurityElement.Escape(Strings.Action_Stop);
        var snoozeLabel = SecurityElement.Escape(Strings.Action_SnoozeFiveMinutes);
        var restartLabel = SecurityElement.Escape(Strings.Action_Restart);
        var target = FormattableString.Invariant($"{request.AlarmId:D}|{request.TimerId:D}|{request.FinishedAt:O}");
        var actions = $"""
                       <actions>
                           <action content="{snoozeLabel}" arguments="snooze|{target}"/>
                           <action content="{stopLabel}" arguments="stop|{target}"/>
                           <action content="{restartLabel}" arguments="restart|{target}"/>
                       </actions>
                       """;

        return CreateToast(request.Title, request.Message,
            $" duration=\"long\" scenario=\"alarm\" launch=\"stop|{target}\"", actions);
    }

    internal static void ShowNotice(string title, string message) =>
        ToastNotificationManager.CreateToastNotifier().Show(CreateToast(title, message));

    private static ToastNotification CreateToast(
        string title,
        string message,
        string attributes = " activationType=\"protocol\" launch=\"x-cmdpal://\"",
        string actions = "")
    {
        var xml = $"""
                   <toast{attributes}>
                       <visual>
                           <binding template="ToastGeneric">
                               <text>{SecurityElement.Escape(title)}</text>
                               <text>{SecurityElement.Escape(message)}</text>
                           </binding>
                       </visual>
                       {actions}
                       <audio silent="true"/>
                   </toast>
                   """;

        var doc = new XmlDocument();
        doc.LoadXml(xml);
        return new ToastNotification(doc);
    }

    private void OnToastDismissed(ToastNotification sender, ToastDismissedEventArgs args)
    {
        var alarmId = Guid.TryParse(sender.Tag, out var id) ? id : Guid.Empty;
        this.StopAlarmPlayback(alarmId);
        var kind = args.Reason switch
        {
            ToastDismissalReason.UserCanceled => AlarmClosedKind.Dismissed,
            ToastDismissalReason.TimedOut => AlarmClosedKind.TimedOut,
            _ => AlarmClosedKind.Dismissed
        };

        this.AlarmClosed?.Invoke(this.CreateResult(alarmId, kind));
    }

    internal void ActivateToast(string? arguments)
    {
        if (arguments?.Split('|') is not [var action, var alarm, var timer, var completion]
            || !Guid.TryParseExact(alarm, "D", out var alarmId) || alarmId == Guid.Empty
            || !Guid.TryParseExact(timer, "D", out var timerId) || timerId == Guid.Empty)
        {
            return;
        }

        AlarmClosedKind? kind = action switch
        {
            "snooze" => AlarmClosedKind.Snooze,
            "stop" => AlarmClosedKind.Stopped,
            "restart" => AlarmClosedKind.Restart,
            _ => null
        };
        if (kind is null)
        {
            return;
        }

        DateTimeOffset? finishedAt = null;
        if (completion.Length > 0)
        {
            if (!DateTimeOffset.TryParseExact(completion, "O", CultureInfo.InvariantCulture, DateTimeStyles.None,
                    out var timestamp))
            {
                return;
            }

            finishedAt = timestamp;
        }

        AlarmResult result;
        lock (this._gate)
        {
            if (this._requests.TryGetValue(alarmId, out var request))
            {
                if (request.TimerId != timerId || request.FinishedAt != finishedAt)
                {
                    return;
                }

                this._requests.Remove(alarmId);
                result = request.ToResult(kind.Value);
            }
            else if (finishedAt.HasValue)
            {
                // Notification Center can deliver a click after the original process exits.
                result = new AlarmResult(timerId, TimeSpan.Zero, kind.Value) { FinishedAt = finishedAt };
            }
            else
            {
                return;
            }
        }

        this.StopAlarmPlayback(alarmId);
        this.AlarmClosed?.Invoke(result);
    }

    private void OnToastFailed(ToastNotification sender, ToastFailedEventArgs args)
    {
        var alarmId = Guid.TryParse(sender.Tag, out var id) ? id : Guid.Empty;
        this.StopAlarmPlayback(alarmId);
        this.AlarmClosed?.Invoke(this.CreateResult(alarmId, AlarmClosedKind.Failed));
    }

    private void OnMediaFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        Debug.WriteLine($"Media failed: {args.ErrorMessage}");
    }

    private void OnPreviewEnded(MediaPlayer sender, object args)
    {
        this._dispatcherQueue.TryEnqueue(this.StopPreviewPlayerCore);
    }

    private void OnPreviewFailed(MediaPlayer sender, MediaPlayerFailedEventArgs args)
    {
        Debug.WriteLine($"Preview media failed: {args.ErrorMessage}");
        this._dispatcherQueue.TryEnqueue(this.StopPreviewPlayerCore);
    }

    public void StopAlarm()
    {
        bool wasRinging;
        lock (this._gate)
        {
            wasRinging = this._currentAudioAlarmId is not null;
            this._currentAudioAlarmId = null;
            this._dispatcherQueue.TryEnqueue(this.StopPlayerCore);
        }

        if (wasRinging)
        {
            NotificationQueue.Raise(this.RingingAlarmChanged, this);
        }
    }

    internal void DismissStaleAlarms(TimerScheduler scheduler)
    {
        AlarmRequest[] requests;
        lock (this._gate)
        {
            requests = [.. this._requests.Values];
        }

        foreach (var request in requests)
        {
            if (!scheduler.IsCurrentCompletion(request.TimerId, request.FinishedAt))
            {
                this.DismissAlarm(request.AlarmId);
            }
        }
    }

    internal AlarmRequest? GetRingingAlarm()
    {
        lock (this._gate)
        {
            return this._currentAudioAlarmId is { } current ? this._requests.GetValueOrDefault(current) : null;
        }
    }

    internal HashSet<(Guid TimerId, DateTimeOffset? FinishedAt)> GetPendingAlarms()
    {
        lock (this._gate)
        {
            return this._requests.Values.Select(static request => (request.TimerId, request.FinishedAt)).ToHashSet();
        }
    }

    internal bool TryDismissRingingAlarm() => this.TryDismissTimerAlarm(null, true) is not null;

    internal AlarmRequest? TryDismissTimerAlarm(Guid? timerId, bool ringingOnly = false)
    {
        AlarmRequest? alarm;
        lock (this._gate)
        {
            alarm = timerId is { } target
                ? this._requests.Values.Where(request => request.TimerId == target).MaxBy(request => request.FinishedAt)
                : this.GetRingingAlarm() ?? (ringingOnly
                    ? null
                    : this._requests.Values.MaxBy(static request => request.FinishedAt));
            if (alarm is null)
            {
                return null;
            }

            this._requests.Remove(alarm.AlarmId);
        }

        this.RemoveAlarmNotification(alarm.AlarmId);
        return alarm;
    }

    internal void DismissAlarm(Guid alarmId)
    {
        lock (this._gate)
        {
            this._requests.Remove(alarmId);
        }

        this.RemoveAlarmNotification(alarmId);
    }

    private void RemoveAlarmNotification(Guid alarmId)
    {
        this.StopAlarmPlayback(alarmId);
        NotificationQueue.InvokeSafely(() => this._removeToast(alarmId));
    }

    private void StopAlarmPlayback(Guid alarmId)
    {
        if (alarmId == Guid.Empty)
        {
            return;
        }

        lock (this._gate)
        {
            if (this._currentAudioAlarmId != alarmId)
            {
                return;
            }

            this._currentAudioAlarmId = null;
            this._dispatcherQueue.TryEnqueue(this.StopPlayerCore);
        }

        NotificationQueue.Raise(this.RingingAlarmChanged, this);
    }

    private void StopPlayerCore()
    {
        this._reminderTimer?.Dispose();
        this._reminderTimer = null;
        if (this._player is { } player)
        {
            player.MediaFailed -= this.OnMediaFailed;
            player.Pause();
            player.Dispose();
            this._player = null;
            this._isPlaying = false;
        }
    }

    private void StopPreviewPlayerCore()
    {
        if (this._previewPlayer is { } player)
        {
            player.MediaEnded -= this.OnPreviewEnded;
            player.MediaFailed -= this.OnPreviewFailed;
            player.Pause();
            player.Dispose();
            this._previewPlayer = null;
        }
    }

    private AlarmResult CreateResult(Guid alarmId, AlarmClosedKind kind)
    {
        AlarmRequest? request;
        lock (this._gate)
        {
            this._requests.Remove(alarmId, out request);
        }

        return request?.ToResult(kind) ?? new AlarmResult(Guid.Empty, TimeSpan.Zero, kind);
    }

    public ValueTask DisposeAsync()
    {
        var onDispatcher = this._dispatcherQueue.HasThreadAccess;
        lock (this._gate)
        {
            if (!this._disposed)
            {
                this._disposed = true;
                this._currentAudioAlarmId = null;
                this._requests.Clear();
                if (!onDispatcher && !this._dispatcherQueue.TryEnqueue(this.ReleasePlayers))
                {
                    this._playersStopped.SetException(new InvalidOperationException(
                        "The dispatcher shut down before the alarm players were released."));
                }
            }
        }

        if (onDispatcher && !this._playersStopped.Task.IsCompleted)
        {
            this.ReleasePlayers();
        }

        return new ValueTask(this._playersStopped.Task);
    }

    private void ReleasePlayers()
    {
        if (this._playersStopped.Task.IsCompleted)
        {
            return;
        }

        try
        {
            try
            {
                this.StopPlayerCore();
            }
            finally
            {
                this.StopPreviewPlayerCore();
            }

            this._playersStopped.SetResult();
        }
        catch (Exception ex)
        {
            this._playersStopped.SetException(ex);
        }
    }

    public void Dispose() => this.DisposeAsync().AsTask().GetAwaiter().GetResult();

    private enum RingPhase
    {
        InitialRing,
        Quiet,
        Reminder
    }
}