// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Commands;

internal sealed partial class StopwatchFallbackCommand : InvokableCommand
{
    private readonly StopwatchScheduler _scheduler;
    private string? _name;

    public StopwatchFallbackCommand(StopwatchScheduler scheduler)
    {
        this._scheduler = scheduler;
        this.Id = CommandIds.StopwatchFallback;
        this.Name = Strings.Action_StartStopwatch;
        this.Icon = Icons.NewStopwatch;
    }

    public void UpdateName(string? name) => this._name = name;

    public override CommandResult Invoke()
    {
        var name = this._name;
        if (name is null)
        {
            return CommandResult.KeepOpen();
        }

        this._scheduler.CreateAndStart(name.Length == 0 ? null : name);
        return CommandResult.ShowToast(new ToastArgs
        {
            Message = Strings.Fallback_StartedStopwatch, Result = CommandResult.Dismiss()
        });
    }
}