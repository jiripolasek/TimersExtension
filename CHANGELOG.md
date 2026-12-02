# Changelog

All notable changes to Timers for Command Palette are documented in this file.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/).

## [Unreleased](https://github.com/jiripolasek/TimersExtension/compare/v0.4.0...HEAD)

## [0.4.0](https://github.com/jiripolasek/TimersExtension/compare/v0.2.0...v0.4.0)

### Added

- Open any timer or stopwatch in a resizable pop-out window from Command Palette or the Dock. Use compact or full-screen mode, or keep the window always on top.
- Use `cmdpal-timers` or `jpsw-timers` to control countdowns and stopwatches, start saved templates, wait for a timer to finish, or dismiss an alarm. Scripts can use versioned JSON output, including notices for pending saves and errors when storage fails. [CLI reference](https://github.com/jiripolasek/TimersExtension/blob/v0.4.0/docs/cli.md)

### Changed

- Audible alarms now ring for up to 30 seconds by default, then pause and ring once more for five seconds if the alarm is still pending. Adjust the initial duration or turn off **Limit alarm ringing** in settings.
- Migrate settings, timers, templates, stopwatches, and their backups from older profiles.
- Use regional number and clock formats in timer queries. Accept full-width digits and attached duration units in Japanese, Korean, and Chinese input.

### Fixed

- Show one Windows notification per completed timer. **Stop**, **Snooze**, and **Restart** act on the original timer directly from the notification, even after the extension restarts.
- Keep the last readable backup when saving after a recovery.
- Reject malformed timing queries before starting a timer.

## [0.2.0](https://github.com/jiripolasek/TimersExtension/releases/tag/v0.2.0) - 2026-11-30

First public release of Timers for Command Palette, with MSIX packages for x64 and ARM64.

### Added

- Run named countdown timers and stopwatches side by side. Timers, reusable templates, stopwatches, and recorded laps are saved across restarts.
- Start a timer from Command Palette Home or the Timers page by entering a duration such as `Focus 25m` or a local finish time such as `until 15:30`. Results preview the finish time or countdown duration.
- Start a saved timer template or a named stopwatch from Home. Use **Repeat last timer**, **Stop next timer**, or **Dismiss ringing timer** for quick control.
- Search timers and stopwatches by name, filter by state, and expand older finished results. Use **Clear finished timers…** to clear finished and stopped countdowns from the overview.
- Record stopwatch laps with split and total times, see the fastest and slowest laps, and copy elapsed time.
- Choose an alarm sound per timer or template, preview the default sound and volume in settings, or use silent notifications. Snooze a finished timer for five minutes.
- Add one or five minutes to a countdown from its list row, details, or Dock menu. Use **Restart** to start the countdown at its original duration.
- Pin individual timers, stopwatches, and saved templates to the Dock. Add bands for all active items, the latest active item, or quick access to each list. Live buttons show remaining or elapsed time in Compact mode.
- Choose when countdowns show seconds, enable animated timer icons, and configure deletion confirmations.

#### First Dock shortcut

1. In **Timers**, choose **New timer**, enter `Tea` and `4m`, and enable **Save as template** before starting the timer.
2. Under **Saved templates**, right-click **Tea** (**4 min**) and choose **Pin to Dock**.
3. Click the pinned template. The timer starts and Command Palette shows **Started Tea · 4 min**.

You can choose which templates to pin and arrange them using the Dock's controls. [Command Palette Dock](https://learn.microsoft.com/en-us/windows/powertoys/command-palette/dock#pin-commands-to-the-dock)
