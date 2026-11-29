// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Threading;
using Microsoft.CommandPalette.Extensions;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class TimersExtensionTests
{
    [Fact]
    public void ClosingOneClientKeepsSharedTimerServicesForTheOther()
    {
        using var firstDisposed = new ManualResetEvent(false);
        using var secondDisposed = new ManualResetEvent(false);
        using var first = new TimersExtension(firstDisposed, new TimersExtensionCommandsProvider());
        var scheduler = TimerServices.Scheduler;
        var storage = TimerServices.Storage;

        using (var second = new TimersExtension(secondDisposed, new TimersExtensionCommandsProvider()))
        {
            Assert.NotSame(first.GetProvider(ProviderType.Commands), second.GetProvider(ProviderType.Commands));
        }

        Assert.True(secondDisposed.WaitOne(0));
        Assert.False(firstDisposed.WaitOne(0));
        Assert.Same(scheduler, TimerServices.Scheduler);
        Assert.Same(storage, TimerServices.Storage);
    }
}