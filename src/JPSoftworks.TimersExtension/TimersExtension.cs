// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Runtime.InteropServices;
using System.Threading;

namespace JPSoftworks.TimersExtension;

[Guid("668718db-b6d3-4818-86f0-12ed8e5780cb")]
public sealed partial class TimersExtension : IExtension, IDisposable
{
    private readonly ManualResetEvent _extensionDisposedEvent;

    private readonly TimersExtensionCommandsProvider _provider;
    private bool _disposed;

    internal TimersExtension(ManualResetEvent extensionDisposedEvent, TimersExtensionCommandsProvider provider)
    {
        this._extensionDisposedEvent = extensionDisposedEvent;
        this._provider = provider;
    }

    public object? GetProvider(ProviderType providerType)
    {
        return providerType switch
        {
            ProviderType.Commands => this._provider,
            _ => null
        };
    }

    public void Dispose()
    {
        if (this._disposed)
        {
            return;
        }

        this._disposed = true;
        try
        {
            this._provider.Dispose();
        }
        finally
        {
            this._extensionDisposedEvent.Set();
        }
    }
}