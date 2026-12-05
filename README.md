# Sundial

A light Windows app that shows where your time and your PC's resources go: hours per app, a day at a glance, and live CPU, memory and GPU. Everything stays on your machine.

## How it is built

Two programs, so the part that is always running stays tiny:

| Program | What it does | Runs |
|---|---|---|
| `Sundial.Agent` | Tray icon. Tracks the app in front (event-driven, no polling), skips idle/locked/sleep time, saves to SQLite once a minute, extracts each app's icon. Raw Win32, no UI framework. | Always, about 7 MB private memory |
| `Sundial` | The dashboard (Avalonia). Reads the same database read-only. | Only while its window is open |

Data lives in `%LOCALAPPDATA%\Sundial\` (`sundial.db`, `icons\`). Only program paths, names and icons are stored, never window titles.

## Build and run

Needs the .NET 10 SDK.

```powershell
dotnet build src\Sundial.Agent -c Release
dotnet build src\Sundial -c Release
bin\Release\Sundial.Agent.exe
```

Left-click the tray icon to open the dashboard, right-click for the menu.

Self-checks: `Sundial.Agent.exe --selftest` and `Sundial.exe --selftest` (exit code 0 means pass).
