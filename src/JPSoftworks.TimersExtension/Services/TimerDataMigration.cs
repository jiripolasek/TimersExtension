// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using Windows.Storage;

namespace JPSoftworks.TimersExtension.Services;

internal static partial class TimerDataMigration
{
    private static readonly string[] DataFiles = ["timers.json", "templates.json", "stopwatches.json"];

    internal static string PrepareLogDirectory(string dataDirectory)
    {
        var logs = Path.Combine(dataDirectory, "Logs");
        try
        {
            Directory.CreateDirectory(logs);
            foreach (var source in Directory.EnumerateFiles(dataDirectory, "log*.txt"))
            {
                var name = Path.GetFileName(source);
                if (LegacyLogName().IsMatch(name))
                {
                    MoveLegacyLog(source, logs, name);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not prepare the Timers log directory '{0}': {1}", logs, ex.Message);
        }

        return logs;
    }

    [GeneratedRegex(@"\Alog(?:[0-9]{8}(?:_[0-9]{3,})?)?\.txt\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LegacyLogName();

    private static void MoveLegacyLog(string source, string directory, string name)
    {
        try
        {
            var destination = Path.Combine(directory, name);
            for (var copy = 1; File.Exists(destination); copy++)
            {
                destination = Path.Combine(directory, $"{Path.GetFileNameWithoutExtension(name)}.previous-{copy}.txt");
            }

            File.Move(source, destination);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A previous host may still be writing this log. Retry it on the next launch.
            Trace.TraceWarning("Could not move Timers log '{0}': {1}", source, ex.Message);
        }
    }

    internal static string Prepare(string directory)
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Migrate(directory, Path.Combine(localAppData, "PowerToys", "CommandPalette", "Timers"),
            ApplicationData.Current.LocalFolder.Path);
    }

    internal static string Migrate(string directory, string previousData, string previousSettings)
    {
        var completed = Path.Combine(directory, ".profile-migrated-v1");
        if (File.Exists(completed))
        {
            return directory;
        }

        Directory.CreateDirectory(directory);
        MoveIfMissing(Path.Combine(previousSettings, SettingsManager.FileName),
            Path.Combine(directory, SettingsManager.FileName));
        foreach (var name in DataFiles)
        {
            var source = Path.Combine(previousData, name);
            var destination = Path.Combine(directory, name);
            MoveIfMissing(source + ".bak", destination + ".bak");
            MoveIfMissing(source, destination);
        }

        // A reset in the new directory must not resurrect a conflicting legacy file.
        using var marker = File.OpenHandle(completed, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite);
        return directory;
    }

    private static void MoveIfMissing(string source, string destination)
    {
        if (File.Exists(destination))
        {
            return;
        }

        try
        {
            File.Move(source, destination);
        }
        catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException ||
                                     File.Exists(destination))
        {
            // Older profiles may lack individual files. Another activation can also finish the move first.
        }
    }
}