# Sundial

A light Windows app that shows where your time and your PC's resources go: hours per app, a day at a glance, live CPU, memory and GPU, a stats overlay for games, an internet check, and alerts when something on your PC needs a look. Everything stays on your machine.

https://github.com/user-attachments/assets/e6053dad-5b6c-4209-9e2e-b1af70ac21cb

Sundial in 83 seconds, with made-up data. There is a narrator, and the player starts muted: turn the sound on.

![The Day page: screen time by hour, a timeline of the day, goals and projects](docs/day.png)

## Install

For Windows 10 and 11 (64-bit). Nothing else needs installing: .NET comes inside.

**[Get Sundial from the Microsoft Store](https://apps.microsoft.com/detail/9N4R9T916BWP)** (free, listed as *Sundial: PC Monitor*). This is the easiest way: Microsoft signs it, so Windows shows no warning, and the Store keeps it up to date. It records nothing until you say what it may record.

If you already have the download from this page, uninstall that first, because only one of the two can record. Your history is copied over when the Store version first opens.

**Or download it here:**

1. Download **Sundial-Setup.exe** from the [latest release](../../releases/latest) and open it. Windows may say *"Windows protected your PC"* because this download isn't signed: click **More info**, then **Run anyway**.
2. Setup installs for you only, so it doesn't ask for admin permission. Leave **Start Sundial when I sign in to Windows** ticked.
3. Sundial starts and its dashboard opens. From then on its icon sits by the clock (it may be under the **^** arrow): left-click it for the dashboard, right-click it for today at a glance.

**Without Setup:** download **Sundial.zip** instead and unzip it somewhere it can stay, for example `Documents\Sundial` (not straight from the zip: Windows runs it from a temporary folder that gets cleaned up). Open **Sundial.Agent.exe**, and turn on **Open at sign-in** in **Settings**.

Two things in the download ask for admin permission, because Windows only tells admin programs: the **Test** page, to count a game's frame rate, and **Show speeds** on the **Network** page, to see how much each app downloads and uploads. Say no and everything else still works. The Store version leaves these two out, because the Store doesn't accept apps that need admin permission.

**Update:** the Store version is updated by the Microsoft Store. In the download, **Settings → Check for updates** tells you when there is a newer version (it asks GitHub only when you press it). To install one, run the new **Sundial-Setup.exe**: it closes Sundial, replaces it and starts it again. With the zip: quit Sundial (right-click the icon, then **⋯** → **Quit Sundial**), replace the folder's files with the new zip's, and open `Sundial.Agent.exe` again. Your data is kept either way.

**Uninstall:** in Windows' **Settings → Apps → Installed apps**, find Sundial and choose **Uninstall**. With the zip: turn off **Open at sign-in**, quit Sundial, then delete its folder; to remove its notification registration too, delete `HKCU\Software\Classes\AppUserModelId\Sundial` and `HKCU\Software\Classes\sundial`. The download leaves your data in place: to remove it too, delete `%LOCALAPPDATA%\Sundial`. **Uninstalling the Store version deletes its data with it.**

## The dashboard

Left-click the tray icon to open the dashboard, right-click for the popup (today at a glance, pause, system load). The sidebar is in sections:

<table>
<tr><td><img src="docs/week.png" alt="The Week page: a bar per day, changes against last week, and focus"></td><td><img src="docs/apps.png" alt="The Apps page: every app with its category, today's time and limits"></td></tr>
<tr><td><img src="docs/categories.png" alt="The Categories page: time per category with daily limits"></td><td><img src="docs/limits.png" alt="The Limits page: daily time limits per app and custom alerts"></td></tr>
<tr><td><img src="docs/system.png" alt="The System page: CPU, memory and GPU over the day, temperatures and programs"></td><td><img src="docs/alert-history.png" alt="The Alert history page: the alerts of each day, by kind"></td></tr>
</table>

The pictures show made-up data.

**Overview**
- **Day:** screen time by hour, a timeline you can replay minute by minute (the app or website in front, the load, the temperature, focus sessions and alerts), most used apps, goals, projects, live CPU/memory/GPU and the day's alerts. Browse back day by day.
- **Week:** a bar per day (click one to open it), most used apps, daily average, the change from last week and time per project. The week starts on the day set in Windows' region settings.
- **Year:** the whole year at a glance.

**Time**
- **Apps:** every app and website Sundial has seen, searchable, with today, last 7 days and all time. Set a daily limit here even for an app you haven't opened today.
- **Categories:** time by category, with your own categories and category limits.
- **Projects:** time grouped by project, from keywords you choose.

**Habits**
- **Focus:** focus sessions that keep chosen apps out of the way.
- **Goals:** daily goals per category or for focus time.
- **Limits:** all your daily app limits in one place (**Add limit** picks an app and a time), plus **custom alerts**: screen time today over X, a break reminder every X of non-stop use, CPU above X% or memory above X% for 5 minutes. A limit can be different on some days, such as 1 hour on weekdays and 3 at the weekend.
- **Blocks:** apps that are blocked once their limit is reached. **Blocked hours** keep an app away at set times and on the days you pick, such as every day from 23:00 to 07:00, with or without a daily limit.

**This PC**
- **System:** CPU, memory, GPU and temperatures over time, and per program. Running programs can be closed from here with the **×** button (Sundial asks the app to close first, so you can save your work). **Find out why** answers "why is my PC slow?": it watches the processor, memory, disk, graphics card and heat for 8 seconds, looks for apps that stopped responding, and names what is holding the PC back, with a button to quit it. On a laptop it also shows the battery: its charge, its health compared with new, and which apps were in front while it drained.
- **What changed:** answers "my PC got worse, what happened?". Sundial learns the usual level of this PC's memory, processor, temperature and crashes from its own history, and shows the day one of them moved and stayed there, with what may be behind it: **likely** when a program was measured to grow with it, or only something that happened around the same time. Below it, the installs, updates, drivers, new startup programs and crashes of the last 60 days, grouped by day. Click one to compare the days before and after it. Two things happening together is a clue, not proof. Windows keeps these records for about two months on most PCs, and doesn't note every program that is removed.
- **Startup:** every program that opens with Windows, with a switch for each. Turning one off doesn't remove it, and Task Manager shows the same choice. Microsoft Store apps, and programs set up for everyone on the PC, are changed in Windows Settings.
- **Test:** how a game or app runs on this PC: CPU, graphics card, memory, temperatures and FPS while you use it, and what held it back. Past tests show each one's frame rate and how it moved since that app's test before.
- **Network:** why the internet is slow. One click checks your Wi-Fi signal, your router and your provider, runs a speed test, and says which of them is the weak link. Below it, every program that is connected right now, and with **Show speeds** how much each one is downloading and uploading, and how much data it has moved since you turned that on. The check takes about 25 seconds and talks to Cloudflare's public speed test (up to 600 MB on a fast line); nothing about you or your apps is sent.

**Alerts**
- **History:** every alert Sundial has sent, grouped by day and filterable by kind. Click one to jump to its setting.
- **Settings:** turn each alert on or off, change the numbers that set it off, how it shows and how often it may repeat (see below).

**Settings** (bottom of the sidebar): open at sign-in, how long without input counts as away, the stats overlay, theme, where the data lives, and a check for updates.

## Stats overlay

A small strip on top of everything with **CPU**, **GPU**, **VRAM** and **RAM** use, plus CPU and GPU temperatures when they can be read. Clicks pass through it, so it never gets in the way.

- **When:** in **Settings → Stats overlay**: **In games** (the default: only while an app in the Games category is in front), **Always**, or **Off**. Steam, Epic and Riot games are recognized on their own; move any other game to **Games** on the Apps page.
- **Any time:** **Ctrl+Alt+O** shows or hides it, in a game or not.
- **Where:** a corner of the main screen, top right by default.
- **Cost:** about 0.03% CPU and 3 MB while it shows; nothing while it's hidden.

It works over games in borderless or windowed mode. Games in exclusive fullscreen hide every overlay, Game Bar's included. CPU temperature needs [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) running; GPU temperature works without it.

## Alerts

Sundial sends real Windows notifications. They stay in the notification center, and during **Do not disturb** they wait there quietly instead of being lost. Clicking one opens Sundial.

| Group | Alert | Fires when (Normal) |
|---|---|---|
| Habits | App limits | 5 minutes before a daily limit, when you reach it, then every 30 minutes over |
| | High screen time | Today runs 50% over your 7-day average, and at least an hour more. Once a day |
| | Weekly review | First day of the week: last week's screen time against the week before |
| | Focus sessions | A focus session ends |
| | Goals | You reach a daily goal. Once a day per goal |
| Performance | Busy in the background | An app you're not using holds 20% of the CPU for 10 minutes |
| | Heavy disk activity | An app you're not using reads and writes 30 MB/s for 10 minutes |
| | Unusual memory use | An app uses 3× its usual memory and over 1 GB, or the PC's memory is 90% full |
| | Memory leak | A program's memory climbs for 2 hours, by at least 1.5× and 512 MB, without coming back down |
| | Running hot | CPU at 90°C, GPU at 85°C or a drive at 70°C for 5 minutes |
| Upkeep | Disk almost full | A drive under 10% free and under 20 GB free |
| | Restart needed | 14 days without a restart, or Windows Update waiting a day for one |
| Security | New startup program | Something new is set to start with Windows |
| | Camera and microphone | An app starts using your camera or microphone |
| | Remote access | Remote Desktop gets turned on, or someone connects remotely |
| | Protection off | Windows Security says the antivirus or firewall is off, or out of date |

"Usual" memory is learned on your PC, so that alert starts after about an hour of observation.

In **Alerts → Settings**:
- **Sensitivity:** **Less**, **Normal** or **More** sets every number at once. Change any number by hand and it becomes **Custom**.
- **Show as:** **Banner** (pops up and stays in the notification center), **Silent** (notification center only, no pop-up) or **Sundial only** (just History).
- **Repeat:** every time, hourly at most, or daily at most.
- **Sound:** one switch for all of Sundial's notifications.

Limits always fire at the exact time you set.

## Connect an AI app (MCP)

Sundial can answer an AI app that speaks the [Model Context Protocol](https://modelcontextprotocol.io), such as Claude, so you can ask it things like "where did my week go?", "what was heating my PC yesterday?", "what changed before my PC got slow?" or "how often did I go over my limits?".

Nothing is connected until you do it yourself. Add Sundial to your AI app as a local server that runs `Sundial.exe --mcp`:

- **Claude Code:** `claude mcp add sundial -- "C:\path\to\Sundial.exe" --mcp`
- **Claude Desktop and most others:** in the app's MCP settings file, add
  ```json
  { "mcpServers": { "sundial": { "command": "C:\\path\\to\\Sundial.exe", "args": ["--mcp"] } } }
  ```

**Settings → AI apps** shows both lines with your own path filled in, ready to copy, and has the switch that lets AI apps use Sundial at all. With Setup, the file is at `C:\Users\<you>\AppData\Local\Programs\Sundial\Sundial.exe`.

| It can read | What that is |
|---|---|
| `screen_time` | Minutes per day, app, website and category, for the days you ask about |
| `pc_health` | Processor, memory and graphics card load, temperatures, and the programs that used the most |
| `what_changed` | The days this PC's usual levels moved, what may be behind it, and the installs, updates, drivers, startup programs and crashes of up to 60 days |
| `alerts` | The alerts Sundial showed you |
| `habits` | Your limits, your goals with the last 7 days, and recent focus sessions |

- **It only reads, unless you say otherwise.** Connected as above, it cannot change a limit, a setting or any data.
- **It runs only while the AI app keeps it open**, shows no window, and makes no internet connection of its own.
- **What the AI app reads leaves your PC:** it goes to whoever runs that AI. That is app and website names with their times, how the PC ran, and with `what_changed` the programs, updates and drivers that were installed or removed and what crashed. Never page titles or addresses, which Sundial doesn't keep, and never a program's full path.

**Letting it change things.** Add `--allow-changes` after `--mcp` (in the settings file: `"args": ["--mcp", "--allow-changes"]`) and the AI app can also do these, so you can say "limit Chat to 45 minutes a day" or "start a 25-minute focus session without Chat":

| It can change | What that is |
|---|---|
| `set_limit` | Set, change or remove the daily limit of an app or a category, with or without blocking |
| `set_goal` | Set, change or remove a daily goal |
| `focus_session` | Start a focus session, or end the running one |

That is all it can change: it cannot delete your data or touch settings. Removing or raising a limit lifts its block, as it does when you do it yourself. Everything it does shows in the dashboard, where you can undo it. Most AI apps also ask you before each change.

## How it is built

Two programs, so the part that is always running stays tiny:

| Program | What it does | Runs |
|---|---|---|
| `Sundial.Agent` | Tray icon. Tracks the app in front (event-driven, no polling), skips idle/locked/sleep time, saves to SQLite once a minute, extracts each app's icon, enforces limits, blocks and focus, watches the PC for the alerts above, and draws the stats overlay. Raw Win32, no UI framework. | Always, about 20 MB private memory and well under 0.1% CPU |
| `Sundial` | The dashboard (Avalonia). Reads the same database, and for **What changed** the records Windows keeps anyway, only when you open that page or an AI app asks what changed. | Only while its window is open |

Data lives in `%LOCALAPPDATA%\Sundial\` (`sundial.db`, `icons\`), or in the app's own package folder for the Store version. It holds app and website names with their times, how the PC ran, alerts and your settings, never window titles or web addresses. [PRIVACY.md](PRIVACY.md) lists everything. **What changed** stores nothing: it reads Windows' own records each time.

## Build and run

Needs the .NET 10 SDK.

```powershell
dotnet build src\Sundial.Agent -c Release
dotnet build src\Sundial -c Release
bin\Release\Sundial.Agent.exe
```

Open data folder and Quit live in the popup's **⋯** menu; Shift+right-click shows the classic tray menu. The dashboard process stays ready for about 30 seconds after its last window closes, then frees its memory.

Self-checks: `Sundial.Agent.exe --selftest` and `Sundial.exe --selftest` (exit code 0 means pass). `Sundial.Agent.exe --test-notify` sends one test notification (`--quiet` for the Silent style).

## Signing and privacy

Microsoft signs the Store version. The downloads on this page are not signed, which is why Windows shows the *"Windows protected your PC"* notice the first time.

- **Build:** each download (the Setup program and the zip) is built from this repository by [GitHub Actions](.github/workflows/release.yml), on GitHub's own machines.
- **Privacy:** this program will not transfer any information to other networked systems unless specifically requested by the user or the person installing or operating it. The [privacy policy](PRIVACY.md) says what it records, where that is kept, and the three things that leave the PC, each only when you ask for it: the connection check, the check for updates, and an AI app you connect yourself.

## License

[MIT](LICENSE).
