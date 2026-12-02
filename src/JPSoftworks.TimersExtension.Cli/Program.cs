// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Cli;

internal static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var jsonOutput = args is ["--json", ..] || args is [.., "--json"] and not [.., "--name", "--json"];
        // Keep redirected text in the caller's encoding and write redirected JSON as BOM-free UTF-8.
        if (Console.IsOutputRedirected)
        {
            Console.SetOut(jsonOutput
                ? new StreamWriter(Console.OpenStandardOutput()) { AutoFlush = true }
                : Console.Out);
        }

        if (Console.IsErrorRedirected)
        {
            Console.SetError(jsonOutput
                ? new StreamWriter(Console.OpenStandardError()) { AutoFlush = true }
                : Console.Error);
        }

        // Attached streams use WriteConsoleW without changing the caller's console code page.
        Console.OutputEncoding = Encoding.Unicode;
        var arguments = args is ["--json", ..] ? args[1..] : jsonOutput ? args[..^1] : args;
        var help = args.Length == 0 ? CliArguments.Usage : CliArguments.GetHelp(arguments);
        if (help is not null)
        {
            Console.WriteLine(help);
            return 0;
        }

        if (CliArguments.Parse(arguments) is not { } request)
        {
            return Fail(TimerCliResponse.Failure("invalid_arguments",
                "Invalid command or arguments. Run cmdpal-timers --help for usage."), jsonOutput);
        }

        var result = request.Command == "wait"
            ? await WaitAsync(request, jsonOutput)
            : await SendAsync(request, jsonOutput, CancellationToken.None);
        if (!result.Ok)
        {
            return Fail(result, jsonOutput);
        }

        if (jsonOutput)
        {
            Console.WriteLine(JsonSerializer.Serialize(result, TimerCliJsonContext.Default.TimerCliResponse));
        }
        else
        {
            WriteResult(request.Command, result);
            if (result.SavePending)
            {
                Console.Error.WriteLine("Change applied. Saving is still pending.");
            }
        }

        return 0;
    }

    private static async Task<TimerCliResponse> WaitAsync(TimerCliRequest target, bool jsonOutput)
    {
        using var canceled = new CancellationTokenSource();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(canceled.Token);
        if (target.Seconds is { } seconds)
        {
            wait.CancelAfter(TimeSpan.FromSeconds(seconds));
        }

        void OnCancel(object? sender, ConsoleCancelEventArgs eventArgs)
        {
            eventArgs.Cancel = true;
            canceled.Cancel();
        }

        Console.CancelKeyPress += OnCancel;
        try
        {
            if (!jsonOutput && !Console.IsOutputRedirected && !Console.IsErrorRedirected)
            {
                Console.Error.WriteLine("Waiting for the timer to finish. Press Ctrl+C to cancel the wait.");
            }

            var firstCheck = true;
            return await TimerCliWait.RunAsync(target, (query, token) =>
            {
                var launchHost = firstCheck;
                firstCheck = false;
                return SendAsync(query, jsonOutput, token, launchHost);
            }, wait.Token);
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested)
        {
            return canceled.IsCancellationRequested
                ? TimerCliResponse.Failure("wait_canceled", "Stopped waiting for the timer.")
                : TimerCliResponse.Failure("wait_timeout", "The timer did not finish before the wait timeout.");
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
        }
    }

    private static async Task<TimerCliResponse> SendAsync(
        TimerCliRequest command,
        bool jsonOutput,
        CancellationToken cancellationToken,
        bool launchHost = true)
    {
        using var pipe = new NamedPipeClientStream(".", TimerCliProtocol.PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            try
            {
                await pipe.ConnectAsync(launchHost ? 250 : 5000, cancellationToken);
            }
            catch (TimeoutException) when (launchHost)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!jsonOutput && !Console.IsOutputRedirected && !Console.IsErrorRedirected)
                {
                    Console.Error.WriteLine("Starting Command Palette in the background...");
                }

                using var launch
                    = Process.Start(new ProcessStartInfo("x-cmdpal://background") { UseShellExecute = true });
                await pipe.ConnectAsync(30000, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException
                                       or Win32Exception)
        {
            return TimerCliResponse.Failure("host_unavailable",
                "Could not reach Timers. Check that PowerToys Command Palette and the Timers extension are enabled.");
        }

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            var json = TimerCliJsonContext.Default;
            await TimerCliProtocol.WriteAsync(pipe, command, json.TimerCliRequest, TimerCliProtocol.MaxRequestBytes,
                timeout.Token);
            var response = await TimerCliProtocol.ReadAsync(pipe, json.TimerCliResponse,
                TimerCliProtocol.MaxResponseBytes,
                timeout.Token);
            if (response.SchemaVersion == TimerCliProtocol.SchemaVersion &&
                (response.Ok ? HasExpectedResult(command.Command, response) : response.Error is not null))
            {
                return response;
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
        }

        return TimerCliResponse.Failure("request_unconfirmed",
            "Could not confirm the request. Check the timer, alarm, or stopwatch before retrying a change.");
    }

    private static int Fail(TimerCliResponse failure, bool jsonOutput)
    {
        var error = failure.Error!;
        Console.Error.WriteLine(jsonOutput
            ? JsonSerializer.Serialize(failure, TimerCliJsonContext.Default.TimerCliResponse)
            : error.Message);
        return error.ExitCode;
    }

    private static void WriteResult(string command, TimerCliResponse response)
    {
        if (response.Timers is { } timers)
        {
            WriteList("Timer", "timers", "State", "Remaining", timers.Select(item =>
                    (item.ShortId ?? item.Id.ToString(), DescribeTimerState(item),
                        FormatDuration(item.RemainingSeconds),
                        item.Name)),
                response.NextOffset);
            return;
        }

        if (response.Stopwatches is { } watches)
        {
            WriteList("Stopwatch", "stopwatches", "State", "Elapsed", watches.Select(item =>
                    (item.ShortId ?? item.Id.ToString(), item.State, FormatElapsed(item.ElapsedSeconds), item.Name)),
                response.NextOffset);
            return;
        }

        if (response.Templates is { } templates)
        {
            WriteList("Template", "templates", "Sound", "Duration", templates.Select(item =>
                (item.ShortId, item.AlarmSound, FormatDuration(item.DurationSeconds), item.Name)), response.NextOffset);
            return;
        }

        if (response.Stopwatch is { } stopwatch)
        {
            var name = DisplayName(stopwatch.Name);
            Console.WriteLine(command == "stopwatch lap"
                ? $"Recorded lap {stopwatch.LastLap?.Number} for {name}."
                : DescribeAction(command["stopwatch ".Length..], name, stopwatch.State));
            Console.WriteLine($"Stopwatch ID: {stopwatch.Id}");
            Console.WriteLine($"Elapsed: {FormatElapsed(stopwatch.ElapsedSeconds)}");
            Console.WriteLine($"Laps: {stopwatch.LapCount}");
            if (stopwatch.LastLap is { } lap)
            {
                Console.WriteLine($"Latest lap: {FormatElapsed(lap.LapSeconds)}");
            }

            return;
        }

        if (response.DismissedTimerId is { } dismissedTimerId)
        {
            Console.WriteLine($"Dismissed alarm for timer {dismissedTimerId}.");
            return;
        }

        var timer = response.Timer!;
        Console.WriteLine(DescribeAction(command, DisplayName(timer.Name), DescribeTimerState(timer)));
        Console.WriteLine($"Timer ID: {timer.Id}");
        Console.WriteLine($"Duration: {FormatDuration(timer.DurationSeconds)}");
        Console.WriteLine($"Remaining: {FormatDuration(timer.RemainingSeconds)}");
        if (timer.AlarmSound is { } alarmSound)
        {
            Console.WriteLine($"Alarm sound: {alarmSound}");
        }

        if (timer.EndsAtUtc is { } end)
        {
            Console.WriteLine($"Ends at: {end.ToLocalTime().ToString("G", CultureInfo.CurrentCulture)}");
        }
    }

    private static bool HasExpectedResult(string command, TimerCliResponse response) => command switch
    {
        "list" => response.Timers is not null,
        "dismiss" => response.DismissedTimerId.HasValue,
        "stopwatch list" => response.Stopwatches is not null,
        "template list" => response.Templates is not null,
        _ when command.StartsWith("stopwatch ", StringComparison.Ordinal) => response.Stopwatch is not null,
        _ => response.Timer is not null
    };

    private static string DescribeAction(string command, string name, string state) => command switch
    {
        "start" or "template start" => $"Started {name}.",
        "pause" => $"Paused {name}.",
        "resume" => $"Resumed {name}.",
        "stop" => $"Stopped {name}.",
        "restart" => $"Restarted {name}.",
        "extend" => $"Extended {name}.",
        "wait" => $"Finished {name}.",
        _ => $"{name} ({state})"
    };

    private static string DescribeTimerState(TimerCliTimer timer) => timer switch
    {
        { AlarmPending: true } => "alarm pending",
        { Snoozed: true, State: "paused" } => "snooze paused",
        { Snoozed: true } => "snoozed",
        _ => timer.State
    };

    private static void WriteList(
        string kind,
        string plural,
        string stateLabel,
        string timeLabel,
        IEnumerable<(string Id, string State, string Time, string Name)> rows,
        int? nextOffset)
    {
        var page = rows.ToArray();
        if (page.Length == 0)
        {
            Console.WriteLine($"No {plural} on this page.");
            return;
        }

        var idLabel = $"{kind} ID";
        var idWidth = Math.Max(idLabel.Length, page.Max(static item => item.Id.Length));
        Console.WriteLine($"{idLabel.PadRight(idWidth)}  {stateLabel,-13}  {timeLabel,12}  Name");
        foreach (var (id, state, time, name) in page)
        {
            Console.WriteLine($"{id.PadRight(idWidth)}  {state,-13}  {time,12}  {DisplayName(name)}");
        }

        if (nextOffset is { } offset)
        {
            Console.WriteLine($"More results available. Use --offset {offset} with the same list options.");
        }
    }

    private static string DisplayName(string name) =>
        new(name.Select(static character => char.IsControl(character) ? ' ' : character).ToArray());

    private static string FormatElapsed(double seconds)
    {
        if (seconds >= TimeSpan.MaxValue.TotalSeconds)
        {
            return $"{seconds:F3} s";
        }

        var elapsed = TimeSpan.FromSeconds(seconds);
        return elapsed.ToString(elapsed.Days == 0 ? @"hh\:mm\:ss\.fff" : @"d\.hh\:mm\:ss\.fff",
            CultureInfo.InvariantCulture);
    }

    private static string FormatDuration(double seconds)
    {
        var rounded = Math.Ceiling(seconds);
        return rounded >= TimeSpan.MaxValue.TotalSeconds
            ? $"{rounded:F0} s"
            : TimeSpan.FromSeconds(rounded).ToString("c", CultureInfo.InvariantCulture);
    }
}