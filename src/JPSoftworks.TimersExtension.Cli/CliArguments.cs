// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Globalization;
using System.Linq;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Cli;

internal static class CliArguments
{
    public const string Usage = """
                                Manage countdowns and stopwatches in Timers for Command Palette.
                                Also available as jpsw-timers.

                                Usage
                                  cmdpal-timers [--json] <group> <command> [<args>]

                                Command groups
                                  timer       Manage countdowns and alarms.
                                  stopwatch   Manage stopwatches and laps.
                                  template    List and start saved timer templates.

                                Run a group by itself for its command list, or add --help to a command.
                                Timer commands also work without the timer prefix.

                                Examples
                                  cmdpal-timers timer
                                  cmdpal-timers timer start --help
                                  cmdpal-timers timer start "Eggs 7m"

                                Learn more
                                  https://timers.jiripolasek.com/
                                """;

    private const string PagingArguments = "[--limit <count>] [--offset <count>]";
    private const string PagingDetails = "The limit defaults to 50 (range 1 to 100). The offset defaults to 0.";

    private static readonly CommandHelp[] TimerCommands =
    [
        new("start",
            "[--] \"<timer query>\" [--sound <sound-id>]\n--seconds <seconds> [--name \"<name>\"] [--sound <sound-id>]",
            "Start a countdown.",
            """
            Enter a query like "Eggs 7m" or "until 15:30", or use --seconds with a positive whole number.
            Put -- before a query that begins with a hyphen. Use --sound silent for an alarm without audio.
            """),
        new("list", "[--all] " + PagingArguments, "List running and paused timers and pending alarms.",
            "Use --all to include timer history. " + PagingDetails),
        new("status", "<timer-id>", "Show a timer's state and remaining time."),
        new("pause", "<timer-id>", "Pause a running timer."),
        new("resume", "<timer-id>", "Resume a paused timer."),
        new("stop", "<timer-id>", "Stop a running or paused timer and keep it in history."),
        new("restart", "<timer-id>", "Restart a timer from its original duration."),
        new("wait", "<timer-id> [--timeout <seconds>]", "Wait for a timer to finish.",
            "Use --timeout to limit the wait, including time to connect. Ctrl+C cancels the wait and leaves the timer alone."),
        new("extend", "<timer-id> <duration>", "Add time to a timer.",
            "Use a duration like 1m. A paused timer stays paused, and a finished timer runs for the added time."),
        new("dismiss", "[<timer-id>]", "Dismiss an alarm.",
            "Use a full ID or a unique prefix. Omit it to dismiss the current audio alarm, or the most recent pending alarm.")
    ];

    private static readonly CommandHelp[] StopwatchCommands =
    [
        new("start", "[--name \"<name>\"]", "Start a stopwatch."),
        new("list", "[--all] " + PagingArguments, "List running and paused stopwatches.",
            "Use --all to include stopwatch history. " + PagingDetails),
        new("status", "<stopwatch-id>", "Show a stopwatch's state, elapsed time, and latest lap."),
        new("pause", "<stopwatch-id>", "Pause a running stopwatch."),
        new("resume", "<stopwatch-id>", "Start a pending stopwatch or resume a paused one."),
        new("stop", "<stopwatch-id>", "Stop a stopwatch and keep its elapsed time and laps."),
        new("lap", "<stopwatch-id>", "Record a lap on a running stopwatch.")
    ];

    private static readonly CommandHelp[] TemplateCommands =
    [
        new("list", PagingArguments, "List saved timer templates and their alarm sounds.", PagingDetails),
        new("start", "<template-id>", "Start a countdown from a saved timer template.")
    ];

    public static string? GetHelp(string[] args) => args switch
    {
        ["--help" or "-h" or "help"] => Usage,
        [var group] => GetGroupHelp(group),
        [var name, "--help" or "-h"] => GetGroupHelp(name) ?? GetCommandHelp("timer", name),
        [var group, var name, "--help" or "-h"] => GetCommandHelp(group, name),
        _ => null
    };

    private static (string Title, CommandHelp[] Commands)? GetHelpGroup(string group) => group switch
    {
        "timer" => ("Manage countdowns and alarms.", TimerCommands),
        "stopwatch" => ("Manage stopwatches and laps.", StopwatchCommands),
        "template" => ("Use saved timer templates.", TemplateCommands),
        _ => null
    };

    private static string? GetGroupHelp(string group)
    {
        if (GetHelpGroup(group) is not { } info)
        {
            return null;
        }

        var commands = string.Join(Environment.NewLine,
            info.Commands.Select(static command => $"  {command.Name,-10} {command.Summary}"));
        return $"""
                {info.Title}

                Usage
                  cmdpal-timers [--json] {group} <command> [<args>]

                Commands
                {commands}

                Use a full ID or a unique prefix from {group} list.
                Run cmdpal-timers {group} <command> --help for details.
                """;
    }

    private static string? GetCommandHelp(string group, string name)
    {
        if (GetHelpGroup(group)?.Commands.FirstOrDefault(command => command.Name == name) is not { } commandHelp)
        {
            return null;
        }

        var lines = commandHelp.Arguments.Split('\n')
            .Select(arguments => $"  cmdpal-timers [--json] {group} {name} {arguments}");
        var text = $"""
                    {commandHelp.Summary}

                    Usage
                    {string.Join(Environment.NewLine, lines)}
                    """;
        return commandHelp.Details is { } details ? text + Environment.NewLine + Environment.NewLine + details : text;
    }

    public static TimerCliRequest? Parse(string[] args) => args switch
    {
        ["timer", var name, ..] when TimerCommands.Any(command => command.Name == name) => Parse(args[1..]),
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
                new TimerCliRequest("start", query, Sound: sound),
            [var query] when !query.StartsWith('-') && TimerCliProtocol.IsValidInput(query) =>
                new TimerCliRequest("start", query, Sound: sound),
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
                                                  && int.TryParse(options[++i], NumberStyles.None,
                                                      CultureInfo.InvariantCulture, out var count)
                                                  && count is >= 1 and <= TimerCliProtocol.MaxListLimit:
                    limit = count;
                    break;
                case "--offset" when offset is null && i + 1 < options.Length
                                                    && int.TryParse(options[++i], NumberStyles.None,
                                                        CultureInfo.InvariantCulture, out var skip)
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

    private sealed record CommandHelp
    {
        public string Name { get; }
        public string Arguments { get; }
        public string Summary { get; }
        public string? Details { get; }

        public CommandHelp(string Name, string Arguments, string Summary, string? Details = null)
        {
            this.Name = Name;
            this.Arguments = Arguments;
            this.Summary = Summary;
            this.Details = Details;
        }

        public void Deconstruct(out string Name, out string Arguments, out string Summary, out string? Details)
        {
            Name = this.Name;
            Arguments = this.Arguments;
            Summary = this.Summary;
            Details = this.Details;
        }
    }
}