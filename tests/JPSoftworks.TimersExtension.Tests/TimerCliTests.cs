// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using JPSoftworks.TimersExtension.Cli;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class TimerCliTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "JPSoftworks.TimersExtension.Tests",
        Guid.NewGuid().ToString("N"));
    private readonly string _pipeName = $"{TimerCliProtocol.PipeName}.{Guid.NewGuid():N}";
    private readonly CancellationTokenSource _timeout = new(TimeSpan.FromSeconds(15));
    private readonly TimerCliJsonContext _json = TimerCliJsonContext.Default;
    private readonly TimerStorage _timerStorage;
    private readonly StopwatchStorage _stopwatchStorage;
    private readonly TimerScheduler _timers;
    private readonly StopwatchScheduler _stopwatches;
    private readonly AlarmService _alarms;
    private readonly TimerCliServer _server;
    private readonly List<Guid> _removedAlarms = [];

    public TimerCliTests()
    {
        this._timerStorage = new TimerStorage(this._directory);
        this._stopwatchStorage = new StopwatchStorage(this._directory);
        this._timers = new TimerScheduler(this._timerStorage);
        this._stopwatches = new StopwatchScheduler(this._stopwatchStorage);
        this._alarms = new AlarmService(_ => { }, this._removedAlarms.Add);
        this._server = new TimerCliServer(this._timers, this._stopwatches, this._alarms, this._pipeName);
    }

    [Fact]
    public async Task ListenerTakesOverAfterThePreviousPipeOwnerCloses()
    {
        var pipeName = this._pipeName + ".handover";
        var retryClock = new ManualRefreshTimeProvider();
        using var previous = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var replacement = new TimerCliServer(this._timers, this._stopwatches, this._alarms, pipeName, retryClock);

        await retryClock.TimerCreated.WaitAsync(this._timeout.Token);
        previous.Dispose();
        Assert.True(retryClock.Fire());

        var result = await this.SendAsync(new("list"), pipeName);
        Assert.True(result.Ok);
        Assert.Empty(result.Timers!);
    }

    [Fact]
    public async Task CommandsUseTheSameSchedulerAndReportInvalidTransitions()
    {
        var scheduler = this._timers;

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

        var started = await this.SendAsync(new("start", Seconds: 420, Name: "CLI Eggs"));
        var eggs = Assert.IsType<TimerCliTimer>(started.Timer);
        Assert.True(started.Ok);
        Assert.Equal(1, started.SchemaVersion);
        Assert.Equal("CLI Eggs", eggs.Name);
        Assert.Equal(420, eggs.DurationSeconds);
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
        var scheduler = this._timers;
        var first = (await this.SendAsync(new("start", Query: "Eggs 7m"))).Timer!;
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

    [Fact]
    public async Task TimerPrefixesResolveUniquelyAcrossActiveTimersAndHistory()
    {
        var first = new TimerInstance
        {
            Id = Guid.Parse("a1234567-b111-4000-8000-000000000001"), Name = "Eggs",
            State = TimerState.Running, StartedAt = DateTimeOffset.UtcNow, Duration = TimeSpan.FromMinutes(7)
        };
        var second = new TimerInstance
        {
            Id = Guid.Parse("a1239567-b111-4000-8000-000000000002"), Name = "History",
            State = TimerState.Finished, Duration = TimeSpan.FromMinutes(2)
        };
        using (var seed = new TimerStorage(this._directory))
        {
            seed.SaveTimers([first, second]);
        }

        this._timers.Initialize();
        var listed = Assert.Single((await this.SendAsync(new("list", Limit: 1))).Timers!);
        Assert.Equal(first.Id, listed.Id);
        Assert.Equal("a1234", listed.ShortId);
        var ambiguous = await this.SendAsync(new("pause", IdPrefix: "A123"));
        Assert.Equal("ambiguous_id", ambiguous.Error?.Code);
        Assert.Equal(5, ambiguous.Error?.ExitCode);
        Assert.Equal(TimerState.Running, this._timers.TryGetTimer(first.Id)?.State);
        Assert.Equal(first.Id, (await this.SendAsync(new("pause", IdPrefix: "A1234"))).Timer?.Id);
        Assert.Equal("paused", (await this.SendAsync(new("status", IdPrefix: "A1234567-B"))).Timer?.State);
        Assert.Equal(second.Id, (await this.SendAsync(new("status", Id: second.Id))).Timer?.Id);
        Assert.Equal("timer_not_found", (await this.SendAsync(new("status", IdPrefix: "f1"))).Error?.Code);
        Assert.Equal("invalid_arguments", (await this.SendAsync(new("status", IdPrefix: "xyz"))).Error?.Code);
    }

    [Fact]
    public async Task StopwatchCommandsShareStateAndRecordLaps()
    {
        var started = (await this.SendAsync(new("stopwatch start", Name: "Egg prep"))).Stopwatch!;
        Assert.Equal("running", started.State);
        Assert.Equal(started.Id, Assert.Single(this._stopwatches.GetStopwatchesSnapshot()).Id);
        var listed = Assert.Single((await this.SendAsync(new("stopwatch list"))).Stopwatches!);
        Assert.Equal(started.Id, listed.Id);
        Assert.Equal(started.Id.ToString("N")[..4], listed.ShortId);
        Assert.Equal(started.Id, (await this.SendAsync(
            new("stopwatch status", IdPrefix: started.Id.ToString("N")[..1]))).Stopwatch?.Id);
        Assert.Equal("paused", (await this.SendAsync(new("stopwatch pause", Id: started.Id))).Stopwatch?.State);
        Assert.Equal("invalid_state", (await this.SendAsync(new("stopwatch lap", Id: started.Id))).Error?.Code);
        Assert.Equal("running", (await this.SendAsync(new("stopwatch resume", Id: started.Id))).Stopwatch?.State);
        var lapped = (await this.SendAsync(new("stopwatch lap", Id: started.Id))).Stopwatch!;
        Assert.Equal(1, lapped.LapCount);
        Assert.Equal(1, lapped.LastLap?.Number);
        Assert.Equal("stopped", (await this.SendAsync(new("stopwatch stop", Id: started.Id))).Stopwatch?.State);
        Assert.Empty((await this.SendAsync(new("stopwatch list"))).Stopwatches!);
        Assert.Equal(started.Id, Assert.Single((await this.SendAsync(new("stopwatch list", All: true))).Stopwatches!).Id);
        Assert.Equal("stopwatch_not_found", (await this.SendAsync(new("stopwatch status", Id: Guid.NewGuid()))).Error?.Code);
    }

    [Fact]
    public async Task StopwatchResponsesKeepTimesNonnegativeAfterTheClockMovesBack()
    {
        var now = DateTimeOffset.UtcNow;
        var stopwatch = new StopwatchInstance
        {
            Name = "Egg prep",
            StartedAt = now.AddMinutes(5),
            State = StopwatchState.Running,
            Laps = [new() { Number = 1, LapTime = TimeSpan.FromSeconds(-5), TotalTime = TimeSpan.FromSeconds(-5),
                RecordedAt = now }]
        };
        using (var seed = new StopwatchStorage(this._directory))
        {
            seed.Save([stopwatch]);
        }

        this._stopwatches.Initialize();
        var status = (await this.SendAsync(new("stopwatch status", Id: stopwatch.Id))).Stopwatch!;
        var listed = Assert.Single((await this.SendAsync(new("stopwatch list"))).Stopwatches!);
        var lapped = (await this.SendAsync(new("stopwatch lap", Id: stopwatch.Id))).Stopwatch!;

        Assert.Equal(2, lapped.LapCount);
        Assert.All(new[] { status, listed, lapped }, snapshot =>
        {
            Assert.Equal(0, snapshot.ElapsedSeconds);
            Assert.Equal(0, snapshot.LastLap!.LapSeconds);
            Assert.Equal(0, snapshot.LastLap.TotalSeconds);
        });
    }

    [Fact]
    public async Task TemplateStartPreservesSoundAndExtendPreservesPauseAndOriginalDuration()
    {
        this._timers.Initialize();
        var template = new TimerDefinition("Eggs", TimeSpan.FromMinutes(7), true) { AlarmSoundId = "silent" };
        this._timers.AddTemplate(template);
        var templates = await this.SendAsync(new("template list"));
        var saved = Assert.Single(templates.Templates!, item => item.Id == template.Id);
        Assert.Equal("silent", saved.AlarmSound);
        var started = await this.SendAsync(new("template start", IdPrefix: saved.ShortId));
        var timer = Assert.IsType<TimerCliTimer>(started.Timer);
        Assert.Equal("silent", timer.AlarmSound);
        Assert.NotEqual(template.Id, timer.Id);
        Assert.Single(this._timers.GetTemplatesSnapshot(), item => item.Name == "Eggs");

        var paused = (await this.SendAsync(new("pause", Id: timer.Id))).Timer!;
        var extend = Assert.IsType<TimerCliRequest>(CliArguments.Parse(["extend", timer.Id.ToString(), "5m"]));
        var extended = (await this.SendAsync(extend)).Timer!;
        Assert.Equal("paused", extended.State);
        Assert.Equal(420, extended.DurationSeconds);
        Assert.Equal(paused.RemainingSeconds + 300, extended.RemainingSeconds, precision: 6);

        var start = Assert.IsType<TimerCliRequest>(
            CliArguments.Parse(["start", "--seconds", "420", "--name", "Eggs", "--sound", "bright-bell"]));
        Assert.Equal("bright-bell", (await this.SendAsync(start)).Timer?.AlarmSound);
        var quiet = Assert.IsType<TimerCliRequest>(CliArguments.Parse(["start", "Eggs 7m", "--sound", "silent"]));
        Assert.Equal("silent", (await this.SendAsync(quiet)).Timer?.AlarmSound);
        Assert.Equal("invalid_arguments", (await this.SendAsync(start with { Sound = "bogus" })).Error?.Code);
    }

    [Fact]
    public async Task WaitFollowsAnInitiallyPausedTimerByFullId()
    {
        var request = Assert.IsType<TimerCliRequest>(CliArguments.Parse(["wait", "a1", "--timeout", "5"]));
        Assert.Equal(5, request.Seconds);
        var id = Guid.NewGuid();
        var timer = new TimerCliTimer(id, "Eggs", "paused", 420, 10, DateTimeOffset.UtcNow, null);
        var requests = new List<TimerCliRequest>();
        var finished = await TimerCliWait.RunAsync(request, (query, _) =>
        {
            requests.Add(query);
            return Task.FromResult(new TimerCliResponse(true, Timer: requests.Count == 1
                ? timer : timer with { State = "finished" }));
        }, this._timeout.Token);

        Assert.Equal("finished", finished.Timer?.State);
        Assert.Collection(requests,
            first =>
            {
                Assert.Equal("status", first.Command);
                Assert.Equal("a1", first.IdPrefix);
                Assert.Null(first.Seconds);
            },
            second =>
            {
                Assert.Equal(id, second.Id);
                Assert.Null(second.IdPrefix);
            });
    }

    [Fact]
    public async Task WaitChecksAgainAtTheExpectedFinishWhenLessThanAPollIntervalRemains()
    {
        var clock = new ManualRefreshTimeProvider();
        var timer = new TimerCliTimer(Guid.NewGuid(), "Eggs", "running", 1, 0.25, DateTimeOffset.UtcNow, null);
        var checks = 0;
        var wait = TimerCliWait.RunAsync(new("wait", Id: timer.Id), (_, _) =>
        {
            var snapshot = ++checks == 1 ? timer : timer with { State = "finished", RemainingSeconds = 0 };
            return Task.FromResult(new TimerCliResponse(true, Timer: snapshot));
        }, this._timeout.Token, clock);

        Assert.Equal(TimeSpan.FromMilliseconds(250), clock.DueTime);
        Assert.True(clock.Fire());
        Assert.Equal("finished", (await wait).Timer?.State);
    }

    [Fact]
    public async Task WaitReportsStoppedTimersAndObservesCancellation()
    {
        var timer = new TimerCliTimer(Guid.NewGuid(), "Eggs", "stopped", 420, 10, DateTimeOffset.UtcNow, null);
        var request = new TimerCliRequest("wait", Id: timer.Id);
        var stopped = await TimerCliWait.RunAsync(request, (_, _) =>
            Task.FromResult(new TimerCliResponse(true, Timer: timer)), this._timeout.Token);
        Assert.Equal("timer_stopped", stopped.Error?.Code);

        using var canceled = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => TimerCliWait.RunAsync(request, (_, _) =>
        {
            canceled.Cancel();
            return Task.FromResult(new TimerCliResponse(true, Timer: timer with { State = "paused" }));
        }, canceled.Token));
    }

    [Fact]
    public void TimerGroupUsesTheSameRequestsAsTheExistingShortcuts()
    {
        Assert.Equal(new TimerCliRequest("start", Query: "Eggs 7m"), CliArguments.Parse(["timer", "start", "Eggs 7m"]));
        Assert.Equal(CliArguments.Parse(["list", "--all"]), CliArguments.Parse(["timer", "list", "--all"]));
        Assert.Equal(CliArguments.Parse(["wait", "a123", "--timeout", "5"]),
            CliArguments.Parse(["timer", "wait", "a123", "--timeout", "5"]));
        Assert.Equal(new TimerCliRequest("stopwatch list"), CliArguments.Parse(["stopwatch", "list"]));
        Assert.Null(CliArguments.Parse(["timer", "stopwatch", "list"]));
    }

    [Theory]
    [InlineData("timer", "dismiss", "Record a lap")]
    [InlineData("stopwatch", "lap", "Dismiss an alarm")]
    [InlineData("template", "saved timer template", "Dismiss an alarm")]
    public void BareGroupAndGroupHelpShowOnlyTheirCommands(string group, string expected, string unrelated)
    {
        var help = CliArguments.GetHelp([group]);
        Assert.Equal(help, CliArguments.GetHelp([group, "--help"]));
        Assert.Contains($"cmdpal-timers [--json] {group} <command>", help);
        Assert.Contains(expected, help);
        Assert.DoesNotContain(unrelated, help);
    }

    [Fact]
    public void VerbHelpShowsTheMatchingSyntaxAndKeepsTimerAliases()
    {
        var start = CliArguments.GetHelp(["timer", "start", "--help"]);
        Assert.Contains("timer start [--] \"<timer query>\"", start);
        Assert.Contains("timer start --seconds <seconds>", start);
        Assert.Contains("Eggs 7m", start);
        Assert.Equal(start, CliArguments.GetHelp(["start", "-h"]));
        Assert.Contains("timer status <timer-id>", CliArguments.GetHelp(["timer", "status", "--help"]));
        Assert.Contains("timer dismiss [<timer-id>]", CliArguments.GetHelp(["timer", "dismiss", "--help"]));
        Assert.Contains("stopwatch lap <stopwatch-id>", CliArguments.GetHelp(["stopwatch", "lap", "--help"]));
        Assert.Contains("template start <template-id>", CliArguments.GetHelp(["template", "start", "--help"]));
        Assert.Null(CliArguments.GetHelp(["timer", "dismiss"]));
        Assert.Null(CliArguments.GetHelp(["timer", "lap", "--help"]));
    }

    [Fact]
    public async Task DismissTargetsOneAlarmAndKeepsTimersInHistory()
    {
        var now = DateTimeOffset.UtcNow;
        var first = new TimerInstance
        {
            Id = Guid.Parse("a0000000-0000-4000-8000-000000000001"), Name = "Eggs",
            State = TimerState.Finished, Duration = TimeSpan.FromMinutes(7), PausedAt = now
        };
        var second = new TimerInstance
        {
            Id = Guid.Parse("b0000000-0000-4000-8000-000000000002"), Name = "Break",
            State = TimerState.Finished, Duration = TimeSpan.FromMinutes(5), PausedAt = now.AddMinutes(-1)
        };
        using (var seed = new TimerStorage(this._directory))
        {
            seed.SaveTimers([first, second]);
        }

        this._timers.Initialize();
        var silent = AlarmRequest.FromTimer(first, isSilent: true);
        var ringing = AlarmRequest.FromTimer(second, volume: 0);
        this._alarms.ShowAlarm(silent);
        this._alarms.ShowAlarm(ringing);

        var active = (await this.SendAsync(new("list"))).Timers!;
        Assert.Equal(2, active.Length);
        Assert.All(active, entry =>
        {
            Assert.Equal("finished", entry.State);
            Assert.True(entry.AlarmPending);
        });
        var status = await this.SendAsync(new("status", Id: first.Id));
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(status, this._json.TimerCliResponse));
        Assert.True(json.RootElement.GetProperty("timer").GetProperty("alarmPending").GetBoolean());

        Assert.Equal(second.Id, (await this.SendAsync(new("dismiss"))).DismissedTimerId);
        Assert.Equal(ringing.AlarmId, Assert.Single(this._removedAlarms));
        Assert.Equal(first.Id, Assert.Single((await this.SendAsync(new("list"))).Timers!).Id);
        Assert.Equal(first.Id, (await this.SendAsync(new("dismiss", IdPrefix: "a"))).DismissedTimerId);
        Assert.Equal(new[] { ringing.AlarmId, silent.AlarmId }, this._removedAlarms);
        Assert.Empty((await this.SendAsync(new("list"))).Timers!);
        Assert.All((await this.SendAsync(new("list", All: true))).Timers!, entry => Assert.False(entry.AlarmPending));
        Assert.Equal("no_alarm", (await this.SendAsync(new("dismiss"))).Error?.Code);
        Assert.Equal("no_alarm", (await this.SendAsync(new("dismiss", Id: first.Id))).Error?.Code);
        Assert.Equal(TimerState.Finished, this._timers.TryGetTimer(first.Id)?.State);
        Assert.Equal(TimerState.Finished, this._timers.TryGetTimer(second.Id)?.State);
    }

    [Fact]
    public async Task SnoozedTimerKeepsItsIdAndStaysVisibleWhenPaused()
    {
        var timer = new TimerInstance
        {
            Id = Guid.NewGuid(), Name = "Eggs", State = TimerState.Finished,
            Duration = TimeSpan.FromMinutes(7), PausedAt = DateTimeOffset.UtcNow
        };
        using (var seed = new TimerStorage(this._directory))
        {
            seed.SaveTimers([timer]);
        }

        this._timers.Initialize();
        this._alarms.AlarmClosed += this._timers.HandleAlarmClosed;
        var alarm = AlarmRequest.FromTimer(timer, isSilent: true);
        this._alarms.ShowAlarm(alarm);
        this._alarms.ActivateToast($"snooze|{alarm.AlarmId:D}|{timer.Id:D}|{timer.PausedAt:O}");

        var snooze = Assert.Single((await this.SendAsync(new("list"))).Timers!);
        Assert.Equal(timer.Id, snooze.Id);
        Assert.Equal("running", snooze.State);
        Assert.True(snooze.Snoozed);
        Assert.False(snooze.AlarmPending);
        Assert.Equal(420, snooze.DurationSeconds);
        Assert.InRange(snooze.RemainingSeconds, 0, AlarmService.SnoozeDuration.TotalSeconds);

        await this.SendAsync(new("pause", Id: timer.Id));
        var paused = (await this.SendAsync(new("status", Id: timer.Id))).Timer!;
        Assert.Equal("paused", paused.State);
        Assert.True(paused.Snoozed);
        Assert.True(Assert.Single((await this.SendAsync(new("list"))).Timers!).Snoozed);
        Assert.False((await this.SendAsync(new("restart", Id: timer.Id))).Timer!.Snoozed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DismissFallsBackToTheMostRecentFinishedSnoozeWithoutPlayback(bool isSilent)
    {
        var now = DateTimeOffset.UtcNow;
        var older = new TimerInstance
        {
            Name = "Break", State = TimerState.Finished, Duration = TimeSpan.FromMinutes(5), PausedAt = now.AddMinutes(-1)
        };
        var snoozed = new TimerInstance
        {
            Name = "Eggs", State = TimerState.Finished, Duration = TimeSpan.FromMinutes(7), PausedAt = now,
            SnoozeDuration = AlarmService.SnoozeDuration
        };
        using (var seed = new TimerStorage(this._directory))
        {
            seed.SaveTimers([older, snoozed]);
        }

        this._timers.Initialize();
        this._alarms.ShowAlarm(AlarmRequest.FromTimer(older, isSilent: true));
        var latestAlarm = AlarmRequest.FromTimer(snoozed, volume: 0, isSilent: isSilent);
        this._alarms.ShowAlarm(latestAlarm);
        this._alarms.StopAlarm();
        Assert.False(this._alarms.TryDismissRingingAlarm());

        var active = (await this.SendAsync(new("list"))).Timers!;
        Assert.True(Assert.Single(active, item => item.Id == snoozed.Id).AlarmPending);
        Assert.Equal(snoozed.Id, (await this.SendAsync(new("dismiss"))).DismissedTimerId);
        Assert.Equal(latestAlarm.AlarmId, Assert.Single(this._removedAlarms));
        Assert.Equal(older.Id, Assert.Single((await this.SendAsync(new("list"))).Timers!).Id);
    }

    private async Task<TimerCliResponse> SendAsync(TimerCliRequest request, string? pipeName = null)
    {
        using var client = this.CreateClient(pipeName);
        var token = this._timeout.Token;
        await client.ConnectAsync(token);
        await TimerCliProtocol.WriteAsync(client, request, this._json.TimerCliRequest, TimerCliProtocol.MaxRequestBytes,
            token);
        return await TimerCliProtocol.ReadAsync(client, this._json.TimerCliResponse, TimerCliProtocol.MaxResponseBytes,
            token);
    }

    private NamedPipeClientStream CreateClient(string? pipeName = null) => new(".", pipeName ?? this._pipeName,
        PipeDirection.InOut,
        PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

    public void Dispose()
    {
        this._timeout.Dispose();
        this._server.Dispose();
        this._alarms.Dispose();
        this._stopwatches.Dispose();
        this._timers.Dispose();
        this._stopwatchStorage.Dispose();
        this._timerStorage.Dispose();
        if (Directory.Exists(this._directory))
        {
            Directory.Delete(this._directory, recursive: true);
        }
    }
}
