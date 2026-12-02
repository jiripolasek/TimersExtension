// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.IO;
using System.Threading;
using System.Threading.Tasks;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Pages;
using JPSoftworks.TimersExtension.Services;
using Microsoft.CommandPalette.Extensions;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class TimersExtensionTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("TimersExtension-");

    private ExtensionServiceContainer CreateContainer() => new(() => this._directory.FullName,
        $"TimersExtension.Tests.{Guid.NewGuid():N}");

    public void Dispose() => this._directory.Delete(true);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void HostShutdownIsFinalEvenBeforeTheFirstActivation(bool activateBeforeShutdown)
    {
        using var services = this.CreateContainer();
        if (activateBeforeShutdown)
        {
            Assert.Same(services.GetAlarmServiceForActivation(), services.AlarmService);
        }

        var storage = activateBeforeShutdown ? services.Storage : null;
        services.Dispose();

        new AlarmNotificationActivator(services.GetAlarmServiceForActivation).Activate(string.Empty, null, 0, 0);
        Assert.Null(services.GetAlarmServiceForActivation());
        Assert.Null(services.GetWindowDispatcher());
        Assert.Throws<ObjectDisposedException>(() => services.Scheduler);
        Assert.Throws<ObjectDisposedException>(services.StartCli);
        if (storage is not null)
        {
            Assert.Throws<ObjectDisposedException>(() => storage.LoadTimers());
        }
    }

    [Fact]
    public async Task DisposingAlarmsLeavesTheHostDispatcherAvailableForWindows()
    {
        using var services = this.CreateContainer();
        var alarms = services.AlarmService;
        var queue = services.GetWindowDispatcher();
        Assert.NotNull(queue);

        await alarms.DisposeAsync();
        var dispatched = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Assert.True(queue.TryEnqueue(() => dispatched.SetResult()));
        await dispatched.Task.WaitAsync(TimeSpan.FromSeconds(5));

        services.Dispose();
        Assert.Null(services.GetWindowDispatcher());
    }

    [Fact]
    public void ToastCanSnoozeAPersistedTimerBeforeTheFirstClientConnects()
    {
        var finishedAt = DateTimeOffset.UtcNow;
        var timer = new TimerInstance
        {
            Name = "Tea", Duration = TimeSpan.FromMinutes(10), State = TimerState.Finished, PausedAt = finishedAt
        };
        using (var storage = new TimerStorage(this._directory.FullName))
        {
            storage.SaveTimers([timer]);
        }

        using var services = this.CreateContainer();
        var activator = new AlarmNotificationActivator(services.GetAlarmServiceForActivation);
        activator.Activate(string.Empty, $"snooze|{Guid.NewGuid():D}|{timer.Id:D}|{finishedAt:O}", 0, 0);

        var snoozed = Assert.Single(services.Scheduler.GetTimersSnapshot());
        Assert.Equal(timer.Id, snoozed.Id);
        Assert.Equal(TimerState.Running, snoozed.State);
        Assert.Equal(AlarmService.SnoozeDuration, snoozed.CountdownDuration);
    }

    [Fact]
    public void ClosingOneClientKeepsSharedServicesForTheOther()
    {
        using var services = this.CreateContainer();
        using var firstDisposed = new ManualResetEvent(false);
        using var secondDisposed = new ManualResetEvent(false);
        using var first = Program.CreateExtension(firstDisposed, services);
        var firstProvider = Assert.IsType<TimersExtensionCommandsProvider>(first.GetProvider(ProviderType.Commands));
        var timer = services.Scheduler.StartTimer(TimeSpan.FromMinutes(10), "Shared timer");
        var link = CommandIds.TimerDetailLink(timer.Id);

        using (var second = Program.CreateExtension(secondDisposed, services))
        {
            var secondProvider
                = Assert.IsType<TimersExtensionCommandsProvider>(second.GetProvider(ProviderType.Commands));
            Assert.NotSame(firstProvider, secondProvider);
            Assert.Same(firstProvider.Settings, secondProvider.Settings);
            using var detail = Assert.IsType<TimerDetailPage>(secondProvider.GetCommand(link));
            Assert.Equal(timer.Name, detail.Title);
        }

        Assert.True(secondDisposed.WaitOne(0));
        Assert.False(firstDisposed.WaitOne(0));
        using var survivingDetail = Assert.IsType<TimerDetailPage>(firstProvider.GetCommand(link));
        Assert.Equal(timer.Name, survivingDetail.Title);
    }
}