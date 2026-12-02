// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using JPSoftworks.TimersExtension.Resources;

namespace JPSoftworks.TimersExtension.Commands;

internal sealed partial class ShowCountdownWindowCommand : InvokableCommand
{
    private readonly Guid _id;
    private readonly Func<Guid, bool> _showWindow;

    private ShowCountdownWindowCommand(string name, Guid id, Func<Guid, bool> showWindow)
    {
        this._id = id;
        this._showWindow = showWindow;
        this.Name = name;
        this.Icon = Icons.ShowCountdownWindow;
    }

    public static ShowCountdownWindowCommand ForTimer(Guid id, Func<Guid, bool> showWindow) =>
        new(Strings.Action_ShowCountdownWindow, id, showWindow);

    public static ShowCountdownWindowCommand ForStopwatch(Guid id, Func<Guid, bool> showWindow) =>
        new(Strings.Action_ShowStopwatchWindow, id, showWindow);

    public override CommandResult Invoke() =>
        this._showWindow(this._id) ? CommandResult.Dismiss() : CommandResult.KeepOpen();
}