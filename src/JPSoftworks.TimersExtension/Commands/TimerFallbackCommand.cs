// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Globalization;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Commands;

internal sealed partial class TimerFallbackCommand : InvokableCommand
{
    private readonly TimerScheduler _scheduler;
    private readonly Action<string>? _onTimerStarted;
    private volatile Preview _preview = new(string.Empty, null);

    public TimerFallbackCommand(TimerScheduler scheduler, Action<string>? onTimerStarted = null)
    {
        this._scheduler = scheduler;
        this._onTimerStarted = onTimerStarted;
        this.Id = CommandIds.TimerFallback;
        this.Name = Strings.Action_StartTimer;
        this.Icon = Icons.NewTimer;
    }

    public void UpdateQuery(string query, TimerCreationQuery? creation)
    {
        this._preview = new Preview(query, creation);
    }

    public override CommandResult Invoke() => this.Invoke(DateTimeOffset.UtcNow);

    internal CommandResult Invoke(DateTimeOffset now)
    {
        var (submittedQuery, creation) = this._preview;
        if (creation is not null)
        {
            var duration = creation.EndTime is { } endTime ? endTime - now : creation.Duration;
            if (TimerInstance.IsValidDuration(duration, now))
            {
                this._scheduler.StartTimer(duration, creation.Name);
                this._onTimerStarted?.Invoke(submittedQuery);
                return CommandResult.ShowToast(new ToastArgs
                {
                    Message = FormatStartedMessage(creation), Result = CommandResult.Dismiss()
                });
            }
        }

        return CommandResult.ShowToast(new ToastArgs
        {
            Message = Strings.Fallback_TypeDurationMessage, Result = CommandResult.KeepOpen()
        });
    }

    private static string FormatStartedMessage(TimerCreationQuery creation)
    {
        if (creation.EndTime is { } endTime)
        {
            var localEndTime = endTime.ToLocalTime().ToString("t", CultureInfo.CurrentCulture);
            return creation.Name is null
                ? ResourceFormatter.Format(Strings.Fallback_StartedTimerUntilFormat, localEndTime)
                : ResourceFormatter.Format(Strings.Fallback_StartedNamedTimerUntilFormat, creation.Name, localEndTime);
        }

        return creation.Name is null
            ? ResourceFormatter.Format(Strings.Fallback_StartedTimerFormat,
                DurationParser.FormatCompact(creation.Duration))
            : ResourceFormatter.Format(Strings.Fallback_StartedNamedTimerFormat,
                creation.Name,
                DurationParser.FormatCompact(creation.Duration));
    }

    private sealed record Preview
    {
        public string Text { get; }
        public TimerCreationQuery? Creation { get; }

        public Preview(string Text, TimerCreationQuery? Creation)
        {
            this.Text = Text;
            this.Creation = Creation;
        }

        public void Deconstruct(out string Text, out TimerCreationQuery? Creation)
        {
            Text = this.Text;
            Creation = this.Creation;
        }
    }
}