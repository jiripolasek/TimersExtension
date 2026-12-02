// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using Windows.System;

namespace JPSoftworks.TimersExtension;

internal sealed partial class ExtensionDispatcher : IDisposable
{
    private readonly DispatcherQueueController _controller = DispatcherQueueController.CreateOnDedicatedThread();

    public DispatcherQueue Queue => this._controller.DispatcherQueue;

    public void Dispose() => this._controller.ShutdownQueueAsync().AsTask().GetAwaiter().GetResult();
}