// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.IO;
using JPSoftworks.TimersExtension.Services;
using Microsoft.CommandPalette.Extensions.Toolkit;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class SettingsPresentationTests
{
    [Fact]
    public void AlarmRingingSettingsDefaultAndPersistThroughTheSettingsForm()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"jpsoftworks.timersextension.AlarmVolume":"0.5"}""");
            var settings = new SettingsManager(path);
            Assert.True(settings.LimitAlarmRinging);
            Assert.Equal(TimeSpan.FromSeconds(30), settings.AlarmRingDuration);

            var form = Assert.IsType<SettingsForm>(Assert.Single(settings.Settings.ToContent()));
            Assert.Contains("Limit alarm ringing", form.TemplateJson, StringComparison.Ordinal);
            Assert.Contains("Alarm ring duration", form.TemplateJson, StringComparison.Ordinal);
            form.SubmitForm("""
                            {
                              "jpsoftworks.timersextension.LimitAlarmRinging": "false",
                              "jpsoftworks.timersextension.AlarmRingDuration": "10"
                            }
                            """, "{}");

            var reloaded = new SettingsManager(path);
            Assert.False(reloaded.LimitAlarmRinging);
            Assert.Equal(TimeSpan.FromSeconds(10), reloaded.AlarmRingDuration);
            Assert.Equal(0.5, reloaded.AlarmVolume);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("always", 600, true)]
    [InlineData("under-1-minute", 59, true)]
    [InlineData("under-1-minute", 60, false)]
    [InlineData("under-5-minutes", 299, true)]
    [InlineData("under-5-minutes", 300, false)]
    [InlineData("under-10-minutes", 599, true)]
    [InlineData("under-10-minutes", 600, false)]
    [InlineData("never", 1, false)]
    public void ShouldShowTimerSecondsHonorsThreshold(string mode, double seconds, bool expected)
    {
        Assert.Equal(expected, SettingsManager.ShouldShowTimerSeconds(mode, TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void CountdownProgressDefaultsToDrainAndPersistsFill()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """{"jpsoftworks.timersextension.ConfirmClearAll":"false"}""");
            var settings = new SettingsManager(path);
            Assert.False(settings.FillCountdownProgress);
            Assert.False(settings.ConfirmClearAll);

            settings.Settings.Update("""{"jpsoftworks.timersextension.FillCountdownProgress":"fill"}""");
            settings.SaveSettings();

            var reloaded = new SettingsManager(path);
            Assert.True(reloaded.FillCountdownProgress);
            Assert.False(reloaded.ConfirmClearAll);
        }
        finally
        {
            File.Delete(path);
        }
    }
}