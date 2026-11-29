// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;
using JPSoftworks.TimersExtension.Views;

namespace JPSoftworks.TimersExtension.Commands;

internal sealed partial class ShowCountdownWindowCommand : InvokableCommand
{
    private readonly Func<bool> _show;

    public ShowCountdownWindowCommand(TimerScheduler scheduler, Guid timerId)
        : this(Strings.Action_ShowCountdownWindow,
            () => CountdownWindow.TryShow(TimerServices.AlarmService.DispatcherQueue, scheduler, timerId, showInTaskbar: false))
    {
    }

    public ShowCountdownWindowCommand(StopwatchScheduler scheduler, Guid stopwatchId)
        : this(Strings.Action_ShowStopwatchWindow,
            () => CountdownWindow.TryShow(TimerServices.AlarmService.DispatcherQueue, scheduler, stopwatchId, showInTaskbar: false))
    {
    }

    private ShowCountdownWindowCommand(string name, Func<bool> show)
    {
        this._show = show;
        this.Name = name;
        this.Icon = new IconInfo("\uE78B");
    }

    public override CommandResult Invoke() =>
        this._show()
            ? CommandResult.Dismiss()
            : CommandResult.KeepOpen();
}