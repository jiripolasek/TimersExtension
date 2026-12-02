// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JPSoftworks.TimersExtension.Models;

namespace JPSoftworks.TimersExtension.Services;

internal sealed partial class TimerCliServer : IDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Task _listener;
    private readonly TimerScheduler _timers;
    private readonly StopwatchScheduler _stopwatches;
    private readonly AlarmService _alarms;

    public TimerCliServer(
        TimerScheduler timers,
        StopwatchScheduler stopwatches,
        AlarmService alarms,
        string pipeName = TimerCliProtocol.PipeName,
        TimeProvider? timeProvider = null)
    {
        this._timers = timers;
        this._stopwatches = stopwatches;
        this._alarms = alarms;
        this._listener = Task.Run(() => this.ListenAsync(pipeName, timeProvider ?? TimeProvider.System,
            this._lifetime.Token));
    }

    private async Task ListenAsync(string pipeName, TimeProvider timeProvider, CancellationToken stopping)
    {
        try
        {
            while (!stopping.IsCancellationRequested)
            {
                try
                {
                    await this.ListenOnPipeAsync(pipeName, stopping).ConfigureAwait(false);
                }
                catch (Exception ex) when (!stopping.IsCancellationRequested)
                {
                    // Any failure here must not end the listener, or every later CLI call fails until restart.
                    Trace.TraceWarning("Could not host the timer CLI pipe. Retrying: {0}", ex);
                    await Task.Delay(TimeSpan.FromSeconds(1), timeProvider, stopping).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    private async Task ListenOnPipeAsync(string pipeName, CancellationToken stopping)
    {
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        while (!stopping.IsCancellationRequested)
        {
            await pipe.WaitForConnectionAsync(stopping).ConfigureAwait(false);
            try
            {
                using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                requestTimeout.CancelAfter(TimeSpan.FromSeconds(3));
                var requestToken = requestTimeout.Token;
                var json = TimerCliJsonContext.Default;
                var request = await TimerCliProtocol.ReadAsync(pipe, json.TimerCliRequest,
                    TimerCliProtocol.MaxRequestBytes, requestToken).ConfigureAwait(false);
                requestToken.ThrowIfCancellationRequested();
                var response = await this.TryExecuteAsync(request, requestToken, stopping).ConfigureAwait(false);
                using var responseTimeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
                responseTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                await TimerCliProtocol.WriteAsync(pipe, response, json.TimerCliResponse,
                    TimerCliProtocol.MaxResponseBytes, responseTimeout.Token).ConfigureAwait(false);
                // Disconnect would discard a response the client has not read yet.
                await pipe.ReadAsync(new byte[1], responseTimeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException
                                           or OperationCanceledException)
            {
                Trace.TraceInformation("Timer CLI connection ended: {0}", ex.GetType().Name);
            }
            finally
            {
                pipe.Disconnect();
            }
        }
    }

    private async Task<TimerCliResponse> TryExecuteAsync(
        TimerCliRequest request,
        CancellationToken requestDeadline,
        CancellationToken stopping)
    {
        try
        {
            var response = this.Execute(request, out var saved);
            if (!saved.IsCompleted)
            {
                // Check the write itself so a fault racing the timeout still reaches the caller.
                await saved.WaitAsync(TimeSpan.FromMilliseconds(1500), requestDeadline)
                    .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                stopping.ThrowIfCancellationRequested();
                if (!saved.IsCompleted)
                {
                    return response with { SavePending = true };
                }
            }

            try
            {
                await saved.ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return TimerCliResponse.Failure("storage_error",
                    "The change was applied in this session but could not be saved. Check its status before retrying.");
            }

            return response;
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Trace.TraceError("Timer CLI command '{0}' failed: {1}", request.Command, ex);
            return TimerCliResponse.Failure("internal_error",
                "Timers could not complete the command. Check the timer, alarm, or stopwatch before retrying a change.");
        }
    }

    private TimerCliResponse Execute(TimerCliRequest request, out Task saved)
    {
        saved = Task.CompletedTask;
        switch (request.Command)
        {
            case "start" or "pause" or "resume" or "stop" or "restart" or "extend" or "template start"
                when this._timers.IsTimerStoreReadOnly():
                return StorageReadOnly("timer");
            case "stopwatch start" or "stopwatch pause" or "stopwatch resume" or "stopwatch stop" or "stopwatch lap"
                when this._stopwatches.IsStopwatchStoreReadOnly():
                return StorageReadOnly("stopwatch");
            case "start":
                return StartTimer(this._timers, request, out saved);
            case "list":
                return this.ListTimers(request);
            case "status" or "pause" or "resume" or "stop" or "restart":
                return ResolveId(request, "timer", this._timers.GetTimerIds, out var timerId)
                       ?? this.ExecuteForTimer(request.Command, timerId, out saved);
            case "extend":
                return ResolveId(request, "timer", this._timers.GetTimerIds, out var extendId)
                       ?? this.ExtendTimer(extendId, request.Query, out saved);
            case "template list":
                return this.ListTemplates(request);
            case "template start":
                return ResolveId(request, "template",
                           () => this._timers.GetTemplatesSnapshot().Select(static template => template.Id),
                           out var templateId)
                       ?? this.StartTemplate(templateId, out saved);
            case "dismiss":
                if (request.Id is null && request.IdPrefix is null)
                {
                    return this.DismissAlarm(null);
                }

                return ResolveId(request, "timer", this._timers.GetTimerIds, out var alarmTimerId)
                       ?? this.DismissAlarm(alarmTimerId);
            case "stopwatch start":
                return request.Name is null || TimerCliProtocol.IsValidInput(request.Name)
                    ? new TimerCliResponse(true, Stopwatch: Describe(
                        this._stopwatches.CreateAndStart(request.Name?.Trim(), out saved, true)))
                    : TimerCliResponse.Failure("invalid_arguments", "Enter a valid stopwatch name.");
            case "stopwatch list":
                return this.ListStopwatches(request);
            case "stopwatch status" or "stopwatch pause" or "stopwatch resume" or "stopwatch stop" or "stopwatch lap":
                return ResolveId(request, "stopwatch",
                           this._stopwatches.GetStopwatchIds,
                           out var watchId)
                       ?? this.ExecuteForStopwatch(request.Command["stopwatch ".Length..], watchId, out saved);
            default:
                return TimerCliResponse.Failure("invalid_arguments", "Unknown timer command.");
        }
    }

    private static TimerCliResponse? ResolveId(
        TimerCliRequest request,
        string kind,
        Func<IEnumerable<Guid>> ids,
        out Guid id)
    {
        id = request.Id ?? Guid.Empty;
        if (id != Guid.Empty && request.IdPrefix is null)
        {
            return null;
        }

        if (request.Id is null && TimerCliProtocol.NormalizeIdPrefix(request.IdPrefix) is { } prefix)
        {
            var matches = ids().Where(candidate => candidate.ToString("N").StartsWith(prefix,
                StringComparison.OrdinalIgnoreCase)).Take(2).ToArray();
            if (matches.Length == 1)
            {
                id = matches[0];
                return null;
            }

            return matches.Length == 0
                ? NotFound(kind, prefix)
                : TimerCliResponse.Failure("ambiguous_id",
                    $"More than one {kind} matches {prefix}. Enter a longer ID.");
        }

        return TimerCliResponse.Failure("invalid_arguments", $"Enter a {kind} ID or ID prefix from the list command.");
    }

    private static TimerCliResponse StorageReadOnly(string kind) =>
        TimerCliResponse.Failure("storage_read_only",
            $"Timers rejected the change because the {kind} store is read-only. Restart Command Palette once the file is accessible, then retry.");

    private static TimerCliResponse NotFound(string kind, string id) =>
        TimerCliResponse.Failure($"{kind}_not_found", $"No {kind} matches {id}.");

    private TimerCliResponse DismissAlarm(Guid? timerId)
    {
        if (timerId is { } id && this._timers.TryGetTimer(id) is null)
        {
            return NotFound("timer", id.ToString());
        }

        return this._alarms.TryDismissTimerAlarm(timerId) is { } alarm
            ? new TimerCliResponse(true, DismissedTimerId: alarm.TimerId)
            : TimerCliResponse.Failure("no_alarm", timerId is null
                ? "No timer has a pending alarm."
                : "That timer has no pending alarm.");
    }

    private static TimerCliResponse StartTimer(TimerScheduler scheduler, TimerCliRequest request, out Task saved)
    {
        saved = Task.CompletedTask;
        var sound = AlarmSoundCatalog.Find(request.Sound);
        if (request.Sound is not null && !request.Sound.Equals("default", StringComparison.OrdinalIgnoreCase)
                                      && sound is null)
        {
            var choices = string.Join(", ", AlarmSoundCatalog.All.Select(static item => item.Id));
            return TimerCliResponse.Failure("invalid_arguments", $"Unknown alarm sound. Choose default or {choices}.");
        }

        try
        {
            if (request is { Seconds: > 0, Query: null })
            {
                if (request.Name is not null && !TimerCliProtocol.IsValidInput(request.Name))
                {
                    return TimerCliResponse.Failure("invalid_timer",
                        $"Use a nonblank timer name of up to {TimerCliProtocol.MaxInputLength} characters without control characters.");
                }

                var definition = new TimerDefinition(request.Name?.Trim() ?? string.Empty,
                    TimeSpan.FromSeconds(request.Seconds.Value)) { AlarmSoundId = sound?.Id };
                return new TimerCliResponse(true, Describe(scheduler.StartTimerSnapshot(definition, out saved)));
            }

            if (request is { Seconds: null, Name: null } && TimerCliProtocol.IsValidInput(request.Query)
                                                         && TimerCreationQueryParser.TryParse(request.Query!,
                                                             out var creation))
            {
                var definition = new TimerDefinition(creation.Name ?? string.Empty, creation.Duration)
                {
                    AlarmSoundId = sound?.Id
                };
                return new TimerCliResponse(true, Describe(scheduler.StartTimerSnapshot(definition, out saved)));
            }
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            return TimerCliResponse.Failure("invalid_timer", "The duration exceeds the supported range.");
        }

        return TimerCliResponse.Failure("invalid_timer",
            "Enter a timer such as \"Eggs 7m\" or \"until 15:30\", or use --seconds with a positive whole number.");
    }

    private TimerCliResponse ExtendTimer(Guid id, string? input, out Task saved)
    {
        saved = Task.CompletedTask;
        if (!TimerCliProtocol.IsValidInput(input) || !DurationParser.TryParse(input!, out var extra))
        {
            return TimerCliResponse.Failure("invalid_timer", "Enter a positive duration to add, such as 5m.");
        }

        var (timer, changed) = this._timers.TryExtend(id, extra, out saved, true);
        if (timer is null)
        {
            return NotFound("timer", id.ToString());
        }

        if (changed)
        {
            return new TimerCliResponse(true, Describe(timer));
        }

        return TimerScheduler.CanExtend(timer.State)
            ? TimerCliResponse.Failure("invalid_timer", "The extended duration exceeds the supported range.")
            : TimerCliResponse.Failure("invalid_state", $"Cannot extend a {Describe(timer).State} timer.");
    }

    private TimerCliResponse StartTemplate(Guid id, out Task saved)
    {
        saved = Task.CompletedTask;
        try
        {
            return this._timers.StartFromTemplate(id, out saved) is { } timer
                ? new TimerCliResponse(true, Describe(timer))
                : NotFound("template", id.ToString());
        }
        catch (ArgumentOutOfRangeException)
        {
            return TimerCliResponse.Failure("invalid_timer", "The template duration exceeds the supported range.");
        }
    }

    private TimerCliResponse ListTemplates(TimerCliRequest request)
    {
        if (!IsValidPage(request))
        {
            return TimerCliResponse.Failure("invalid_arguments", "Enter a valid list limit and offset.");
        }

        var templates = this._timers.GetTemplatesSnapshot();
        var ids = SortIds(templates.Select(static template => template.Id));
        var page = templates.Skip(request.Offset).Take(request.Limit + 1).ToArray();
        return new TimerCliResponse(true, Templates: page.Take(request.Limit).Select(template => new TimerCliTemplate(
                template.Id, LabelFormatter.FormatTemplateName(template), template.Duration.TotalSeconds,
                AlarmSoundCatalog.Find(template.AlarmSoundId)?.Id ?? "default", ShortId(template.Id, ids))).ToArray(),
            NextOffset: page.Length > request.Limit ? request.Offset + request.Limit : null);
    }

    private TimerCliResponse ListTimers(TimerCliRequest request)
    {
        if (!IsValidPage(request))
        {
            return TimerCliResponse.Failure("invalid_arguments", "Enter a valid list limit and offset.");
        }

        var alarms = this._alarms.GetPendingAlarms();
        bool HasPendingAlarm(TimerInstance timer) => IsAlarmPending(timer, alarms);
        var (timers, allIds)
            = this._timers.GetTimerPage(request.All, request.Offset, request.Limit + 1, HasPendingAlarm);
        var ids = SortIds(allIds);
        return new TimerCliResponse(true,
            Timers: timers.Take(request.Limit).Select(timer => Describe(timer, HasPendingAlarm(timer)) with
            {
                ShortId = ShortId(timer.Id, ids)
            }).ToArray(),
            NextOffset: timers.Length > request.Limit ? request.Offset + request.Limit : null);
    }

    private TimerCliResponse ListStopwatches(TimerCliRequest request)
    {
        if (!IsValidPage(request))
        {
            return TimerCliResponse.Failure("invalid_arguments", "Enter a valid list limit and offset.");
        }

        var (stopwatches, allIds) = this._stopwatches.GetStopwatchPage(request.All, request.Offset, request.Limit + 1);
        var ids = SortIds(allIds);
        return new TimerCliResponse(true,
            Stopwatches: stopwatches.Take(request.Limit).Select(stopwatch => Describe(stopwatch) with
            {
                ShortId = ShortId(stopwatch.Id, ids)
            }).ToArray(),
            NextOffset: stopwatches.Length > request.Limit ? request.Offset + request.Limit : null);
    }

    private static string[] SortIds(IEnumerable<Guid> ids) =>
        ids.Select(static id => id.ToString("N")).Order(StringComparer.Ordinal).ToArray();

    private static string ShortId(Guid id, string[] sortedIds)
    {
        var hex = id.ToString("N");
        var index = Array.BinarySearch(sortedIds, hex, StringComparer.Ordinal);
        var before = index > 0 ? CommonPrefixLength(hex, sortedIds[index - 1]) : 0;
        var after = index + 1 < sortedIds.Length ? CommonPrefixLength(hex, sortedIds[index + 1]) : 0;
        const int minimumDisplayLength = 4;
        var length = Math.Max(minimumDisplayLength, Math.Max(before, after) + 1);
        return length < hex.Length ? hex[..length] : id.ToString();
    }

    private static int CommonPrefixLength(string first, string second)
    {
        var length = 0;
        while (length < first.Length && first[length] == second[length])
        {
            length++;
        }

        return length;
    }

    private static bool IsValidPage(TimerCliRequest request) =>
        request.Limit is >= 1 and <= TimerCliProtocol.MaxListLimit
        && request.Offset is >= 0 and <= int.MaxValue - TimerCliProtocol.MaxListLimit;

    private TimerCliResponse ExecuteForTimer(string command, Guid id, out Task saved)
    {
        saved = Task.CompletedTask;
        var (timer, changed) = command switch
        {
            "status" => (this._timers.GetTimerSnapshot(id), true),
            "restart" => (this._timers.RestartSnapshot(id, out saved), true),
            "pause" => this._timers.ChangeState(id, TimerState.Paused, out saved, true),
            "resume" => this._timers.ChangeState(id, TimerState.Running, out saved, true),
            "stop" => this._timers.ChangeState(id, TimerState.Cancelled, out saved, true),
            _ => throw new UnreachableException($"Unhandled timer command '{command}'.")
        };
        if (timer is null)
        {
            return NotFound("timer", id.ToString());
        }

        var alarmPending = command == "status" && timer.State == TimerState.Finished
                                               && IsAlarmPending(timer, this._alarms.GetPendingAlarms());
        var description = Describe(timer, alarmPending);
        return changed
            ? new TimerCliResponse(true, description)
            : TimerCliResponse.Failure("invalid_state", $"Cannot {command} a {description.State} timer.");
    }

    private TimerCliResponse ExecuteForStopwatch(string command, Guid id, out Task saved)
    {
        saved = Task.CompletedTask;
        var (stopwatch, changed) = command switch
        {
            "status" => (this._stopwatches.GetStopwatchSnapshot(id), true),
            "pause" => this._stopwatches.ChangeState(id, StopwatchState.Paused, out saved, true),
            "resume" => this._stopwatches.ChangeState(id, StopwatchState.Running, out saved, true),
            "stop" => this._stopwatches.ChangeState(id, StopwatchState.Stopped, out saved, true),
            "lap" => this.RecordLap(id, out saved),
            _ => throw new UnreachableException($"Unhandled stopwatch command '{command}'.")
        };
        if (stopwatch is null)
        {
            return NotFound("stopwatch", id.ToString());
        }

        var description = Describe(stopwatch);
        return changed
            ? new TimerCliResponse(true, Stopwatch: description)
            : TimerCliResponse.Failure("invalid_state", $"Cannot {command} a {description.State} stopwatch.");
    }

    private (StopwatchInstance?, bool) RecordLap(Guid id, out Task saved)
    {
        var (stopwatch, lap) = this._stopwatches.RecordLap(id, out saved, true);
        return (stopwatch, lap is not null);
    }

    private static bool IsAlarmPending(
        TimerInstance timer,
        HashSet<(Guid TimerId, DateTimeOffset? FinishedAt)> alarms) =>
        timer.State == TimerState.Finished && alarms.Contains((timer.Id, timer.PausedAt));

    private static TimerCliTimer Describe(TimerInstance timer, bool alarmPending = false) => new(timer.Id,
        LabelFormatter.FormatTimerName(timer.Name, timer.Duration),
        timer.State == TimerState.Cancelled ? "stopped" : timer.State.ToString().ToLowerInvariant(),
        timer.Duration.TotalSeconds, timer.Remaining.TotalSeconds, timer.CreatedAt.ToUniversalTime(),
        timer.ExpectedEnd?.ToUniversalTime(), AlarmSound: AlarmSoundCatalog.Find(timer.AlarmSoundId)?.Id ?? "default",
        AlarmPending: alarmPending,
        Snoozed: timer.SnoozeDuration.HasValue && timer.State is TimerState.Running or TimerState.Paused);

    private static TimerCliStopwatch Describe(StopwatchInstance stopwatch)
    {
        var laps = stopwatch.Laps;
        var latest = laps.Count == 0 ? null : laps[^1];
        return new TimerCliStopwatch(stopwatch.Id, LabelFormatter.FormatStopwatchName(stopwatch.Name),
            stopwatch.State.ToString().ToLowerInvariant(), Math.Max(0, stopwatch.Elapsed.TotalSeconds),
            stopwatch.CreatedAt.ToUniversalTime(), laps.Count, latest is null
                ? null
                : new TimerCliLap(
                    latest.Number, Math.Max(0, latest.LapTime.TotalSeconds), Math.Max(0, latest.TotalTime.TotalSeconds),
                    latest.RecordedAt.ToUniversalTime()));
    }

    public void Dispose()
    {
        this._lifetime.Cancel();
        try
        {
            this._listener.GetAwaiter().GetResult();
        }
        finally
        {
            this._lifetime.Dispose();
        }
    }
}