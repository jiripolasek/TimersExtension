// ------------------------------------------------------------
// 
// Copyright (c) Jiří Polášek. All rights reserved.
// 
// ------------------------------------------------------------

namespace JPSoftworks.TimersExtension;

internal static class Icons
{
    public static IconInfo ExtensionLogo { get; } = IconHelpers.FromRelativePath("Assets\\StoreLogo.png");

    // Timers

    public static IconInfo TimersIndex { get; } = FromThemedPng("Timer_Index");

    public static IconInfo NewTimer { get; } = FromThemedPng("Timer_New");

    public static IconInfo DismissTimer { get; } = FromThemedPng("Timer_Dismiss");

    public static IconInfo RepeatTimer { get; } = FromThemedPng("Timer_Repeat");

    public static IconInfo StopTimer { get; } = FromThemedPng("Timer_Stop");

    public static IconInfo PausedTimer { get; } = FromThemedPng("Timer_Paused");

    public static IconInfo RunningTimer { get; } = FromThemedPng("Timer_Running");

    public static IconInfo FinishedTimer { get; } = FromThemedPng("Timer_Finished");

    public static IconInfo CancelledTimer { get; } = FromThemedPng("Timer_Stopped");

    public static IconInfo GenericTimer { get; } = FromThemedPng("Timer_Generic");

    public static IconInfo AddTimerTime { get; } = new("\uE710");

    public static IconInfo RestartTimer { get; } = new("\uE777");

    public static IconInfo ShowCountdownWindow { get; } = new("\uE78B");

    // Stopwatch icons

    public static IconInfo StopwatchIndex { get; } = FromThemedPng("Stopwatch_Index");

    public static IconInfo StopwatchRunning { get; }
        = IconHelpers.FromRelativePath("Assets/Icons/Stopwatch_Running.png");

    public static IconInfo StopwatchPaused { get; } = IconHelpers.FromRelativePath("Assets/Icons/Stopwatch_Paused.png");

    public static IconInfo StopwatchStopped { get; }
        = IconHelpers.FromRelativePath("Assets/Icons/Stopwatch_Stopped.png");

    public static IconInfo Stopwatch { get; } = new("\uE916");

    public static IconInfo NewStopwatch { get; } = FromThemedPng("Stopwatch_New");

    public static IconInfo ResetStopwatch { get; } = new("\uE72C");

    public static IconInfo StopStopwatch { get; } = new("\uE71A");

    public static IconInfo StartStopwatch { get; } = new("\uE768");

    public static IconInfo PauseStopwatch { get; } = new("\uE769");

    public static IconInfo Lap { get; } = new("\uE7C1");

    // Generic

    public static IconInfo ChevronDown { get; } = new("\uE70D");

    public static IconInfo ChevronUp { get; } = new("\uE70E");

    public static IconInfo Filter { get; } = new("\uE71C");

    public static IconInfo Delete { get; } = new("\uE74D");

    public static IconInfo Selected { get; } = new("\uE73E");

    public static IconInfo AlarmSound { get; } = new("\uE767");

    private static IconInfo FromThemedPng(string name)
    {
        return IconHelpers.FromRelativePaths($"Assets/Icons/{name}.light.png", $"Assets/Icons/{name}.dark.png");
    }
}