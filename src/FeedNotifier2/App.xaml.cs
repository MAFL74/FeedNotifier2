using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;
using static FeedNotifier2.Texts;

namespace FeedNotifier2;

public partial class App : Application
{
    private readonly FeedReader reader = new();
    private readonly CancellationTokenSource stopping = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private const int TrayClickMilliseconds = 1000;
    private readonly DispatcherTimer trayClickTimer = new(DispatcherPriority.Input)
    {
        Interval = TimeSpan.FromMilliseconds(TrayClickMilliseconds)
    };
    private long firstTrayClick;
    private readonly SemaphoreSlim requests = new(6);
    private readonly Appearance appearance;
    private readonly List<(Forms.ToolStripItem Item, string Key)> trayLabels = [];
    private StateStore store = null!;
    private MainWindow dashboard = null!;
    private Forms.NotifyIcon? tray;
    private Forms.ToolStripMenuItem? pauseMenu;
    private Forms.ToolStripItem? checkMenu;
    private System.Drawing.Icon? trayIcon;
    private string? trayIconName;
    private Mutex? instance;
    private EventWaitHandle? activation;
    private RegisteredWaitHandle? activationWait;
    private NotificationWindow? popup;
    private ArticlesWindow? articles;
    private bool sessionUnavailable;
    private bool sessionDisconnected;
    private bool away;
    private bool recapStarted;
    private bool watchingSession;
    private LocalizedMessage? saveError;
    internal AppState State { get; private set; } = new();
    internal bool Exiting { get; private set; }
    internal Forms.ContextMenuStrip? TrayMenu => tray?.ContextMenuStrip;
    internal ThumbnailCache Thumbnails { get; private set; } = null!;
    internal SiteIconCache SiteIcons { get; private set; } = null!;

    public App() => appearance = new Appearance(this);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("FEEDNOTIFIER2_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeedNotifier2"));
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())))[..24];
        var background = e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase);
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, "FeedNotifier2.Activate." + suffix);
        instance = new Mutex(false, "FeedNotifier2." + suffix, out var first);
        if (!first)
        {
            if (!background)
                activation.Set();
            Shutdown();
            return;
        }

        store = new StateStore(directory);
        try
        {
            State = store.Load();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            MessageBox.Show($"{T("LoadSettingsError", directory)}\n\n{ex.Message}", "Simple RSS Lite",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        Texts.Current.SetLanguage(State.Language);
        Thumbnails = new ThumbnailCache(Path.Combine(directory, "thumbnails"), stopping.Token);
        SiteIcons = new SiteIconCache(Path.Combine(directory, "site-icons"), stopping.Token);
        TrimHistory();
        appearance.Apply();
        dashboard = new MainWindow(this);
        MainWindow = dashboard;
        CreateTray();
        appearance.ApplyTray(TrayMenu);
        activationWait = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) =>
            Dispatcher.BeginInvoke(ShowDashboard), null, Timeout.Infinite, executeOnlyOnce: false);
        Refresh();
        SystemEvents.SessionSwitch += SessionChanged;
        watchingSession = true;
        if (!background)
            ShowDashboard();
        timer.Tick += (_, _) =>
        {
            RefreshPresence();
            if (State.Theme == AppearanceMode.FollowSystem)
                appearance.Apply();
            if (saveError is not null)
                Save();
            CheckFeeds();
        };
        timer.Start();
        RefreshPresence();
        CheckFeeds();
    }

    private void CreateTray()
    {
        var menu = new Forms.ContextMenuStrip();
        AddMenuItem(menu, "TrayAddFeed", () =>
        {
            ShowDashboard();
            dashboard.EditFeed(null);
        });
        AddMenuItem(menu, "TraySettings", ShowDashboard);
        AddMenuItem(menu, "LatestNotifications", ShowHistory);
        menu.Items.Add(new Forms.ToolStripSeparator());
        checkMenu = AddMenuItem(menu, "CheckNow", () => CheckFeeds(force: true));
        pauseMenu = new Forms.ToolStripMenuItem(T("Pause"), null, (_, _) => OnUi(TogglePause));
        menu.Items.Add(pauseMenu);
        menu.Items.Add(new Forms.ToolStripSeparator());
        AddMenuItem(menu, "Exit", () => Shutdown());
        tray = new Forms.NotifyIcon { Text = "Simple RSS Lite", ContextMenuStrip = menu, Visible = true };
        trayClickTimer.Tick += (_, _) =>
        {
            trayClickTimer.Stop();
            ShowLatest();
        };
        // MouseUp is delivered for both releases, even when Windows recognizes a double-click.
        tray.MouseUp += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                OnUi(HandleTrayClick);
        };
    }

    private void HandleTrayClick()
    {
        if (Exiting)
            return;
        var clickedAt = Environment.TickCount64;
        if (trayClickTimer.IsEnabled)
        {
            trayClickTimer.Stop();
            if (clickedAt - firstTrayClick <= TrayClickMilliseconds)
            {
                ShowHistory();
                return;
            }
            ShowLatest();
        }
        firstTrayClick = clickedAt;
        trayClickTimer.Start();
    }

    private void ShowLatest()
    {
        var visible = State.History.Where(item => !item.Dismissed).ToArray();
        if (visible.Length == 0)
            ShowEmptyNotice();
        else
            ShowPopup(visible, recap: false);
    }

    internal void SetTrayIcon(string iconName)
    {
        if (tray is null || trayIconName == iconName)
            return;
        using var stream = GetResourceStream(new Uri("/FeedNotifier2;component/" + iconName, UriKind.Relative))!.Stream;
        using var icon = new System.Drawing.Icon(stream, Forms.SystemInformation.SmallIconSize);
        var previous = trayIcon;
        trayIcon = (System.Drawing.Icon)icon.Clone();
        tray.Icon = trayIcon;
        trayIconName = iconName;
        previous?.Dispose();
    }

    private Forms.ToolStripItem AddMenuItem(Forms.ContextMenuStrip menu, string key, Action action)
    {
        var item = menu.Items.Add(T(key), null, (_, _) => OnUi(action));
        trayLabels.Add((item, key));
        return item;
    }

    private void OnUi(Action action) => Dispatcher.BeginInvoke(action);

    private void ShowDashboard()
    {
        if (Exiting)
            return;
        dashboard.Show();
        if (dashboard.WindowState == WindowState.Minimized)
            dashboard.WindowState = WindowState.Normal;
        dashboard.Activate();
    }

    internal void ShowHistory()
    {
        trayClickTimer.Stop();
        if (!State.History.Any(item => !item.Dismissed))
        {
            ShowEmptyNotice();
            return;
        }
        if (articles is null)
        {
            articles = new ArticlesWindow(this);
            articles.Closed += (_, _) => articles = null;
        }
        articles.Refresh();
        articles.ShowAtRight();
    }

    private void SessionChanged(object sender, SessionSwitchEventArgs e)
    {
        OnUi(() =>
        {
            switch (e.Reason)
            {
                case SessionSwitchReason.SessionLock: sessionUnavailable = true; break;
                case SessionSwitchReason.SessionUnlock: sessionUnavailable = false; break;
                case SessionSwitchReason.ConsoleDisconnect:
                case SessionSwitchReason.RemoteDisconnect: sessionDisconnected = true; break;
                case SessionSwitchReason.ConsoleConnect:
                case SessionSwitchReason.RemoteConnect: sessionDisconnected = false; break;
            }
            RefreshPresence();
        });
    }

    private void RefreshPresence()
    {
        if (Exiting)
            return;
        var isAway = sessionUnavailable || sessionDisconnected || ScreenSaver.IsRunning;
        if (isAway)
        {
            if (!away)
            {
                away = true;
                recapStarted = false;
                popup?.Close();
            }
            return;
        }
        away = false;
        if (State.Paused || recapStarted)
            return;
        var pending = State.History.Where(item => item.PendingRecap && item.Unread).ToArray();
        if (pending.Length == 0)
            return;
        recapStarted = true;
        ShowPopup(pending, recap: true);
        PlayNotificationSound();
    }

    internal void TogglePause()
    {
        State.Paused = !State.Paused;
        Save();
        if (State.Paused)
            popup?.Close();
        else
        {
            RefreshPresence();
            CheckFeeds();
        }
    }

    internal void CheckFeeds(bool force = false)
    {
        if (State.Paused || Exiting)
            return;

        var now = DateTimeOffset.UtcNow;
        foreach (var feed in State.Feeds.Where(feed => feed.Enabled && !feed.Checking &&
                     (force || feed.NextCheck <= now)).ToArray())
            _ = CheckAsync(feed);
    }

    private async Task CheckAsync(Subscription feed)
    {
        feed.Checking = true;
        Refresh();
        try
        {
            var url = FeedReader.WebUri(feed.Url) ?? throw new FeedFormatException("InvalidFeedUrl");
            FeedSnapshot? snapshot;
            await requests.WaitAsync(stopping.Token);
            try
            {
                if (State.Paused || !feed.Enabled || !State.Feeds.Contains(feed))
                    return;
                snapshot = await reader.ReadAsync(url, feed.PublisherMetadataLoaded ? feed.ETag : null,
                    feed.PublisherMetadataLoaded ? feed.LastModified : null, stopping.Token);
            }
            finally
            {
                requests.Release();
            }

            if (Exiting || State.Paused || !feed.Enabled || !State.Feeds.Contains(feed))
                return;
            if (snapshot is not null)
                ApplySnapshot(feed, snapshot);
            feed.Error = null;
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or
            OperationCanceledException or System.Xml.XmlException or FormatException or IOException)
        {
            if (Exiting || State.Paused || !feed.Enabled || !State.Feeds.Contains(feed))
                return;
            feed.Error = ex switch
            {
                OperationCanceledException => new("RequestTimedOut"),
                System.Xml.XmlException => new("InvalidXml"),
                System.Net.Http.HttpRequestException { StatusCode: { } code } => new("HttpError", (int)code),
                FeedFormatException invalidFeed => new(invalidFeed.Key),
                _ => new("FeedReadError", ex.Message)
            };
        }
        finally
        {
            feed.Checking = false;
            if (!Exiting && State.Feeds.Contains(feed))
            {
                if (!State.Paused && feed.Enabled)
                {
                    feed.CheckedAt = DateTimeOffset.UtcNow;
                    feed.NextCheck = feed.CheckedAt.Value.AddMinutes(feed.Minutes);
                    Save();
                }
                else
                    Refresh();
            }
        }
    }

    private void ApplySnapshot(Subscription feed, FeedSnapshot snapshot)
    {
        RefreshPresence();
        var known = feed.Seen.ToHashSet(StringComparer.Ordinal);
        feed.DiscoveredName = snapshot.Title;
        feed.Website = snapshot.Website;
        var now = DateTimeOffset.UtcNow;
        var recapping = popup?.IsRecap == true;
        var notifications = feed.Initialized
            ? snapshot.Items.Where(item => !known.Contains(item.Key) && Matches(feed, item))
                .OrderByDescending(item => item.Published)
                .Take(State.HistoryLimit)
                .Select(item => new Notification(feed.Id, feed.DisplayName, item, now,
                    Unread: true, PendingRecap: away || recapping, Website: feed.Website))
                .ToArray()
            : [];

        feed.Initialized = true;
        feed.PublisherMetadataLoaded = true;
        feed.ETag = snapshot.ETag;
        feed.LastModified = snapshot.LastModified;
        var currentKeys = snapshot.Items.Select(item => item.Key).ToArray();
        feed.Seen = currentKeys.Concat(feed.Seen).Distinct(StringComparer.Ordinal)
            .Take(Math.Max(2500, currentKeys.Length)).ToList();

        if (State.History.Any(entry => entry.FeedId == feed.Id))
        {
            var metadata = snapshot.Items.Where(item => item.ImageUrl is not null || item.PublisherUrl is not null)
                .ToDictionary(item => item.Key);
            for (var index = 0; index < State.History.Count; index++)
            {
                var entry = State.History[index];
                if (entry.FeedId != feed.Id || !metadata.TryGetValue(entry.Item.Key, out var enriched))
                    continue;
                var item = entry.Item with
                {
                    ImageUrl = entry.Item.ImageUrl ?? enriched.ImageUrl,
                    PublisherUrl = entry.Item.PublisherUrl ?? enriched.PublisherUrl,
                    PublisherName = entry.Item.PublisherName ?? enriched.PublisherName
                };
                if (item != entry.Item)
                    State.History[index] = entry with { Item = item };
            }
        }
        State.History.InsertRange(0, notifications);
        TrimHistory();
        if (notifications.Length > 0 && !away)
        {
            if (recapping)
                popup?.AppendRecap(notifications, State.History);
            else
            {
                ShowLatest();
                PlayNotificationSound();
            }
        }
    }

    private void PlayNotificationSound()
    {
        if (State.Popups.Sound)
            System.Media.SystemSounds.Asterisk.Play();
    }

    private void TrimHistory()
    {
        State.HistoryLimit = Math.Clamp(State.HistoryLimit, 1, 2000);
        if (State.History.Count > State.HistoryLimit)
            State.History.RemoveRange(State.HistoryLimit, State.History.Count - State.HistoryLimit);
        Thumbnails.Retain(State.Popups.ShowImages
            ? State.History.Select(item => item.Item.ImageUrl ?? item.Item.Link) : []);
    }

    internal void ClearHistory()
    {
        popup?.Close();
        State.History.Clear();
        TrimHistory();
        Save();
        ShowEmptyIfListOpen();
    }

    internal void MarkAllRead()
    {
        for (var index = 0; index < State.History.Count; index++)
        {
            var item = State.History[index];
            if (item.Unread || item.PendingRecap)
                State.History[index] = item with { Unread = false, PendingRecap = false };
        }
        if (popup?.IsRecap == true)
            popup.Close();
        Save();
    }

    internal string? ArticleWebsite(Notification item)
    {
        var feed = State.Feeds.Find(source => source.Id == item.FeedId);
        return item.Item.PublisherUrl ?? item.Website ?? feed?.Website ?? item.Item.Link ?? feed?.Url;
    }

    internal void OpenArticle(Notification notification)
    {
        if (FeedNotifier2.MainWindow.OpenLink(notification.Item.Link))
            SetArticlesRead([notification], read: true);
    }

    internal void DeleteArticles(IEnumerable<Notification> notifications)
    {
        var selected = notifications.Select(item => item.Identity).ToHashSet();
        if (State.History.RemoveAll(item => selected.Contains(item.Identity)) == 0)
            return;
        popup?.Close();
        TrimHistory();
        Save();
        ShowEmptyIfListOpen();
    }

    private void ShowEmptyIfListOpen()
    {
        if (articles is not null && !State.History.Any(item => !item.Dismissed))
            ShowEmptyNotice();
    }

    internal void SetArticlesRead(IEnumerable<Notification> notifications, bool read)
    {
        var selected = notifications.Select(item => item.Identity).ToHashSet();
        var changed = false;
        for (var index = 0; index < State.History.Count; index++)
        {
            var entry = State.History[index];
            if (!selected.Contains(entry.Identity))
                continue;
            var updated = entry with { Unread = !read, PendingRecap = !read && entry.PendingRecap };
            if (updated == entry)
                continue;
            State.History[index] = updated;
            changed = true;
        }
        if (changed)
            Save();
    }

    private void FinishRecapArticle(Notification notification)
    {
        var index = State.History.FindIndex(item => item.Identity == notification.Identity && item.PendingRecap);
        if (index < 0)
            return;
        State.History[index] = State.History[index] with { PendingRecap = false };
        Save();
    }

    private static bool Matches(Subscription feed, FeedItem item)
    {
        var searchable = string.Join(" ", item.Title, item.Author, item.Summary);
        bool HasMatch(string terms) => terms.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(term => searchable.Contains(term, StringComparison.OrdinalIgnoreCase));
        return (string.IsNullOrWhiteSpace(feed.Include) || HasMatch(feed.Include)) && !HasMatch(feed.Exclude);
    }

    private void ShowPopup(IReadOnlyList<Notification> notifications, bool recap)
    {
        var window = GetPopup();
        window.Update(notifications, recap);
        if (!window.IsVisible)
            window.Show();
    }

    private void ShowEmptyNotice()
    {
        articles?.Close();
        var window = GetPopup();
        window.ShowEmptyNotice();
        if (!window.IsVisible)
            window.Show();
    }

    private NotificationWindow GetPopup()
    {
        if (popup is not null)
            return popup;

        var window = new NotificationWindow(State.Popups)
        {
            ArticleOpened = OpenArticle,
            RecapPresented = FinishRecapArticle
        };
        window.Closed += (_, _) => popup = null;
        return popup = window;
    }

    internal void ApplySettings(SettingsSelection selection)
    {
        State.Popups = selection.Popups;
        var previousCount = State.History.Count;
        State.HistoryLimit = selection.HistoryLimit;
        TrimHistory();
        if (State.History.Count != previousCount)
            popup?.Close();
        State.Language = selection.Language;
        Texts.Current.SetLanguage(selection.Language);
        foreach (var (item, key) in trayLabels)
            item.Text = T(key);
        popup?.ApplyOptions(selection.Popups);
        Save();
    }

    internal void ApplyAppearance(AppearanceMode theme, string? accentColor)
    {
        if (State.Theme == theme && State.AccentColor == accentColor)
            return;
        State.Theme = theme;
        State.AccentColor = accentColor;
        appearance.Apply();
        Save();
    }

    internal void Save()
    {
        try
        {
            store.Save(State);
            saveError = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            saveError = new("SaveSettingsError", ex.Message);
        }
        Refresh();
    }

    private void Refresh()
    {
        if (tray is not null)
            tray.Text = State.Paused ? T("TrayPaused") : "Simple RSS Lite";
        if (pauseMenu is not null)
            pauseMenu.Text = T(State.Paused ? "Resume" : "Pause");
        if (checkMenu is not null)
            checkMenu.Enabled = !State.Paused && State.Feeds.Any(feed => feed.Enabled);
        dashboard.Refresh(saveError?.ToString());
        articles?.Refresh();
    }

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "FeedNotifier2";
    internal static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
    }

    internal static void SetWindowsStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            var command = $"\"{Environment.ProcessPath}\" --background";
            if (key.GetValue(RunValue) as string != command)
                key.SetValue(RunValue, command);
        }
        else
            key.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Exiting = true;
        timer.Stop();
        trayClickTimer.Stop();
        stopping.Cancel();
        if (watchingSession)
            SystemEvents.SessionSwitch -= SessionChanged;
        activationWait?.Unregister(null);
        popup?.Close();
        if (tray is not null)
        {
            tray.Visible = false;
            tray.ContextMenuStrip?.Dispose();
            tray.Dispose();
        }
        trayIcon?.Dispose();
        reader.Dispose();
        Thumbnails?.Dispose();
        SiteIcons?.Dispose();
        activation?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
