// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Globalization;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Cli;

internal static class CliArguments
{
    public const string Usage = """
        Manage countdowns in Timers for Command Palette.

        Usage:
          cmdpal-timers [--json] start [--] "<timer query>"
          cmdpal-timers [--json] start --seconds <seconds> [--name "<name>"]
          cmdpal-timers [--json] list [--all] [--limit <1-100>] [--offset <count>]
          cmdpal-timers [--json] status|pause|resume|stop|restart <timer-id>
          cmdpal-timers --help

        List shows running and paused timers by default. Use --all to include history.
        Copy a full timer ID from start or list to use with the other commands.

        Examples:
          cmdpal-timers start "Eggs 4m"
          cmdpal-timers start "until 15:30"
          cmdpal-timers --json start --seconds 240 --name "Eggs"
          cmdpal-timers --json list --all
        """;

    public static bool IsHelp(string[] args) => args is ["--help" or "-h" or "help"]
        or ["start" or "list" or "status" or "pause" or "resume" or "stop" or "restart", "--help" or "-h"];

    public static TimerCliRequest? Parse(string[] args) => args switch
    {
        ["start", "--seconds", var seconds] => ParseSeconds(seconds, null),
        ["start", "--seconds", var seconds, "--name", var name] => ParseSeconds(seconds, name),
        ["start", "--", var query] when TimerCliProtocol.IsValidInput(query) =>
            new TimerCliRequest("start", Query: query),
        ["start", var query] when !query.StartsWith('-') && TimerCliProtocol.IsValidInput(query) =>
            new TimerCliRequest("start", Query: query),
        ["list", .. var options] => ParseList(options),
        ["status" or "pause" or "resume" or "stop" or "restart", var id]
            when Guid.TryParseExact(id, "D", out var timerId) && timerId != Guid.Empty =>
            new TimerCliRequest(args[0], Id: timerId),
        _ => null
    };

    private static TimerCliRequest? ParseSeconds(string seconds, string? name) =>
        long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var duration) && duration > 0
        && (name is null || TimerCliProtocol.IsValidInput(name))
            ? new TimerCliRequest("start", Seconds: duration, Name: name)
            : null;

    private static TimerCliRequest? ParseList(string[] options)
    {
        var all = false;
        int? limit = null;
        int? offset = null;
        for (var i = 0; i < options.Length; i++)
        {
            switch (options[i])
            {
                case "--all" when !all:
                    all = true;
                    break;
                case "--limit" when limit is null && i + 1 < options.Length
                    && int.TryParse(options[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var count)
                    && count is >= 1 and <= TimerCliProtocol.MaxListLimit:
                    limit = count;
                    break;
                case "--offset" when offset is null && i + 1 < options.Length
                    && int.TryParse(options[++i], NumberStyles.None, CultureInfo.InvariantCulture, out var skip)
                    && skip <= int.MaxValue - TimerCliProtocol.MaxListLimit:
                    offset = skip;
                    break;
                default:
                    return null;
            }
        }

        return new TimerCliRequest("list", All: all, Offset: offset ?? 0,
            Limit: limit ?? TimerCliProtocol.DefaultListLimit);
    }
}