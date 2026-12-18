# RSS Tray

RSS Tray is a Windows tray app that shows a desktop notification when an RSS or Atom feed publishes a new item.

## Download

Download the [Windows x64 installer](https://github.com/MAFL74/RSSTray/releases/latest) from GitHub Releases. Setup installs for your Windows account, adds a Start menu shortcut, and includes the .NET runtime. If you already have a portable copy running, exit it from the tray before starting the installed app.

## Getting started

1. Open **RSS Tray** and select **Add feed**.
2. Paste an RSS or Atom URL and pick how often to check it. The first check records existing items so only later arrivals trigger notifications.
3. Close the window to keep checking in the tray. Click its icon once to see the latest notification after one second, or click twice within that second to open **Latest news** immediately. Right-click for settings, manual checks, pause, and exit.

Use the arrows at the top of a notification to browse recent items. Click its text or thumbnail to read the article in your browser. **Latest news** opens on the right side of the screen and has an **Unread** filter. Click an article's envelope button to change its read status, or double-click the article to open it in your browser and mark it as read. Right-click for **Open**, **Mark as read** or **Mark as unread**, and **Delete**. Hold Shift and click to select a range, then use the context menu to change the read status or delete the selection. **Mark all as read** keeps the articles. **Clear all** clears saved articles and thumbnails while retaining your subscriptions, settings, and duplicate detection.

**Global filters** apply across feeds, including saved articles. Edit a feed to opt out, set its own keywords, or mute its automatic pop-ups and sounds while keeping its articles in **Latest news**. Right-click an article and choose **Filter out similar articles** to review a suggested exclusion before saving. Search **Latest news** by title or source, with **Unread** enabled or disabled. The **OPML** menu imports and exports feed subscriptions.

Open **Settings** directly from the tray menu. Settings are grouped into General, Notifications, Dimensions, and Fonts. Choose **Minimal** for headlines, **Limited** for headlines and descriptions, **Standard** for the regular layout with images, or **Extended** for the full description within the available screen space. Notification, image and text-area dimensions can be configured independently. Set image or text dimensions to zero for automatic sizing. Hover over a notification to expand long text and pause its timer. Optional font magnification increases the headline and body sizes by up to 100% while hovering. **Always on top** is on by default. English is the default. To switch to Norwegian, select **Settings → General → Language → Norsk** and save.

Under **Dimensions → Adjust layout**, drag the header vertically or use the corner handles to resize the popup, image and text area. The text area follows the selected left or right screen edge. With images enabled in Standard or Extended mode, stories without a thumbnail use the full width. The next illustrated story uses your saved text width again. Press Enter in a dimension field to preview changes without closing Settings. The editor keeps the base height fixed while you work. Use **Test notification** to check normal hover and display behavior, then **Save** to keep your layout.

Notifications and **Latest news** show the publisher's icon beside its name when available. **Show article images** uses images supplied by the feed first, then tries the article's public preview metadata. For Google News links, the app can also look up a matching headline in the publisher's public news sitemap. New thumbnails are saved as JPEGs with a longest side of at most 320 pixels. While the screen saver is running or the session is locked, RSS Tray keeps checking and buffers notifications. When you return, it cycles through the buffered articles using **Resume notifications timer (seconds)**, which defaults to five seconds per article.

**Theme** defaults to **Follow system**, which uses the current Windows app theme. You can also choose **Light** or **Dark**. Enter a hex value such as `#11665B` under **Accent color** or use **Reset** to restore the default. Appearance changes are applied and saved automatically.

Subscriptions, settings, and saved articles are kept in `%LOCALAPPDATA%\RssTray\state.json`. On first launch after upgrading, RSS Tray imports the previous profile if the new profile file is missing and leaves the original file in place. Set **Maximum saved articles** to change the default limit of 200. The uninstaller leaves the profile in place. Enable **Start with Windows** in Settings to launch in the system tray when you sign in.

## Build

Install the .NET 10 SDK and [Inno Setup 6](https://jrsoftware.org/inno-setup/downloads). Run from the repository root in PowerShell.

```powershell
dotnet run --project src/RssTray
./installer/Build-Installer.ps1 -Compiler 'C:/Program Files (x86)/Inno Setup 6/ISCC.exe'
```

The build puts Setup and its SHA-256 checksum in `artifacts/v<version>`.

© 2026 Mads Falch Larsen
