# Timers command line

Install Timers for Command Palette and enable both Command Palette and the Timers extension. Run `cmdpal-timers` from a terminal in the same Windows session and at the same elevation level as the extension. The MSIX registers the command as an app execution alias. If Windows cannot find it, check **Manage app execution aliases** in Settings.

The CLI uses the same countdowns, alarms, and saved data as the Timers page. When the host is closed, the CLI tries to start Command Palette in the background. This can take several seconds. The host must remain available for live countdowns and alarms.

## Commands

| Command | Behavior |
| --- | --- |
| `start [--] "<timer query>"` | Start a countdown using the same input as the Timers page. Examples include `"Eggs 4m"`, `"1h30m"`, and `"until 15:30"`. A time of day means its next occurrence in your local time zone. Use `--` before a query that starts with a hyphen. |
| `start --seconds <seconds> [--name "<name>"]` | Start a countdown using a positive whole number of seconds. Scripts can use this form for input independent of regional settings. |
| `list [--all] [--limit <count>] [--offset <count>]` | Show running and paused countdowns, newest first. Use `--all` to include history. The default limit is 50, and the range is 1 to 100. The offset defaults to 0. |
| `status <timer-id>` | Show one countdown, including its state and remaining time. |
| `pause <timer-id>` | Pause a running countdown. |
| `resume <timer-id>` | Resume a paused countdown. |
| `stop <timer-id>` | Stop a running or paused countdown and keep it in history. |
| `restart <timer-id>` | Start an existing countdown again from its original duration. It keeps the same timer ID. |
| `--help` | Show text help. Running the CLI without arguments also shows help. |

Use a full timer ID from `start` or `list`. Timer queries and names accept up to 512 characters. In PowerShell, quote a query or name as a single argument. Add `--json` before the command or after its arguments for machine output. Place it before the command if the name itself is `--json`.

## JSON contract

Each operational invocation in JSON mode writes a single UTF-8 JSON object followed by a newline. Success goes to stdout and errors go to stderr. JSON mode suppresses background-start progress. Help always uses plain text. The response has `schemaVersion: 1` and an `ok` boolean. Consumers should ignore unknown fields in a supported schema version. The response shapes are defined in the [JSON Schema](cli.schema.json).

On success, `start`, `status`, `pause`, `resume`, `stop`, and `restart` return a timer snapshot in `timer`.

```json
{
  "schemaVersion": 1,
  "ok": true,
  "timer": {
    "id": "65ced562-c9ad-4e27-b1e0-b9cfe529f280",
    "name": "Eggs",
    "state": "running",
    "durationSeconds": 240,
    "remainingSeconds": 239.991,
    "createdAtUtc": "2026-11-28T12:00:00+00:00",
    "endsAtUtc": "2026-11-28T12:04:00+00:00"
  }
}
```

- `id` is a GUID with hyphens. Names can repeat.
- `name` is the display name. If you omit the name when starting a timer, Timers derives one from the duration.
- `state` is `running`, `paused`, `stopped`, `finished`, or `pending`.
- `durationSeconds` is the original duration. `remainingSeconds` is the time left in the current run, including any extensions or snooze.
- `createdAtUtc` and `endsAtUtc` are UTC timestamps. `endsAtUtc` is `null` if the timer has no scheduled end.
- A successful mutation confirms that the host accepted the change. Timers saves it through the app's normal persistence path.

`list` returns `timers`, an array of the same snapshots. An empty page is a success with `"timers": []`. If the response includes `nextOffset`, pass that value to the next call with the same filter and limit. Each page reads live data. Concurrent changes can shift the page boundaries.

On failure, the response contains `error.code` and `error.message`. Branch on the exit code or the error code. The message is for display.

| Exit code | JSON error code | Meaning |
| --- | --- | --- |
| 0 | | The command succeeded. |
| 1 | `host_unavailable` | The CLI could not connect to the running extension. |
| 1 | `request_unconfirmed` | The CLI did not receive a usable response. Inspect the timer list or status before retrying a change, since the host may have applied it. Every accepted `start` creates a new timer. |
| 2 | `invalid_arguments` | The command, arguments, or timer ID have an invalid format. |
| 2 | `invalid_timer` | The host could not interpret the timer query or the duration was out of range. |
| 3 | `timer_not_found` | The timer ID does not exist. |
| 4 | `invalid_state` | The timer's current state does not permit the requested operation. |

### PowerShell example

```powershell
$result = cmdpal-timers --json start --seconds 240 --name "Eggs"
if ($LASTEXITCODE -ne 0) {
    throw "Could not start the timer."
}

$timer = ($result | ConvertFrom-Json).timer
cmdpal-timers --json status $timer.id
```
