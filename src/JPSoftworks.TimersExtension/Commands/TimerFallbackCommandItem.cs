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

internal sealed partial class TimerFallbackCommandItem : CommandItem, IFallbackCommandItem, IFallbackHandler
{
    private readonly TimerFallbackCommand _command;

    public IFallbackHandler FallbackHandler { get; set; }
    public string DisplayTitle => Strings.Action_StartTimer;
    internal bool HasCreationQuery { get; private set; }

    public TimerFallbackCommandItem(TimerScheduler scheduler, Action<string>? onTimerStarted = null)
        : this(new TimerFallbackCommand(scheduler, onTimerStarted))
    {
    }

    private TimerFallbackCommandItem(TimerFallbackCommand command)
        : base(command)
    {
        this._command = command;
        this.Title = Strings.Action_StartTimer;
        this.Icon = Icons.NewTimer;
        this.FallbackHandler = this;
    }

    public void UpdateQuery(string query) => this.UpdateQuery(query, DateTimeOffset.UtcNow, TimeZoneInfo.Local);

    internal void UpdateQuery(string query, DateTimeOffset now, TimeZoneInfo timeZone)
    {
        var utcNow = now.ToUniversalTime();
        this.HasCreationQuery = TimerCreationQueryParser.TryParse(query, utcNow, timeZone, out var creation)
                                && TimerInstance.IsValidDuration(creation.Duration, utcNow);
        this._command.UpdateQuery(query, this.HasCreationQuery ? creation : null);
        if (this.HasCreationQuery)
        {
            this.Title = query.Trim();
            var start = TimeZoneInfo.ConvertTime(utcNow, timeZone);
            var showSeconds = creation.Duration < TimeSpan.FromMinutes(1);
            string preview;
            if (creation.EndTime.HasValue)
            {
                preview = showSeconds
                    ? DurationParser.FormatCompact(creation.Duration)
                    : DurationParser.FormatCountdown(creation.Duration, false);
            }
            else
            {
                preview = LabelFormatter.FormatEndTime(utcNow + creation.Duration, utcNow, timeZone, showSeconds);
            }

            var startTime = start.ToString(showSeconds ? "T" : "t", CultureInfo.CurrentCulture);
            var timing = ResourceFormatter.Format(Strings.Preview_IfStartedAtFormat, preview, startTime);
            this.Subtitle = ResourceFormatter.Format(Strings.Preview_TimerActionAndTimingFormat, FormatAction(creation),
                timing);
            return;
        }

        this.Title = Strings.Fallback_TypeDurationTitle;
        this.Subtitle = string.Empty;
    }

    private static string FormatAction(TimerCreationQuery creation)
    {
        var formattedTime = creation.EndTime is { } endTime
            ? endTime.ToString(endTime.Second == 0 ? "t" : "T", CultureInfo.CurrentCulture)
            : DurationParser.FormatCompact(creation.Duration);

        if (string.Equals(creation.TimeInput, formattedTime, StringComparison.Ordinal))
        {
            return Strings.Action_StartTimer;
        }

        var actionFormat = creation.EndTime.HasValue
            ? Strings.Fallback_StartTimerUntilFormat
            : Strings.Fallback_StartTimerForFormat;
        return ResourceFormatter.Format(actionFormat, formattedTime);
    }
}