// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.IO;
using JPSoftworks.TimersExtension.Services;

namespace JPSoftworks.TimersExtension.Tests;

public sealed class TimerDataMigrationTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("TimersMigration-");
    private readonly string _previousData;
    private readonly string _previousSettings;
    private readonly string _directory;

    public TimerDataMigrationTests()
    {
        this._previousData = this._root.CreateSubdirectory("previous-data").FullName;
        this._previousSettings = this._root.CreateSubdirectory("previous-settings").FullName;
        this._directory = this._root.CreateSubdirectory("TimersExtension").FullName;
    }

    public void Dispose() => this._root.Delete(true);

    private string Migrate() => TimerDataMigration.Migrate(this._directory, this._previousData, this._previousSettings);

    [Fact]
    public void ExistingProfilesMoveOnlyHostLogsIntoLogsDirectory()
    {
        this.Migrate();
        string[] names = ["log.txt", "log20261128.txt", "log20261128_001.txt"];
        foreach (var name in names)
        {
            File.WriteAllText(Path.Combine(this._directory, name), name);
        }

        var settings = Path.Combine(this._directory, "settings.json");
        var notes = Path.Combine(this._directory, "log-notes.txt");
        File.WriteAllText(settings, "{}");
        File.WriteAllText(notes, "notes");

        var logs = TimerDataMigration.PrepareLogDirectory(this._directory);
        Assert.Equal(Path.Combine(this._directory, "Logs"), logs);
        Assert.Equal(logs, TimerDataMigration.PrepareLogDirectory(this._directory));
        foreach (var name in names)
        {
            Assert.False(File.Exists(Path.Combine(this._directory, name)));
            Assert.Equal(name, File.ReadAllText(Path.Combine(logs, name)));
        }

        Assert.Equal("{}", File.ReadAllText(settings));
        Assert.Equal("notes", File.ReadAllText(notes));
    }

    [Fact]
    public void LockedLogIsRetriedWithoutOverwritingNewerLogs()
    {
        const string name = "log20261201.txt";
        var source = Path.Combine(this._directory, name);
        File.WriteAllText(source, "old host");
        File.WriteAllText(Path.Combine(this._directory, "log20261130.txt"), "yesterday");
        string logs;
        using (File.Open(source, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
        {
            logs = TimerDataMigration.PrepareLogDirectory(this._directory);
            Assert.True(File.Exists(source));
            Assert.Equal("yesterday", File.ReadAllText(Path.Combine(logs, "log20261130.txt")));
        }

        var current = Path.Combine(logs, name);
        var firstCopy = Path.Combine(logs, "log20261201.previous-1.txt");
        File.WriteAllText(current, "new host");
        File.WriteAllText(firstCopy, "earlier copy");
        TimerDataMigration.PrepareLogDirectory(this._directory);

        Assert.False(File.Exists(source));
        Assert.Equal("old host", File.ReadAllText(Path.Combine(logs, "log20261201.previous-2.txt")));
        Assert.Equal("new host", File.ReadAllText(current));
        Assert.Equal("earlier copy", File.ReadAllText(firstCopy));
    }

    [Fact]
    public void FirstActivationMovesOwnedFilesAndPreservesBackups()
    {
        string[] files =
        [
            "timers.json", "timers.json.bak", "templates.json", "templates.json.bak", "stopwatches.json",
            "stopwatches.json.bak"
        ];
        foreach (var name in files)
        {
            File.WriteAllText(Path.Combine(this._previousData, name), name);
        }

        var oldSettings = Path.Combine(this._previousSettings, "settings.json");
        const string preferences = """{"jpsoftworks.timersextension.ConfirmDeletion":"true","future-key":null}""";
        File.WriteAllText(oldSettings, preferences);
        var unfinished = Path.Combine(this._previousData, "timers.json.tmp");
        File.WriteAllText(unfinished, "unfinished");

        using var services = new ExtensionServiceContainer(this.Migrate);
        Assert.NotNull(services.GetAlarmServiceForActivation());
        Assert.True(services.Settings.ConfirmDeletion);
        Assert.Equal(Path.Combine(this._directory, "settings.json"), services.Settings.FilePath);
        Assert.Equal(preferences, File.ReadAllText(services.Settings.FilePath));
        Assert.False(File.Exists(oldSettings));
        foreach (var name in files)
        {
            Assert.Equal(name, File.ReadAllText(Path.Combine(this._directory, name)));
            Assert.False(File.Exists(Path.Combine(this._previousData, name)));
        }

        Assert.True(File.Exists(unfinished));
        Assert.False(File.Exists(Path.Combine(this._directory, "timers.json.tmp")));
    }

    [Fact]
    public void ExistingDestinationWinsAndResetDoesNotResurrectOldFiles()
    {
        var source = Path.Combine(this._previousData, "timers.json");
        var destination = Path.Combine(this._directory, "timers.json");
        File.WriteAllText(source, "old");
        File.WriteAllText(destination, "current");
        File.WriteAllText(Path.Combine(this._previousData, "templates.json.bak"), "[]");

        this.Migrate();
        Assert.Equal("current", File.ReadAllText(destination));
        Assert.Equal("old", File.ReadAllText(source));
        using var storage = new TimerStorage(this._directory);
        storage.InitializeStarterTemplates();
        Assert.False(File.Exists(Path.Combine(this._directory, "templates.json")));
        Assert.Equal("[]", File.ReadAllText(Path.Combine(this._directory, "templates.json.bak")));

        File.Delete(destination);
        this.Migrate();
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void IncompleteMigrationRetriesBeforeOpeningStores()
    {
        var oldSettings = Path.Combine(this._previousSettings, "settings.json");
        File.WriteAllText(oldSettings, """{"jpsoftworks.timersextension.ConfirmDeletion":"true"}""");
        var source = Path.Combine(this._previousData, "timers.json");
        File.WriteAllText(source, "[]");
        using var services = new ExtensionServiceContainer(this.Migrate);
        using (File.Open(source, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.ThrowsAny<IOException>(() => services.GetAlarmServiceForActivation());
            Assert.False(File.Exists(Path.Combine(this._directory, "timers.json")));
        }

        Assert.True(services.Settings.ConfirmDeletion);
        Assert.Equal("[]", File.ReadAllText(Path.Combine(this._directory, "timers.json")));
        Assert.False(File.Exists(source));
    }

    [Fact]
    public void FreshPackageStillGetsStarterTemplates()
    {
        TimerDataMigration.Migrate(this._directory, Path.Combine(this._root.FullName, "absent"),
            this._previousSettings);
        using var storage = new TimerStorage(this._directory);
        storage.InitializeStarterTemplates();
        Assert.NotEmpty(storage.LoadTemplates());
        Assert.False(File.Exists(Path.Combine(this._directory, "settings.json")));
    }
}