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

## The dashboard

- **Day:** screen time by hour, most used apps, live CPU/memory/GPU and the day's alerts. Browse back day by day.
- **Week:** a bar per day (click one to open it), most used apps, daily average and the change from last week. The week starts on the day set in Windows' region settings.
- **Apps:** every app Sundial has seen, searchable, with today, last 7 days and all time. Set a daily limit here even for an app you haven't opened today.
- **Limits:** all your daily app limits in one place (**Add limit** picks an app and a time), plus **custom alerts**: screen time today over X, a break reminder every X of non-stop use, CPU above X% or memory above X% for 5 minutes. Each custom alert can be switched off or removed.
- **Alerts:** every notification Sundial has sent, grouped by day, filterable by kind.
- **Settings:** open at sign-in, how long without input counts as away, which notifications are on, theme, and where the data lives.

## Limits and alerts

- **Daily limits:** on the Limits page (**Add limit**), or the hourglass next to an app on the Day and Apps pages. Sundial notifies you 5 minutes before the limit, when you reach it, and every 30 minutes after.
- **Background CPU:** a program (not the one you are using) holding 20% or more of the whole CPU for 10 minutes.
- **Memory:** a program using 3× its own usual memory and over 1 GB. "Usual" is learned on your PC, so this starts after about an hour of observation.
- **Screen time:** once a day, when today is well above your 7-day average.

Alerts also appear in the dashboard's Alerts list. `Sundial.Agent.exe --test-notify` shows one test notification.

Each kind can be turned off in Settings. **Sensitivity** (Less / Normal / More) moves the CPU, memory and screen-time thresholds; limits always fire at the exact time you set.
