// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.IO;
using System.Threading;
using Windows.System;
using JPSoftworks.TimersExtension.Resources;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension;

internal sealed partial class ExtensionServiceContainer : IDisposable
{
    private readonly Lock _gate = new();
    private readonly Func<string> _prepareDataDirectory;
    private readonly string _cliPipeName;
    private SettingsManager? _settings;
    private TimerStorage? _storage;
    private TimerScheduler? _scheduler;
    private StopwatchStorage? _stopwatchStorage;
    private StopwatchScheduler? _stopwatchScheduler;
    private ExtensionDispatcher? _dispatcher;
    private AlarmService? _alarmService;
    private TimerAlarmSubscription? _timerAlarms;
    private TimerCliServer? _cliServer;
    private bool _disposed;

    public SettingsManager Settings => this.GetService(ref this._settings);
    public TimerStorage Storage => this.GetService(ref this._storage);
    public TimerScheduler Scheduler => this.GetService(ref this._scheduler);
    public StopwatchStorage StopwatchStorage => this.GetService(ref this._stopwatchStorage);
    public StopwatchScheduler StopwatchScheduler => this.GetService(ref this._stopwatchScheduler);
    public AlarmService AlarmService => this.GetService(ref this._alarmService);

    public ExtensionServiceContainer(
        Func<string> prepareDataDirectory,
        string cliPipeName = TimerCliProtocol.PipeName)
    {
        this._prepareDataDirectory = prepareDataDirectory;
        this._cliPipeName = cliPipeName;
    }

    public void StartCli()
    {
        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            this._cliServer ??= new TimerCliServer(this.Scheduler, this.StopwatchScheduler, this.AlarmService, this._cliPipeName);
        }
    }

    public DispatcherQueue? GetWindowDispatcher()
    {
        lock (this._gate)
        {
            return this._disposed ? null : this._dispatcher?.Queue;
        }
    }

    public AlarmService? GetAlarmServiceForActivation()
    {
        lock (this._gate)
        {
            return this._disposed ? null : this.AlarmService;
        }
    }

    private T GetService<T>(ref T? service) where T : class
    {
        lock (this._gate)
        {
            ObjectDisposedException.ThrowIf(this._disposed, this);
            if (this._timerAlarms is null)
            {
                var dataDirectory = this._prepareDataDirectory();
                this._settings ??= new SettingsManager(Path.Combine(dataDirectory, SettingsManager.FileName));
                this._storage ??= new TimerStorage(dataDirectory, ShowSaveFailure);
                this._scheduler ??= new TimerScheduler(this._storage);
                this._stopwatchStorage ??= new StopwatchStorage(dataDirectory, ShowSaveFailure);
                this._stopwatchScheduler ??= new StopwatchScheduler(this._stopwatchStorage);
                this._dispatcher ??= new ExtensionDispatcher();
                this._alarmService ??= new AlarmService(this._dispatcher.Queue);
                this._timerAlarms = new TimerAlarmSubscription(this._scheduler, this._alarmService, this._settings);
                this._settings.AlarmPreviewRequested += this.Settings_AlarmPreviewRequested;
            }

            return service!;
        }
    }

    private static void ShowSaveFailure(string fileName) =>
        AlarmService.ShowNotice(Strings.Page_Timers_Title,
            ResourceFormatter.Format(Strings.Storage_SaveFailedMessage, fileName));

    private void Settings_AlarmPreviewRequested(object? sender, EventArgs e)
    {
        lock (this._gate)
        {
            if (!this._disposed && this._settings?.AlarmSoundUri is { } soundUri)
            {
                this._alarmService!.PreviewSound(soundUri, this._settings.AlarmVolume);
            }
        }
    }

    public void Dispose()
    {
        IDisposable?[] services;
        lock (this._gate)
        {
            if (this._disposed)
            {
                return;
            }

            this._disposed = true;
            if (this._settings is not null)
            {
                this._settings.AlarmPreviewRequested -= this.Settings_AlarmPreviewRequested;
            }

            services =
            [
                this._cliServer, this._timerAlarms, this._alarmService, this._dispatcher,
                this._stopwatchScheduler, this._scheduler, this._stopwatchStorage, this._storage
            ];
        }

        List<Exception>? errors = null;
        foreach (var service in services)
        {
            try
            {
                service?.Dispose();
            }
            catch (Exception ex)
            {
                (errors ??= []).Add(ex);
            }
        }

        if (errors is not null)
        {
            throw new AggregateException("One or more timer services failed to dispose.", errors);
        }
    }
}