// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using JPSoftworks.TimersExtension.Models;

namespace JPSoftworks.TimersExtension.Services;

internal sealed partial class TimerAlarmSubscription : IDisposable
{
    private readonly TimerScheduler _scheduler;
    private readonly AlarmService _alarms;
    private readonly SettingsManager _settings;

    public TimerAlarmSubscription(TimerScheduler scheduler, AlarmService alarms, SettingsManager settings)
    {
        this._scheduler = scheduler;
        this._alarms = alarms;
        this._settings = settings;
        scheduler.TimerFinished += this.OnTimerFinished;
        scheduler.TimersChanged += this.OnTimersChanged;
        alarms.AlarmClosed += scheduler.HandleAlarmClosed;
    }

    private void OnTimersChanged(object? sender, EventArgs args) => this._alarms.DismissStaleAlarms(this._scheduler);

    private void OnTimerFinished(object? sender, TimerFinishedEventArgs completion)
    {
        if (!this._scheduler.IsCurrentCompletion(completion.Timer.Id, completion.FinishedAt))
        {
            return;
        }

        var request = AlarmRequest.FromTimer(completion, this._settings.AlarmSoundUri, this._settings.AlarmVolume,
            this._settings.IsAlarmSilent);
        try
        {
            this._alarms.ShowAlarm(request, this._settings.LimitAlarmRinging ? this._settings.AlarmRingDuration : null);
        }
        finally
        {
            // The countdown can change while Windows is displaying the notification.
            if (!this._scheduler.IsCurrentCompletion(request.TimerId, request.FinishedAt))
            {
                this._alarms.DismissAlarm(request.AlarmId);
            }
        }
    }

    public void Dispose()
    {
        this._scheduler.TimerFinished -= this.OnTimerFinished;
        this._scheduler.TimersChanged -= this.OnTimersChanged;
        this._alarms.AlarmClosed -= this._scheduler.HandleAlarmClosed;
    }
}