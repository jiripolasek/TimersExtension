// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace JPSoftworks.TimersExtension.Services;

[GeneratedComInterface(Options = ComInterfaceOptions.ManagedObjectWrapper, StringMarshalling = StringMarshalling.Utf16)]
[Guid("53e31837-6600-4a81-9395-75cffe746f94")]
internal partial interface INotificationActivationCallback
{
    void Activate(string appUserModelId, string? invokedArgs, nint userInput, uint inputCount);
}

[GeneratedComClass]
[Guid("8aa216ac-2003-4616-b779-a77eadaf46e4")]
internal sealed partial class AlarmNotificationActivator : INotificationActivationCallback
{
    private readonly Func<AlarmService?> _getAlarms;

    public AlarmNotificationActivator(Func<AlarmService?> getAlarms)
    {
        this._getAlarms = getAlarms;
    }

    public void Activate(string appUserModelId, string? invokedArgs, nint userInput, uint inputCount) =>
        this._getAlarms()?.ActivateToast(invokedArgs);
}