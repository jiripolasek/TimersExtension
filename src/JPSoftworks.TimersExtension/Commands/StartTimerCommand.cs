// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Commands;

internal sealed partial class StartTimerCommand : InvokableCommand
{
    private readonly TimerDefinition? _timerDefinition;
    private readonly TimerScheduler _timerScheduler;
    private readonly Guid? _templateId;
    private readonly bool _fromHome;

    public StartTimerCommand(TimerDefinition timerDefinition, TimerScheduler timerScheduler)
    {
        this._timerDefinition = timerDefinition;
        this._timerScheduler = timerScheduler;
        this.Name = Strings.Action_StartTimer;
    }

    internal StartTimerCommand(Guid templateId, TimerScheduler timerScheduler, bool fromHome = false)
    {
        this._timerScheduler = timerScheduler;
        this._templateId = templateId;
        this._fromHome = fromHome;
        this.Name = Strings.Action_StartTimer;
        this.Id = fromHome ? CommandIds.HomeTimerTemplate(templateId) : CommandIds.TimerTemplate(templateId);
        if (fromHome)
        {
            this.Icon = Icons.NewTimer;
        }
    }

    public override ICommandResult Invoke()
    {
        TimerInstance? timer;
        try
        {
            timer = this._templateId is { } templateId
                ? this._timerScheduler.StartFromTemplate(templateId, out _)
                : this._timerScheduler.StartTimer(this._timerDefinition!);
        }
        catch (ArgumentOutOfRangeException)
        {
            return CommandResult.ShowToast(new ToastArgs
            {
                Message = Strings.Form_InvalidDurationMessage, Result = CommandResult.KeepOpen()
            });
        }

        if (timer is null)
        {
            return CommandResult.ShowToast(new ToastArgs
            {
                Message = Strings.Toast_TimerTemplateUnavailable, Result = CommandResult.KeepOpen()
            });
        }

        return CommandResult.ShowToast(new ToastArgs
        {
            Message = ResourceFormatter.Format(
                Strings.Toast_StartedTimerFormat,
                LabelFormatter.FormatTemplateTitle(timer.Name, timer.Duration)),
            Result = this._fromHome ? CommandResult.Dismiss() : CommandResult.KeepOpen()
        });
    }
}