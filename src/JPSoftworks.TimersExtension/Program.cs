// Copyright (c) Microsoft Corporation
// The Microsoft Corporation licenses this file to you under the MIT license.
// See the LICENSE file in the project root for more information.

using System.Globalization;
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
        var host = ExtensionHostRunner.CreateBuilder(args,
                new ExtensionHostRunnerParameters
                {
                    PublisherMoniker = "JPSoftworks",
                    ProductMoniker = "TimersExtension",
                    EnableEfficiencyMode = false
                })
            .AddHostedExtensionFactory(context => new TimersExtension(context.ExtensionDisposedEvent));

        if (Array.IndexOf(args, "-RegisterProcessAsComServer") < 0)
        {
            await host.RunAsync();
            return;
        }

        var notifications = new ComServer();
        try
        {
            // The host resumes all registered COM classes once the timer services are ready.
            notifications.RegisterClass<AlarmNotificationActivator, INotificationActivationCallback>();
            await host.RunAsync();
        }
        finally
        {
            try
            {
                notifications.UnsafeDispose();
            }
            finally
            {
                TimerServices.Dispose();
            }
        }
    }
}