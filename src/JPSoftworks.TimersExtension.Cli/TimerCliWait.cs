// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Threading;
using System.Threading.Tasks;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Cli;

internal static class TimerCliWait
{
    public static async Task<TimerCliResponse> RunAsync(
        TimerCliRequest target,
        Func<TimerCliRequest, CancellationToken, Task<TimerCliResponse>> send,
        CancellationToken cancellationToken,
        TimeProvider? timeProvider = null)
    {
        var request = target with { Command = "status", Seconds = null };
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var response = await send(request, cancellationToken);
            if (!response.Ok || response.Timer is not { } timer || timer.State == "finished")
            {
                return response;
            }

            if (timer.State == "stopped")
            {
                return TimerCliResponse.Failure("timer_stopped", $"Timer {timer.Id} was stopped.");
            }

            request = request with { Id = timer.Id, IdPrefix = null };
            var delay = timer.State == "running" ? Math.Clamp(timer.RemainingSeconds * 1000, 15, 500) : 500;
            await Task.Delay(TimeSpan.FromMilliseconds(delay), timeProvider ?? TimeProvider.System, cancellationToken);
        }
    }
}