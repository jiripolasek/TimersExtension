// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using JPSoftworks.CommandPalette.Extensions.Toolkit;
using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;
using Shmuelie.WinRTServer;
using Shmuelie.WinRTServer.StrategyBased;

namespace JPSoftworks.TimersExtension;

internal static class Program
{
    [MTAThread]
    public static async Task Main(string[] args)
    {
        Strings.Culture = ResourceCulture.Resolve(CultureInfo.CurrentUICulture);

        var parameters = new ExtensionHostRunnerParameters
        {
            PublisherMoniker = "JPSoftworks",
            ProductMoniker = "TimersExtension",
            EnableEfficiencyMode = false, // never enable for Timers, throttles
        };

        var defaults = ExtensionHostConfiguration.Resolve(args, parameters);
        var dataDirectory = Path.GetDirectoryName(defaults.LogFilePath)!;
        var logDirectory = TimerDataMigration.PrepareLogDirectory(dataDirectory);
        var configuration = new ExtensionHostConfiguration(
            args,
            parameters with { IsDebug = defaults.IsDebug },
            Path.Combine(logDirectory, Path.GetFileName(defaults.LogFilePath)));

        using var services = new ExtensionServiceContainer(() => TimerDataMigration.Prepare(dataDirectory));
        var host = ExtensionHostRunner.CreateBuilder(configuration)
            .AddHostedExtensionFactory(context => CreateExtension(context.ExtensionDisposedEvent, services));

        var notifications = Array.IndexOf(args, "-RegisterProcessAsComServer") >= 0 ? new ComServer() : null;
        try
        {
            // The host resumes all registered COM classes once the timer services are ready.
            notifications?.RegisterClass<AlarmNotificationActivator, INotificationActivationCallback>(() =>
                new AlarmNotificationActivator(services.GetAlarmServiceForActivation));
            await host.RunAsync();
        }
        finally
        {
            notifications?.UnsafeDispose();
        }
    }

    internal static TimersExtension CreateExtension(ManualResetEvent disposedEvent, ExtensionServiceContainer services)
    {
        var settings = services.Settings;
        var storage = services.Storage;
        var timers = services.Scheduler;
        var stopwatches = services.StopwatchScheduler;
        storage.InitializeStarterTemplates();
        timers.Initialize();
        stopwatches.Initialize();
        if (storage.IsReadOnly || services.StopwatchStorage.IsReadOnly)
        {
            var message = storage.TimersAreReadOnly
                ? Strings.Storage_ReadOnlyTimersMessage
                : Strings.Storage_ReadOnlyMessage;
            NotificationQueue.InvokeSafely(() => AlarmService.ShowNotice(Strings.Storage_ReadOnlyTitle, message));
        }

        services.StartCli();
        var provider = new TimersExtensionCommandsProvider(
            timers,
            stopwatches,
            services.AlarmService,
            settings,
            services.GetWindowDispatcher);
        return new TimersExtension(disposedEvent, provider);
    }
}