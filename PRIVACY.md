# Sundial privacy policy

Last changed: 29 December 2026. This covers Sundial for Windows, both the Microsoft Store version ("Sundial: PC Monitor") and the version downloaded from [github.com/AbdAlrahman-Sec/sundial](https://github.com/AbdAlrahman-Sec/sundial). Where the two differ, it says so.

**In short:** Sundial records how this PC is used and how it runs, and keeps that record on the PC. There is no account and no advertising. Sundial sends no usage data, records or error reports to its developer.

**Version 0.6.0 and older,** which exist only as a download, differ in two ways. They have no **Record websites** or **Let AI apps use Sundial** switch. And they recognize fewer private windows: site names from private windows of Chrome, and of Firefox in languages other than English, can be saved like any other.

## Your choice

- **Store version:** nothing is recorded until you choose **Apps only** or **Apps and websites** the first time you open it.
- **Downloaded version:** apps and websites are recorded from the first start.
- **Both:** **Record websites** in Settings turns websites on or off at any time. **Pause tracking**, in the menu of Sundial's icon, stops the recording of apps and websites until you resume or Sundial restarts. While paused, Sundial still records how busy the PC is, and which programs keep it busy.

## What Sundial records

- **Apps:** the program's name, icon and location on the drive, when it was open and when it was in front. The location can contain your Windows user name.
- **Websites, if you allow it:** the site's name, such as "YouTube" or "example.com", and when it was in front.
- **The PC:** every 30 seconds, how busy the processor, memory and graphics card are, the temperatures it can read and the battery's charge. Also hourly totals and the usual memory use of each program.
- **Alerts it showed you,** with their time and text. An alert can name an app that used the camera or microphone, or a new program that starts with Windows. It can also say that someone connected to this PC remotely, and when, but not who.
- **The names of the programs that start with Windows,** and whether Remote Desktop is on, so it can tell you when that changes.
- **What you set up:** limits, blocked hours, categories, goals, projects with their keywords, focus sessions and settings.
- **The results of tests** you run on the Test page, with the app's name and location.
- **An error log,** for faults in Sundial itself. It can contain the location of a file.

It does **not** record what you type, where you click, pictures of your screen, the contents of pages or files, or anything from the camera or microphone. To know that you stepped away, it checks only how long ago the mouse or keyboard was last used.

## How it gets the names of websites

While a browser it knows is in front (such as Chrome, Edge, Firefox, Brave, Opera or Vivaldi), Sundial reads the text of the address bar about once a second. It uses UI Automation, the part of Windows made for screen readers, and skips the bar while you are typing in it.

- **Only the site's name is saved.** For a few sites it uses the start of the path to tell them apart, for example Google Docs from Google Sheets. If the address is an IP address, that is saved as the name. The full address, the page and your search words are held in memory only and are never saved.
- **If it can't find the address bar,** it looks in the window's title for the name of a well-known site, and saves nothing if there is none.
- **Private windows of Chrome, Edge and Firefox are left out:** no site from them is saved. Sundial recognizes them by the words the browser adds to the window's name. Another browser may not add such words, and then its private windows are recorded like any other.
- **The time spent in the browser itself is counted as an app,** private windows included.

## What it reads but does not save

- Window titles, to recognize private windows, to match your project keywords, and to list the open apps on the Test page.
- Windows' own records of installs, updates, drivers and crashes, when you open **What changed** or an AI app you connected asks for it.
- The programs that are connected to the internet and the addresses they are connected to, while the **Network** page shows them.
- The strength and band of your Wi-Fi, and the identifier of the access point it needs to find the band, during the connection check. Windows may ask for permission to use your location for this. Sundial doesn't work out where you are, and the check runs without the permission too.

## Where it is kept

In a folder of your Windows account on this PC. Settings, under **Data**, shows it.

- **Store version:** `%LOCALAPPDATA%\Packages\<the package's name>\LocalCache\Local\Sundial`
- **Downloaded version:** `%LOCALAPPDATA%\Sundial`

Sundial does not encrypt these files itself. Your Windows account protects them, and Windows' drive encryption does if it is on. Other programs you run, and administrators of this PC, can read them.

## What leaves this PC, and when

1. **The connection check,** only when you press **Check my connection** on the Network page. It sends short test signals to your router and to Cloudflare (1.1.1.1), and downloads and uploads meaningless test data at speed.cloudflare.com. It also asks the name server your PC already uses to look up five well-known sites (google.com, wikipedia.org, github.com, microsoft.com and cloudflare.com). Your records are not sent. As with any connection, Cloudflare sees your internet address, and [its own privacy policy](https://www.cloudflare.com/privacypolicy/) applies.
2. **An AI app,** only if you add Sundial to it yourself and **Let AI apps use Sundial** is on in Settings. In the Store version it is off until you turn it on. That app can then ask Sundial for the names of apps and websites with their times, how the PC ran, your alerts, limits, goals and focus sessions, and what was installed, updated or crashed. It doesn't get page titles, web addresses or the full location of programs. What it reads normally goes to the company behind that app, under that company's privacy policy. It can change limits and goals and start or end focus sessions only if you connected it with changes allowed. Turning the switch off stops all of it.
3. **The check for updates,** in the downloaded version only, and only when you press **Check for updates**. It asks github.com for the number of the latest version. GitHub sees your internet address and that the request came from Sundial. The Store version is updated by the Microsoft Store instead.

Nothing else is sent. Sundial doesn't sell your data or share it with anyone. If LibreHardwareMonitor is running, Sundial reads temperatures from it over a connection that stays inside this PC.

Microsoft runs the Store. It may collect data about installs and crashes, and show the developer reports about them, under Microsoft's own privacy statement.

## How long it is kept

- **The PC's load, temperatures and battery:** 90 days. In Settings you can choose 30 days, 90 days, 1 year or forever.
- **Everything else,** including app and website time: until you delete it.

## How to see, copy and delete it

- **See:** Sundial's pages show it, and **Show folder** in Settings opens the files.
- **Copy:** Settings can export app and website time as CSV files, or save a backup of the database, where you choose. Those copies are yours to look after. Sundial doesn't delete them.
- **Delete everything:** right-click the icon, open the **⋯** menu and choose **Quit Sundial**. Then delete the folder named above. There is no button for deleting a single day, app or website.
- **Uninstalling the Store version** deletes its folder. If you used the downloaded version before, its history was copied into the Store version and the old folder is still there: delete `%LOCALAPPDATA%\Sundial` too.
- **Uninstalling the downloaded version** keeps the folder. Delete it yourself if you don't want it.

## Other people on this PC

Sundial records whoever uses the Windows account it runs in. If you share the account, tell the others.

## Changes and questions

If Sundial starts to record or send something else, this policy will change first, with a new date. Questions: [github.com/AbdAlrahman-Sec/sundial/issues](https://github.com/AbdAlrahman-Sec/sundial/issues). That page is public, so don't post personal data there.
