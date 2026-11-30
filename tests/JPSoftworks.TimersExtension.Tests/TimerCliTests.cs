// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class TimerCliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "JPSoftworks.TimersExtension.Tests",
        Guid.NewGuid().ToString("N"));
    private readonly string _pipeName = $"{TimerCliProtocol.PipeName}.{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(15));
    private readonly TimerCliJsonContext _json = TimerCliJsonContext.Default;

    [Fact]
    public async Task CommandsUseTheSameSchedulerAndReportInvalidTransitions()
    {
        using var storage = new TimerStorage(this._directory);
        using var scheduler = new TimerScheduler(storage);
        using var server = new TimerCliServer(scheduler, this._pipeName);

        Assert.Empty((await this.SendAsync(new("list"))).Timers!);
        using (var malformed = this.CreateClient())
        {
            await malformed.ConnectAsync(this._timeout.Token);
            await malformed.WriteAsync(new byte[sizeof(int)], this._timeout.Token);
            Assert.Equal(0, await malformed.ReadAsync(new byte[1], this._timeout.Token));
        }

        var invalid = await this.SendAsync(new("start", Query: "no duration"));
        Assert.Equal("invalid_timer", invalid.Error?.Code);
        Assert.Empty(scheduler.GetTimersSnapshot());

        var started = await this.SendAsync(new("start", Seconds: 240, Name: "CLI Eggs"));
        var eggs = Assert.IsType<TimerCliTimer>(started.Timer);
        Assert.True(started.Ok);
        Assert.Equal(1, started.SchemaVersion);
        Assert.Equal("CLI Eggs", eggs.Name);
        Assert.Equal(240, eggs.DurationSeconds);
        Assert.Equal(0, eggs.EndsAtUtc?.Offset.TotalSeconds);
        Assert.Equal(eggs.Id, Assert.Single(scheduler.GetTimersSnapshot()).Id);

        Assert.Equal("running", (await this.SendAsync(new("status", Id: eggs.Id))).Timer?.State);
        var paused = await this.SendAsync(new("pause", Id: eggs.Id));
        Assert.Equal("paused", paused.Timer?.State);
        using var pausedJson = JsonDocument.Parse(JsonSerializer.Serialize(paused, this._json.TimerCliResponse));
        Assert.Equal(JsonValueKind.Null, pausedJson.RootElement.GetProperty("timer").GetProperty("endsAtUtc").ValueKind);

        var duplicatePause = await this.SendAsync(new("pause", Id: eggs.Id));
        Assert.Equal("invalid_state", duplicatePause.Error?.Code);
        Assert.Equal(4, duplicatePause.Error?.ExitCode);
        Assert.Equal("running", (await this.SendAsync(new("resume", Id: eggs.Id))).Timer?.State);
        Assert.Equal("stopped", (await this.SendAsync(new("stop", Id: eggs.Id))).Timer?.State);
        Assert.Empty((await this.SendAsync(new("list"))).Timers!);
        Assert.Equal(eggs.Id, Assert.Single((await this.SendAsync(new("list", All: true))).Timers!).Id);
        Assert.Equal(eggs.Id, (await this.SendAsync(new("restart", Id: eggs.Id))).Timer?.Id);
        Assert.Equal("running", (await this.SendAsync(new("status", Id: eggs.Id))).Timer?.State);
        Assert.Equal("timer_not_found", (await this.SendAsync(new("stop", Id: Guid.NewGuid()))).Error?.Code);

        var unnamed = Assert.IsType<TimerCliTimer>((await this.SendAsync(new("start", Seconds: 240))).Timer);
        Assert.Equal(LabelFormatter.FormatTimerName(null, TimeSpan.FromSeconds(240)), unnamed.Name);
        Assert.Equal(string.Empty, scheduler.TryGetTimer(unnamed.Id)?.Name);
    }

    [Fact]
    public async Task ListPagesAreNewestFirstAndReportTheNextOffset()
    {
        using var storage = new TimerStorage(this._directory);
        using var scheduler = new TimerScheduler(storage);
        using var server = new TimerCliServer(scheduler, this._pipeName);
        var first = (await this.SendAsync(new("start", Query: "Eggs 4m"))).Timer!;
        var second = (await this.SendAsync(new("start", Query: "Focus 5m"))).Timer!;
        scheduler.Stop(first.Id);

        var page = await this.SendAsync(new("list", All: true, Limit: 1));
        Assert.Equal(second.Id, Assert.Single(page.Timers!).Id);
        var nextOffset = Assert.IsType<int>(page.NextOffset);
        Assert.Equal(1, nextOffset);
        var last = await this.SendAsync(new("list", All: true, Offset: nextOffset, Limit: 1));
        Assert.Equal(first.Id, Assert.Single(last.Timers!).Id);
        Assert.Null(last.NextOffset);
        Assert.Equal(second.Id, Assert.Single((await this.SendAsync(new("list"))).Timers!).Id);
        Assert.Equal("invalid_arguments", (await this.SendAsync(new("list", Limit: 101))).Error?.Code);
    }

    private async Task<TimerCliResponse> SendAsync(TimerCliRequest request)
    {
        using var client = this.CreateClient();
        var token = this._timeout.Token;
        await client.ConnectAsync(token);
        await TimerCliProtocol.WriteAsync(client, request, this._json.TimerCliRequest, TimerCliProtocol.MaxRequestBytes,
            token);
        return await TimerCliProtocol.ReadAsync(client, this._json.TimerCliResponse, TimerCliProtocol.MaxResponseBytes,
            token);
    }

    private NamedPipeClientStream CreateClient() => new(".", this._pipeName, PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public void Dispose()
    {
        this._timeout.Dispose();
        if (Directory.Exists(this._directory))
        {
            Directory.Delete(this._directory, recursive: true);
        }
    }
}