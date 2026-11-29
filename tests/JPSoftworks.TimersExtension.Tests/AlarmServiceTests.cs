// ------------------------------------------------------------
//
// Copyright (c) Jiří Polášek. All rights reserved.
//
// ------------------------------------------------------------

using System.Collections.Generic;
using JPSoftworks.TimersExtension.Models;
using JPSoftworks.TimersExtension.Services;
using Windows.Data.Xml.Dom;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class AlarmServiceTests
{
    [Theory]
    [InlineData("action[1]", AlarmClosedKind.Snooze)]
    [InlineData("action[2]", AlarmClosedKind.Stopped)]
    [InlineData("action[3]", AlarmClosedKind.Restart)]
    [InlineData(null, AlarmClosedKind.Stopped)]
    public void ToastClickIdentifiesTheCompletionEvenAfterReload(string? button, AlarmClosedKind expected)
    {
        var request = AlarmRequest.FromTimer(new TimerInstance
        {
            Duration = TimeSpan.FromMinutes(35), State = TimerState.Finished, PausedAt = DateTimeOffset.UtcNow
        }, volume: 0);
        string? arguments = null;
        using var alarms = new AlarmService(toast =>
        {
            var element = (XmlElement)toast.Content.SelectSingleNode(button is null ? "/toast" : $"/toast/actions/{button}");
            arguments = element.GetAttribute(button is null ? "launch" : "arguments");
        }, _ => { });
        alarms.ShowAlarm(request);
        Assert.Equal(request.AlarmId, alarms.GetRingingAlarm()?.AlarmId);
        using var reloaded = new AlarmService(_ => { }, _ => { });
        foreach (var service in new[] { alarms, reloaded })
        {
            AlarmResult? result = null;
            service.AlarmClosed += value => result = value;
            service.ActivateToast(arguments);

            Assert.NotNull(result);
            Assert.Equal(expected, result.Kind);
            Assert.Equal(request.TimerId, result.TimerId);
            Assert.Equal(request.FinishedAt, result.FinishedAt);
        }

        Assert.Null(alarms.GetRingingAlarm());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("action=snooze")]
    [InlineData("restart|invalid|invalid|invalid")]
    [InlineData("restart|1a4acdd2-ec80-4482-a9aa-fefa34d07059|a35bb575-2152-4a53-bb72-cfb6d123fa8c|")]
    [InlineData("restart|1a4acdd2-ec80-4482-a9aa-fefa34d07059|a35bb575-2152-4a53-bb72-cfb6d123fa8c|invalid")]
    public void UntargetedClickIsIgnored(string? arguments)
    {
        using var alarms = new AlarmService(_ => { }, _ => { });
        alarms.AlarmClosed += _ => Assert.Fail("An untargeted click closed an alarm.");
        alarms.ActivateToast(arguments);
    }

    [Fact]
    public void SnoozeDurationIsFiveMinutes()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), AlarmService.SnoozeDuration);
    }

    [Fact]
    public void MultipleProvidersShowOneToastForTheSameCompletion()
    {
        var shown = new List<Guid>();
        using var alarms = new AlarmService(toast => shown.Add(Guid.Parse(toast.Tag)), _ => { });
        var timer = new TimerInstance
        {
            Duration = TimeSpan.FromMinutes(1), State = TimerState.Finished, PausedAt = DateTimeOffset.UtcNow
        };
        var completion = new TimerFinishedEventArgs(timer);
        var first = AlarmRequest.FromTimer(completion, isSilent: true);
        alarms.ShowAlarm(first);
        alarms.ShowAlarm(AlarmRequest.FromTimer(completion, isSilent: true));

        Assert.Equal(first.AlarmId, Assert.Single(shown));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissedAlarmUsesAPassiveToast(bool isMissed)
    {
        var request = new AlarmRequest
        {
            TimerId = Guid.NewGuid(),
            Title = "Tea",
            Message = "Finished",
            OriginalDuration = TimeSpan.FromMinutes(4),
            IsMissed = isMissed
        };

        var toast = AlarmService.CreateAlarmToast(request);

        Assert.Equal(!isMissed, toast.Content.GetXml().Contains("scenario=\"alarm\"", StringComparison.Ordinal));
        Assert.Equal(isMissed ? 0u : 3u, toast.Content.GetElementsByTagName("action").Length);
    }
}