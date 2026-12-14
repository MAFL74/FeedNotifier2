# Simple RSS Lite

Simple RSS Lite is a Windows tray app that shows a desktop notification when an RSS or Atom feed publishes a new item.

## Download

Download the [Windows x64 installer](https://github.com/MAFL74/SimpleRSSLite/releases/latest) from GitHub Releases. Setup installs for your Windows account, adds a Start menu shortcut, and includes the .NET runtime. If you already have a portable copy running, exit it from the tray before starting the installed app.

## Getting started

1. Open **Simple RSS Lite** and select **Add feed**.
2. Paste an RSS or Atom URL and pick how often to check it. The first check records existing items so only later arrivals trigger notifications.
3. Close the window to keep checking in the tray. Click its icon once to see the latest notification after one second, or click twice within that second to open **Latest news** immediately. Right-click for settings, manual checks, pause, and exit.

Use the arrows at the top of a notification to browse recent items. Click its text or thumbnail to read the article in your browser. **Latest news** opens on the right side of the screen and has an **Unread** filter. Click an article's envelope button to change its read status, or double-click the article to open it in your browser and mark it as read. Right-click for **Open**, **Mark as read** or **Mark as unread**, and **Delete**. Hold Shift and click to select a range, then use the context menu to change the read status or delete the selection. **Mark all as read** keeps the articles. **Clear all** clears saved articles and thumbnails while retaining your subscriptions, settings, and duplicate detection.

Per-feed filters match comma-separated words or phrases in the title, author, and summary. **Include keywords** requires at least one match. **Exclude keywords** suppresses a notification on any match.

Under **Settings**, choose the notification position, width, height, duration, sound, and **Always on top**. You can also set the article font, headline size, and body text size for the news list and notifications. **Test notification** previews the current choices before saving. English is the default. To switch to Norwegian, select **Settings → Language → Norsk** and save.

Notifications and **Latest news** show the publisher's icon beside its name when available. **Show article images** uses images supplied by the feed first, then tries the article's public preview metadata. For Google News links, the app can also look up a matching headline in the publisher's public news sitemap. New thumbnails are saved as JPEGs with a longest side of at most 320 pixels. While the screen saver is running or the session is locked, Simple RSS Lite keeps checking and buffers notifications. When you return, it cycles through the buffered articles using **Resume notifications timer (seconds)**, which defaults to five seconds per article.

**Theme** defaults to **Follow system**, which uses the current Windows app theme. You can also choose **Light** or **Dark**. Enter a hex value such as `#11665B` under **Accent color** or use **Reset** to restore the default. Appearance changes are applied and saved automatically.

Subscriptions, settings, and saved articles are kept in `%LOCALAPPDATA%\FeedNotifier2\state.json`. Set **Maximum saved articles** to change the default limit of 200. The uninstaller leaves the profile in place. Enable **Start with Windows** in Settings to launch in the system tray when you sign in.

## Build

Install the .NET 10 SDK and [Inno Setup 6](https://jrsoftware.org/inno-setup/downloads). Run from the repository root in PowerShell.

```powershell
dotnet run --project src/FeedNotifier2
./installer/Build-Installer.ps1 -Compiler 'C:/Program Files (x86)/Inno Setup 6/ISCC.exe'
```

The build puts Setup and its SHA-256 checksum in `artifacts/v<version>`.

© 2026 Mads Falch Larsen
