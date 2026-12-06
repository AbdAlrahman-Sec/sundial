# Sundial

A light Windows app that shows where your time and your PC's resources go: hours per app, a day at a glance, and live CPU, memory and GPU. Everything stays on your machine.

## Install

For Windows 10 and 11 (64-bit). Nothing else needs installing: .NET comes inside the download.

1. Download **Sundial.zip** from the [latest release](../../releases/latest).
2. Unzip it somewhere it can stay, for example `Documents\Sundial`. (Not straight from the zip: Windows runs it from a temporary folder that gets cleaned up.)
3. Open **Sundial.Agent.exe**. The first time, Windows may say *"Windows protected your PC"* because the app isn't signed: click **More info**, then **Run anyway**.
4. A Sundial icon appears by the clock (it may be under the **^** arrow). Click it to open the dashboard.
5. In **Settings**, turn on **Open at sign-in** so Sundial starts with Windows.

The **Test** tab asks for admin permission to count a game's frame rate. Say no and the test still runs, without FPS.

**Update:** quit Sundial (right-click the icon, then **â‹¯** â†’ **Quit Sundial**), replace the folder's files with the new zip's, and open `Sundial.Agent.exe` again. Your data is kept.

**Uninstall:** turn off **Open at sign-in**, quit Sundial, then delete its folder. To remove its notification registration too, delete `HKCU\Software\Classes\AppUserModelId\Sundial` and `HKCU\Software\Classes\sundial`. To remove your data too, delete `%LOCALAPPDATA%\Sundial`.

## How it is built

Two programs, so the part that is always running stays tiny:

| Program | What it does | Runs |
|---|---|---|
| `Sundial.Agent` | Tray icon. Tracks the app in front (event-driven, no polling), skips idle/locked/sleep time, saves to SQLite once a minute, extracts each app's icon, enforces daily app limits and watches for unusual CPU/memory use, sending Windows notifications. Raw Win32, no UI framework. | Always, about 20 MB private memory and well under 0.1% CPU |
| `Sundial` | The dashboard (Avalonia). Reads the same database read-only. | Only while its window is open |

Data lives in `%LOCALAPPDATA%\Sundial\` (`sundial.db`, `icons\`). Only program paths, names and icons are stored, never window titles.

## Build and run

Needs the .NET 10 SDK.

```powershell
dotnet build src\Sundial.Agent -c Release
dotnet build src\Sundial -c Release
bin\Release\Sundial.Agent.exe
```

Left-click the tray icon to open the dashboard, right-click for the popup (today at a glance, pause, system load). Open data folder and Quit live in the popup's â‹¯ menu; Shift+right-click still shows the classic tray menu. The UI process stays warm for 5 minutes after its last window closes, so the next click opens instantly.

Self-checks: `Sundial.Agent.exe --selftest` and `Sundial.exe --selftest` (exit code 0 means pass).

## The dashboard

- **Day:** screen time by hour, most used apps, live CPU/memory/GPU and the day's alerts. Browse back day by day.
- **Week:** a bar per day (click one to open it), most used apps, daily average and the change from last week. The week starts on the day set in Windows' region settings.
- **Year, Categories, System:** a year at a glance, time by category (with your own categories and limits), and CPU, memory, GPU and temperatures over time, per program.
- **Test:** how a game or app runs on this PC: CPU, graphics card, memory, temperatures and FPS while you use it, and what held it back.
- **Blocks, Focus, Goals, Projects:** apps blocked once their limit is reached, focus sessions that block chosen apps, daily goals per category or for focus, and time grouped by project from keywords.
- **Apps:** every app Sundial has seen, searchable, with today, last 7 days and all time. Set a daily limit here even for an app you haven't opened today.
- **Limits:** all your daily app limits in one place (**Add limit** picks an app and a time), plus **custom alerts**: screen time today over X, a break reminder every X of non-stop use, CPU above X% or memory above X% for 5 minutes. Each custom alert can be switched off or removed.
- **Alerts → History:** every notification Sundial has sent, grouped by day and filterable by kind.
- **Alerts → Settings:** turn each alert on or off, change the numbers that set it off, how it shows (**Banner**, **Silent** in the notification center, or **Sundial only**) and how often it may repeat; plus one switch for sound.
- **Settings:** open at sign-in, how long without input counts as away, theme, and where the data lives.

## Limits and alerts

- **Daily limits:** on the Limits page (**Add limit**), or the hourglass next to an app on the Day and Apps pages. Sundial notifies you 5 minutes before the limit, when you reach it, and every 30 minutes after.
- **Background CPU:** a program (not the one you are using) holding 20% or more of the whole CPU for 10 minutes.
- **Memory:** a program using 3Ã— its own usual memory and over 1 GB. "Usual" is learned on your PC, so this starts after about an hour of observation.
- **Screen time:** once a day, when today is well above your 7-day average.

Alerts also appear in the dashboard's Alerts list. `Sundial.Agent.exe --test-notify` shows one test notification.

Each kind can be turned off under **Alerts → Settings**. **Sensitivity** (Less / Normal / More) is a preset for every number there; change any number by hand and it becomes **Custom**. Limits always fire at the exact time you set.
