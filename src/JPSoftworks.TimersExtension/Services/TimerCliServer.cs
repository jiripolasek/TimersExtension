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

    public TimerCliServer(TimerScheduler scheduler, string pipeName = TimerCliProtocol.PipeName)
    {
        this._listener = Task.Run(() => ListenAsync(scheduler, pipeName, this._lifetime.Token));
    }

    private static async Task ListenAsync(TimerScheduler scheduler, string pipeName, CancellationToken stopping)
    {
        try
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
                    var response = Execute(scheduler, request);
                    await TimerCliProtocol.WriteAsync(pipe, response, json.TimerCliResponse,
                        TimerCliProtocol.MaxResponseBytes, requestToken).ConfigureAwait(false);
                    // Disconnect would discard a response the client has not read yet.
                    await pipe.ReadAsync(new byte[1], requestToken).ConfigureAwait(false);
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
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not host the timer CLI pipe: {0}", ex.Message);
        }
    }

    private static TimerCliResponse Execute(TimerScheduler scheduler, TimerCliRequest request)
    {
        switch (request.Command)
        {
            case "start":
                return StartTimer(scheduler, request);
            case "list":
                return ListTimers(scheduler, request);
            case "status" or "pause" or "resume" or "stop" or "restart":
                return request.Id is { } id && id != Guid.Empty
                    ? ExecuteForTimer(scheduler, request.Command, id)
                    : TimerCliResponse.Failure("invalid_arguments", "Enter a timer ID from the list command.");
            default:
                return TimerCliResponse.Failure("invalid_arguments", "Unknown timer command.");
        }
    }

    private static TimerCliResponse StartTimer(TimerScheduler scheduler, TimerCliRequest request)
    {
        try
        {
            if (request is { Seconds: > 0, Query: null }
                && (request.Name is null || TimerCliProtocol.IsValidInput(request.Name)))
            {
                var definition = new TimerDefinition(request.Name?.Trim() ?? string.Empty,
                    TimeSpan.FromSeconds(request.Seconds.Value));
                return new TimerCliResponse(true, Timer: Describe(scheduler.StartTimerSnapshot(definition)));
            }

            if (request is { Seconds: null, Name: null } && TimerCliProtocol.IsValidInput(request.Query)
                && TimerCreationQueryParser.TryParse(request.Query!, out var creation))
            {
                var definition = new TimerDefinition(creation.Name ?? string.Empty, creation.Duration);
                return new TimerCliResponse(true, Timer: Describe(scheduler.StartTimerSnapshot(definition)));
            }
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or OverflowException)
        {
            return TimerCliResponse.Failure("invalid_timer", "The duration exceeds the supported range.");
        }

        return TimerCliResponse.Failure("invalid_timer",
            "Enter a timer such as \"Eggs 4m\" or \"until 15:30\", or use --seconds with a positive whole number.");
    }

    private static TimerCliResponse ListTimers(TimerScheduler scheduler, TimerCliRequest request)
    {
        if (request.Limit is < 1 or > TimerCliProtocol.MaxListLimit
            || request.Offset is < 0 or > int.MaxValue - TimerCliProtocol.MaxListLimit)
        {
            return TimerCliResponse.Failure("invalid_arguments", "Enter a valid list limit and offset.");
        }

        var timers = scheduler.GetTimerPage(request.All, request.Offset, request.Limit + 1);
        return new TimerCliResponse(true,
            Timers: timers.Take(request.Limit).Select(Describe).ToArray(),
            NextOffset: timers.Length > request.Limit ? request.Offset + request.Limit : null);
    }

    private static TimerCliResponse ExecuteForTimer(TimerScheduler scheduler, string command, Guid id)
    {
        var (timer, changed) = command switch
        {
            "status" => (scheduler.GetTimerSnapshot(id), true),
            "restart" => (scheduler.RestartSnapshot(id), true),
            "pause" => scheduler.ChangeState(id, TimerState.Paused, snapshot: true),
            "resume" => scheduler.ChangeState(id, TimerState.Running, snapshot: true),
            _ => scheduler.ChangeState(id, TimerState.Cancelled, snapshot: true)
        };
        if (timer is null)
        {
            return TimerCliResponse.Failure("timer_not_found", $"Timer {id} was not found.");
        }

        var description = Describe(timer);
        return changed
            ? new TimerCliResponse(true, Timer: description)
            : TimerCliResponse.Failure("invalid_state", $"Cannot {command} a {description.State} timer.");
    }

    private static TimerCliTimer Describe(TimerInstance timer) => new(timer.Id,
        LabelFormatter.FormatTimerName(timer.Name, timer.Duration),
        timer.State == TimerState.Cancelled ? "stopped" : timer.State.ToString().ToLowerInvariant(),
        timer.Duration.TotalSeconds, timer.Remaining.TotalSeconds, timer.CreatedAt.ToUniversalTime(),
        timer.ExpectedEnd?.ToUniversalTime());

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