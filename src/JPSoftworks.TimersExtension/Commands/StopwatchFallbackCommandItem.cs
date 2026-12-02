// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Commands;

internal sealed partial class StopwatchFallbackCommandItem : CommandItem, IFallbackCommandItem, IFallbackHandler
{
    private readonly StopwatchFallbackCommand _command;
    private readonly bool _requirePrefix;

    public IFallbackHandler FallbackHandler { get; set; }
    public string DisplayTitle => Strings.Action_StartStopwatch;

    public StopwatchFallbackCommandItem(StopwatchScheduler scheduler, bool requirePrefix = false)
        : this(new StopwatchFallbackCommand(scheduler), requirePrefix)
    {
    }

    private StopwatchFallbackCommandItem(StopwatchFallbackCommand command, bool requirePrefix)
        : base(command)
    {
        this._command = command;
        this._requirePrefix = requirePrefix;
        this.Icon = Icons.NewStopwatch;
        this.FallbackHandler = this;
        this.UpdateQuery(string.Empty);
    }

    public void UpdateQuery(string query)
    {
        var trimmedQuery = query.Trim();
        var name = this._requirePrefix
            ? GetExplicitName(trimmedQuery)
            : DurationParser.TryParse(trimmedQuery, out _)
                ? string.Empty
                : trimmedQuery;

        this._command.UpdateName(name);
        // The host uses the command name when the result title is empty.
        this._command.Name = name is null ? string.Empty : Strings.Action_StartStopwatch;
        this.Title = name switch
        {
            null => string.Empty,
            "" => Strings.Action_StartStopwatch,
            _ => ResourceFormatter.Format(Strings.Fallback_StartStopwatchNamedFormat, name)
        };
    }

    private static string? GetExplicitName(string query) =>
        TimerParsingResources.TrimCommandPrefix(query, TimerParsingResources.Current.StopwatchPrefixes,
            TimerParsingResources.Invariant.StopwatchPrefixes, TimerParsingResources.UICulture);
}