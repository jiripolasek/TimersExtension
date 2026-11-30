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
        Manage countdowns and stopwatches in Timers for Command Palette.

        Usage:
          cmdpal-timers [--json] timer start [--] "<timer query>" [--sound <sound-id>]
          cmdpal-timers [--json] timer start --seconds <seconds> [--name "<name>"] [--sound <sound-id>]
          cmdpal-timers [--json] timer list [--all] [--limit <1-100>] [--offset <count>]
          cmdpal-timers [--json] timer status|pause|resume|stop|restart <id>
          cmdpal-timers [--json] timer wait <id> [--timeout <seconds>]
          cmdpal-timers [--json] timer extend <id> <duration>
          cmdpal-timers [--json] timer dismiss [<timer-id>]
          cmdpal-timers [--json] template list [--limit <1-100>] [--offset <count>]
          cmdpal-timers [--json] template start <id>
          cmdpal-timers [--json] stopwatch start [--name "<name>"]
          cmdpal-timers [--json] stopwatch list [--all] [--limit <1-100>] [--offset <count>]
          cmdpal-timers [--json] stopwatch status|pause|resume|stop|lap <id>
          cmdpal-timers --help

        Timer commands also work without the timer prefix.
        Timer list includes running and paused timers (including snoozes) and pending alarms.
        Stopwatch list includes running and paused stopwatches. Use --all to include history.
        Lists show at least four ID characters. Use a full ID or an unambiguous prefix.
        Dismiss without an ID clears the current alarm with sound enabled.
        Use --sound silent for notifications without audio.

        Examples:
          cmdpal-timers timer start "Eggs 7m" --sound silent
          cmdpal-timers timer start "until 15:30"
          cmdpal-timers --json timer start --seconds 420 --name "Eggs"
          cmdpal-timers --json timer list --all
          cmdpal-timers stopwatch start --name "Egg prep"

        Project homepage
          https://timers.jiripolasek.com/
        """;

    public static bool IsHelp(string[] args) => args is ["--help" or "-h" or "help"]
        or ["timer" or "stopwatch" or "template", "--help" or "-h"]
        or ["template", "start" or "list", "--help" or "-h"]
        or ["stopwatch", "start" or "list" or "status" or "pause" or "resume" or "stop" or "lap", "--help" or "-h"]
        || args is [var command, "--help" or "-h"] && IsTimerCommand(command)
        || args is ["timer", var timerCommand, "--help" or "-h"] && IsTimerCommand(timerCommand);

    private static bool IsTimerCommand(string command) =>
        command is "start" or "list" or "status" or "pause" or "resume" or "stop" or "restart" or "wait" or "extend"
            or "dismiss";

    public static TimerCliRequest? Parse(string[] args) => args switch
    {
        ["timer", var command, ..] when IsTimerCommand(command) => Parse(args[1..]),
        ["start", .. var options] => ParseStart(options),
        ["list", .. var options] => ParseList("list", options),
        ["status" or "pause" or "resume" or "stop" or "restart" or "dismiss", var id] => ParseId(args[0], id),
        ["wait", var id] => ParseId("wait", id),
        ["wait", var id, "--timeout", var seconds] when
            int.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var timeout)
            && timeout is >= 1 and <= TimerCliProtocol.MaxWaitSeconds && ParseId("wait", id) is { } wait =>
            wait with { Seconds = timeout },
        ["extend", var id, var duration] when TimerCliProtocol.IsValidInput(duration) &&
            ParseId("extend", id) is { } extend => extend with { Query = duration },
        ["dismiss"] => new TimerCliRequest("dismiss"),
        ["template", "list", .. var options] => ParseList("template list", options),
        ["template", "start", var id] => ParseId("template start", id),
        ["stopwatch", "start"] => new TimerCliRequest("stopwatch start"),
        ["stopwatch", "start", "--name", var name] when TimerCliProtocol.IsValidInput(name) =>
            new TimerCliRequest("stopwatch start", Name: name),
        ["stopwatch", "list", .. var options] => ParseList("stopwatch list", options),
        ["stopwatch", "status" or "pause" or "resume" or "stop" or "lap", var id] =>
            ParseId($"stopwatch {args[1]}", id),
        _ => null
    };

    private static TimerCliRequest? ParseStart(string[] options)
    {
        string? sound = null;
        if (options is [.., "--sound", var selectedSound])
        {
            if (!TimerCliProtocol.IsValidInput(selectedSound))
            {
                return null;
            }

            sound = selectedSound;
            options = options[..^2];
        }

        return options switch
        {
            ["--seconds", var seconds] => ParseSeconds(seconds, null, sound),
            ["--seconds", var seconds, "--name", var name] => ParseSeconds(seconds, name, sound),
            ["--", var query] when TimerCliProtocol.IsValidInput(query) =>
                new TimerCliRequest("start", Query: query, Sound: sound),
            [var query] when !query.StartsWith('-') && TimerCliProtocol.IsValidInput(query) =>
                new TimerCliRequest("start", Query: query, Sound: sound),
            _ => null
        };
    }

    private static TimerCliRequest? ParseId(string command, string value)
    {
        if (Guid.TryParseExact(value, "D", out var id) || Guid.TryParseExact(value, "N", out id))
        {
            return id == Guid.Empty ? null : new TimerCliRequest(command, Id: id);
        }

        return TimerCliProtocol.NormalizeIdPrefix(value) is { } prefix
            ? new TimerCliRequest(command, IdPrefix: prefix)
            : null;
    }

    private static TimerCliRequest? ParseSeconds(string seconds, string? name, string? sound) =>
        long.TryParse(seconds, NumberStyles.None, CultureInfo.InvariantCulture, out var duration) && duration > 0
        && (name is null || TimerCliProtocol.IsValidInput(name))
            ? new TimerCliRequest("start", Seconds: duration, Name: name, Sound: sound)
            : null;

    private static TimerCliRequest? ParseList(string command, string[] options)
    {
        var all = false;
        int? limit = null;
        int? offset = null;
        for (var i = 0; i < options.Length; i++)
        {
            switch (options[i])
            {
                case "--all" when !all && command != "template list":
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

        return new TimerCliRequest(command, All: all, Offset: offset ?? 0,
            Limit: limit ?? TimerCliProtocol.DefaultListLimit);
    }
}
