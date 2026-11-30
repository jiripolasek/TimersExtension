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
using JPSoftworks.TimersExtension.Cli;
using JPSoftworks.TimersExtension.Services;

Console.OutputEncoding = new UTF8Encoding(false);
var jsonOutput = args is ["--json", ..] || args is [.., "--json"] and not [.., "--name", "--json"];
var arguments = args is ["--json", ..] ? args[1..] : jsonOutput ? args[..^1] : args;
if ((!jsonOutput && arguments.Length == 0) || CliArguments.IsHelp(arguments))
{
    Console.WriteLine(CliArguments.Usage);
    return 0;
}

if (CliArguments.Parse(arguments) is not { } request)
{
    return Fail(TimerCliResponse.Failure("invalid_arguments",
        "Invalid command or arguments. Run cmdpal-timers --help for usage."));
}

using var pipe = new NamedPipeClientStream(".", TimerCliProtocol.PipeName, PipeDirection.InOut,
    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
try
{
    try
    {
        await pipe.ConnectAsync(250);
    }
    catch (TimeoutException)
    {
        if (!jsonOutput && !Console.IsOutputRedirected && !Console.IsErrorRedirected)
        {
            Console.Error.WriteLine("Starting Command Palette in the background...");
        }

        using var launch = Process.Start(new ProcessStartInfo("x-cmdpal://background") { UseShellExecute = true });
        await pipe.ConnectAsync(30000);
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or Win32Exception)
{
    return Fail(TimerCliResponse.Failure("host_unavailable",
        "Could not reach Timers. Check that PowerToys Command Palette and the Timers extension are enabled."));
}

try
{
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
    var json = TimerCliJsonContext.Default;
    await TimerCliProtocol.WriteAsync(pipe, request, json.TimerCliRequest, TimerCliProtocol.MaxRequestBytes,
        timeout.Token);
    var response = await TimerCliProtocol.ReadAsync(pipe, json.TimerCliResponse, TimerCliProtocol.MaxResponseBytes,
        timeout.Token);
    if (response.SchemaVersion == TimerCliProtocol.SchemaVersion)
    {
        if (!response.Ok && response.Error is not null)
        {
            return Fail(response);
        }

        if (response.Ok && (request.Command == "list" ? response.Timers is not null : response.Timer is not null))
        {
            if (jsonOutput)
            {
                Console.WriteLine(JsonSerializer.Serialize(response, json.TimerCliResponse));
            }
            else
            {
                WriteResult(request.Command, response);
            }

            return 0;
        }
    }
}
catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException or OperationCanceledException)
{
}

return Fail(TimerCliResponse.Failure("request_unconfirmed",
    "Could not confirm the request. Check the Timers list before retrying a change."));

int Fail(TimerCliResponse failure)
{
    var error = failure.Error!;
    Console.Error.WriteLine(jsonOutput
        ? JsonSerializer.Serialize(failure, TimerCliJsonContext.Default.TimerCliResponse)
        : error.Message);
    return error.ExitCode;
}

static void WriteResult(string command, TimerCliResponse response)
{
    if (response.Timers is { } timers)
    {
        if (timers.Length == 0)
        {
            Console.WriteLine("No timers on this page.");
        }
        else
        {
            Console.WriteLine($"{"Timer ID",-36}  {"State",-8}  {"Remaining",10}  Name");
        }

        foreach (var item in timers)
        {
            Console.WriteLine($"{item.Id}  {item.State,-8}  {FormatDuration(item.RemainingSeconds),10}  {DisplayName(item)}");
        }

        if (response.NextOffset is { } nextOffset)
        {
            Console.WriteLine($"More timers available. Use --offset {nextOffset} with the same list options.");
        }

        return;
    }

    var timer = response.Timer!;
    var name = DisplayName(timer);
    var action = command switch
    {
        "start" => $"Started {name}.",
        "pause" => $"Paused {name}.",
        "resume" => $"Resumed {name}.",
        "stop" => $"Stopped {name}.",
        "restart" => $"Restarted {name}.",
        _ => $"{name} ({timer.State})"
    };
    Console.WriteLine(action);
    Console.WriteLine($"Timer ID: {timer.Id}");
    Console.WriteLine($"Duration: {FormatDuration(timer.DurationSeconds)}");
    Console.WriteLine($"Remaining: {FormatDuration(timer.RemainingSeconds)}");
    if (timer.EndsAtUtc is { } end)
    {
        Console.WriteLine($"Ends at: {end.ToLocalTime().ToString("G", CultureInfo.CurrentCulture)}");
    }
}

static string DisplayName(TimerCliTimer timer) =>
    new(timer.Name.Select(static character => char.IsControl(character) ? ' ' : character).ToArray());

static string FormatDuration(double seconds)
{
    var rounded = Math.Ceiling(seconds);
    return rounded >= TimeSpan.MaxValue.TotalSeconds
        ? $"{rounded:F0} s"
        : TimeSpan.FromSeconds(rounded).ToString("c", CultureInfo.InvariantCulture);
}