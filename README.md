# Sundial

A light Windows app that shows where your time and your PC's resources go: hours per app, a day at a glance, and live CPU, memory and GPU. Everything stays on your machine.

## How it is built

Two programs, so the part that is always running stays tiny:

| Program | What it does | Runs |
|---|---|---|
| `Sundial.Agent` | Tray icon. Tracks the app in front (event-driven, no polling), skips idle/locked/sleep time, saves to SQLite once a minute, extracts each app's icon, enforces daily app limits and watches for unusual CPU/memory use, sending Windows notifications. Raw Win32, no UI framework. | Always, about 7 MB private memory |
| `Sundial` | The dashboard (Avalonia). Reads the same database read-only. | Only while its window is open |

Data lives in `%LOCALAPPDATA%\Sundial\` (`sundial.db`, `icons\`). Only program paths, names and icons are stored, never window titles.

## Build and run

Needs the .NET 10 SDK.

```powershell
dotnet build src\Sundial.Agent -c Release
dotnet build src\Sundial -c Release
bin\Release\Sundial.Agent.exe
```

Left-click the tray icon to open the dashboard, right-click for the popup (today at a glance, pause, system load). Open data folder and Quit live in the popup's ⋯ menu; Shift+right-click still shows the classic tray menu. The UI process stays warm for 5 minutes after its last window closes, so the next click opens instantly.

Self-checks: `Sundial.Agent.exe --selftest` and `Sundial.exe --selftest` (exit code 0 means pass).

## Limits and alerts

- **Daily limits:** in the dashboard, click the hourglass next to an app. Sundial notifies you 5 minutes before the limit, when you reach it, and every 30 minutes after.
- **Background CPU:** a program (not the one you are using) holding 20% or more of the whole CPU for 10 minutes.
- **Memory:** a program using 3× its own usual memory and over 1 GB. "Usual" is learned on your PC, so this starts after about an hour of observation.
- **Screen time:** once a day, when today is well above your 7-day average.

Alerts also appear in the dashboard's Alerts list. `Sundial.Agent.exe --test-notify` shows one test notification.
