# Feed Notifier 2

Feed Notifier 2 is a Windows tray app that shows a desktop notification when an RSS or Atom feed publishes a new item. Its workflow is inspired by [Michael Fogleman's Feed Notifier](https://github.com/fogleman/FeedNotifier).

## Download

Download the [Windows x64 installer](https://github.com/MAFL74/FeedNotifier2/releases/latest) from GitHub Releases. Setup installs for your Windows account, adds a Start menu shortcut, and includes the .NET runtime. If you already have a portable copy running, exit it from the tray before starting the installed app.

## Getting started

1. Open **Feed Notifier 2** and select **Add feed**.
2. Paste an RSS or Atom URL and pick how often to check it. The first check records existing items so only later arrivals trigger notifications.
3. Close the window to keep checking in the tray. Click the tray icon to see the latest notification, or right-click for settings, manual checks, pause, and exit.

Use the arrows in a notification to browse recent items and select **Open** to read one in your browser. Per-feed filters match comma-separated words or phrases in the title, author, and summary. **Include keywords** requires at least one match. **Exclude keywords** suppresses a notification on any match.

Under **Settings**, choose the notification position, width, duration, sound, and **Always on top**. **Test notification** previews the current choices before saving. English is the default. To switch to Norwegian, select **Settings → Language → Norsk** and save.

Subscriptions, settings, and the latest 200 notifications are kept in `%LOCALAPPDATA%\FeedNotifier2\state.json`. The uninstaller leaves that file in place. Enable **Start in the system tray when I sign in** under Settings for background startup.

## Build

Install the .NET 10 SDK and [Inno Setup 6](https://jrsoftware.org/inno-setup/downloads). Run from the repository root in PowerShell.

```powershell
dotnet run --project src/FeedNotifier2
./installer/Build-Installer.ps1 -Compiler 'C:/Program Files (x86)/Inno Setup 6/ISCC.exe'
```

The build puts Setup and its SHA-256 checksum in `artifacts/v<version>`.
