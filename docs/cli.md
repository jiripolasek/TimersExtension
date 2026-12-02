# Timers command line

Install Timers for Command Palette and enable both Command Palette and the Timers extension. Run `cmdpal-timers` or `jpsw-timers` from a terminal in the same Windows session and at the same elevation level as the extension. Both names run the same CLI. If Windows cannot find either command, check **Manage app execution aliases** in Settings.

The CLI uses the same countdowns, alarms, and saved data as the Timers page. When the host is closed, the CLI tries to start Command Palette in the background. This can take several seconds. The host must remain available for live countdowns and alarms.

## Commands

Use `timer` for countdowns and `stopwatch` for stopwatches. Existing countdown commands such as `cmdpal-timers list` still work without the `timer` prefix.

Run `cmdpal-timers` or `cmdpal-timers --help` to see the command groups. Run a group by itself to see its commands, then add `--help` or `-h` to a command for its arguments and options.

```powershell
cmdpal-timers timer
cmdpal-timers timer start --help
cmdpal-timers timer start "Eggs 7m"
cmdpal-timers stopwatch lap --help
cmdpal-timers template
```

| Command | Behavior |
| --- | --- |
| `timer start [--] "<timer query>" [--sound <sound-id>]` | Start a countdown using the same input as the Timers page. Examples include `"Eggs 7m"`, `"1h30m"`, and `"until 15:30"`. A time of day means its next occurrence in your local time zone. Use `--` before a query that starts with a hyphen. |
| `timer start --seconds <seconds> [--name "<name>"] [--sound <sound-id>]` | Start a countdown using a positive whole number of seconds. Scripts can use this form for input independent of regional settings. |
| `timer list [--all] [--limit <count>] [--offset <count>]` | Show running and paused countdowns, including snoozes, and finished countdowns with pending alarms. Use `--all` to include history. Timers appear in creation order, newest first. The default limit is 50, the range is 1 to 100, and the offset defaults to 0. |
| `timer status <timer-id>` | Show one countdown, including its state and remaining time. |
| `timer pause <timer-id>` | Pause a running countdown. |
| `timer resume <timer-id>` | Resume a paused countdown. |
| `timer stop <timer-id>` | Stop a running or paused countdown and keep it in history. |
| `timer restart <timer-id>` | Start an existing countdown again from its original duration. It keeps the same timer ID. |
| `timer wait <timer-id> [--timeout <seconds>]` | Wait for the timer to finish. A stopped timer returns an error. The optional timeout uses whole seconds and includes any time to connect to Command Palette. Ctrl+C cancels the wait and leaves the timer alone. |
| `timer extend <timer-id> <duration>` | Add time using the same behavior as **Add time** in Timers. A paused timer stays paused, and an already finished timer runs for the added duration. |
| `timer dismiss [<timer-id>]` | Without an ID, dismiss the current audio alarm, including during the pause before a reminder. If there is no current audio alarm, dismiss the most recent pending alarm, including silent alarms. With an ID, dismiss that timer's pending alarm. The timer stays in history. |
| `template list [--limit <count>] [--offset <count>]` | List saved templates and their alarm sounds. Paging uses the same limits as `timer list`. |
| `template start <template-id>` | Start a new timer using a saved template's name, duration, and alarm choice. |
| `stopwatch start [--name "<name>"]` | Start a stopwatch. |
| `stopwatch list [--all] [--limit <count>] [--offset <count>]` | List running and paused stopwatches. Use the same history and paging options as `timer list`. |
| `stopwatch status <stopwatch-id>` | Show a stopwatch's state, elapsed time, and latest lap. |
| `stopwatch pause <stopwatch-id>` | Pause a running stopwatch. |
| `stopwatch resume <stopwatch-id>` | Start a pending stopwatch or resume a paused one. |
| `stopwatch stop <stopwatch-id>` | Stop a stopwatch and keep its elapsed time and laps. |
| `stopwatch lap <stopwatch-id>` | Record a lap on a running stopwatch. |

Human-readable lists show the shortest unique ID prefix for each row, with a minimum of four hexadecimal characters. Prefix lookup includes history and other pages of the requested item type. Prefixes are case-insensitive and hyphens are optional. Adding an item can make a previously unique prefix ambiguous. Use the full `id` from JSON in scripts.

Redirected plain text uses the console's output encoding. Use `--json` for UTF-8 output that preserves names in any language.

Timer queries and names accept up to 512 characters. In PowerShell, quote a query or name as a single argument. Add `--json` before the command or after its arguments for machine output. Place it before the command if the name itself is `--json`.

Use `--sound silent` for a notification without audio, or `--sound default` to follow the extension setting. The built-in sound IDs are `aurora`, `gentle-chime`, `bright-bell`, `digital-pulse`, `urgent-alert`, and `classic-chimes`.

Without a timeout, `timer wait` keeps checking until the timer finishes, is stopped or removed, or the CLI loses its connection. It resolves an ID prefix once and then follows that timer by its full ID. The timeout can be up to 4,294,967 seconds.

## JSON contract

Each operational invocation in JSON mode writes a single UTF-8 JSON object followed by a newline. Success goes to stdout and errors go to stderr. JSON mode suppresses background-start progress. Help always uses plain text. The response has `schemaVersion: 1` and an `ok` boolean. Consumers should ignore unknown fields in a supported schema version. The response shapes are defined in the [JSON Schema](cli.schema.json).

On success, countdown commands other than `timer list` and `timer dismiss` return a timer snapshot in `timer`. A successful `timer wait` returns the finished snapshot. `template start` returns the newly started timer.

```json
{
  "schemaVersion": 1,
  "ok": true,
  "timer": {
    "id": "65ced562-c9ad-4e27-b1e0-b9cfe529f280",
    "name": "Eggs",
    "state": "running",
    "durationSeconds": 420,
    "remainingSeconds": 419.991,
    "createdAtUtc": "2026-11-28T12:00:00+00:00",
    "endsAtUtc": "2026-11-28T12:07:00+00:00",
    "alarmSound": "silent",
    "alarmPending": false,
    "snoozed": false
  }
}
```

- `id` is a GUID with hyphens. Names can repeat.
- `name` is the display name. If you omit the name when starting a timer, Timers derives one from the duration.
- `state` is `running`, `paused`, `stopped`, `finished`, or `pending`.
- `durationSeconds` is the original duration. `remainingSeconds` is the time left in the current run, including any extensions or snooze.
- `createdAtUtc` and `endsAtUtc` are UTC timestamps. `endsAtUtc` is `null` if the timer has no scheduled end.
- `alarmSound` identifies the selected sound or `default` when the timer follows the extension setting.
- `alarmPending` is true when the timer is finished and the running extension is still tracking the alarm. This includes silent alarms.
- `snoozed` is true during a running or paused snooze.

A successful mutation confirms that the host applied the change. If the disk write is still pending, the CLI exits with code 0 and includes `"savePending": true` in JSON or prints a notice to stderr in text mode. The extension reports a later save failure. Use the returned ID to check the item. Retrying `start` creates another timer.

`timer list` returns `timers`, an array of the same snapshots. An empty page is a success with `"timers": []`. If the response includes `nextOffset`, pass that value to the next call with the same filter and limit. Each page reads live data. Concurrent changes can shift the page boundaries.

Timer, stopwatch, and template list rows also include `shortId`, the prefix displayed in text mode. `template list` returns `templates`, with each row's `id`, `shortId`, `name`, `durationSeconds`, and `alarmSound`.

Stopwatch commands return a `stopwatch` snapshot, or a `stopwatches` array for `stopwatch list`. A snapshot includes the full `id`, `name`, `state`, `elapsedSeconds`, `createdAtUtc`, and `lapCount`. When there is a lap, `lastLap` includes its `number`, `lapSeconds`, `totalSeconds`, and `recordedAtUtc`. A backward system clock adjustment can yield negative elapsed or lap times, which the CLI reports as zero.

A successful `timer dismiss` returns the full timer ID in `dismissedTimerId`.

On failure, the response contains `error.code` and `error.message`. Branch on the exit code or the error code. The message is for display.

| Exit code | JSON error code | Meaning |
| --- | --- | --- |
| 0 | | The command succeeded. |
| 1 | `host_unavailable` | The CLI could not connect to the running extension. |
| 1 | `internal_error` | The host encountered an unexpected error while handling the command. Check the item's status before retrying a change, since the host may already have applied it. |
| 1 | `storage_read_only` | The CLI rejected the change before applying it because the affected store is read-only for this session. Restart Command Palette once the file is accessible, then retry. |
| 1 | `storage_error` | The change took effect in the running extension. Saving it to disk failed. Check its status before retrying. |
| 1 | `request_unconfirmed` | The CLI did not receive a usable response. Inspect the timer list or status before retrying a change, since the host may have applied it. Every accepted `start` creates a new timer. |
| 2 | `invalid_arguments` | The command, arguments, or timer ID have an invalid format. |
| 2 | `invalid_timer` | The host rejected the timer query, duration, or name. |
| 3 | `timer_not_found`, `stopwatch_not_found`, `template_not_found` | No item of the requested type matches the ID or prefix. |
| 4 | `invalid_state` | The item's current state does not permit the requested operation. |
| 4 | `no_alarm` | There is no pending alarm, or the specified timer has none. |
| 4 | `timer_stopped` | The timer was stopped while waiting or had already been stopped. |
| 5 | `ambiguous_id` | More than one item matches the prefix. Supply more characters. |
| 6 | `wait_timeout` | The wait reached its timeout. |
| 130 | `wait_canceled` | Ctrl+C canceled the wait. |

### PowerShell example

```powershell
$result = cmdpal-timers --json timer start --seconds 420 --name "Eggs" --sound silent
if ($LASTEXITCODE -ne 0) {
    throw "Could not start the timer."
}

$timer = ($result | ConvertFrom-Json).timer
cmdpal-timers --json timer wait $timer.id --timeout 900
```
