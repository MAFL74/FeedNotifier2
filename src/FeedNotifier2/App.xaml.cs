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
    private LocalizedMessage? saveError;
    internal AppState State { get; private set; } = new();
    internal bool Exiting { get; private set; }
    internal Forms.ContextMenuStrip? TrayMenu => tray?.ContextMenuStrip;

    public App() => appearance = new Appearance(this);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("FEEDNOTIFIER2_DATA_DIR")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FeedNotifier2"));
        var suffix = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(directory.ToUpperInvariant())))[..24];
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, "FeedNotifier2.Activate." + suffix);
        instance = new Mutex(false, "FeedNotifier2." + suffix, out var first);
        if (!first)
        {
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
            MessageBox.Show($"{T("LoadSettingsError", directory)}\n\n{ex.Message}", "Feed Notifier 2",
                MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }

        Texts.Current.SetLanguage(State.Language);
        appearance.Apply();
        dashboard = new MainWindow(this);
        MainWindow = dashboard;
        CreateTray();
        appearance.ApplyTray(TrayMenu);
        activationWait = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) =>
            Dispatcher.BeginInvoke(ShowDashboard), null, Timeout.Infinite, executeOnlyOnce: false);
        Refresh();
        if (!e.Args.Contains("--background", StringComparer.OrdinalIgnoreCase))
            ShowDashboard();
        timer.Tick += (_, _) =>
        {
            if (State.Theme == AppearanceMode.FollowSystem)
                appearance.Apply();
            if (saveError is not null)
                Save();
            CheckFeeds();
        };
        timer.Start();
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
        tray = new Forms.NotifyIcon { Text = "Feed Notifier 2", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
                OnUi(ShowHistory);
        };
    }

    internal void SetTrayIcon(string iconName)
    {
        if (tray is null || trayIconName == iconName)
            return;
        using var stream = GetResourceStream(new Uri(iconName, UriKind.Relative))!.Stream;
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
        if (State.History.Count == 0)
        {
            ShowDashboard();
            dashboard.ShowHistory();
            return;
        }

        ShowPopup(State.History, keepOpen: true);
    }

    internal void TogglePause()
    {
        State.Paused = !State.Paused;
        Save();
        if (State.Paused)
            popup?.Close();
        else
            CheckFeeds();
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
                snapshot = await reader.ReadAsync(url, feed.ETag, feed.LastModified, stopping.Token);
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
        var known = feed.Seen.ToHashSet(StringComparer.Ordinal);
        feed.DiscoveredName = snapshot.Title;
        var now = DateTimeOffset.UtcNow;
        var notifications = feed.Initialized
            ? snapshot.Items.Where(item => !known.Contains(item.Key) && Matches(feed, item))
                .OrderByDescending(item => item.Published)
                .Take(200)
                .Select(item => new Notification(feed.Id, feed.DisplayName, item, now))
                .ToArray()
            : [];

        feed.Initialized = true;
        feed.ETag = snapshot.ETag;
        feed.LastModified = snapshot.LastModified;
        var currentKeys = snapshot.Items.Select(item => item.Key).ToArray();
        feed.Seen = currentKeys.Concat(feed.Seen).Distinct(StringComparer.Ordinal)
            .Take(Math.Max(2500, currentKeys.Length)).ToList();

        if (notifications.Length == 0)
            return;
        State.History.InsertRange(0, notifications);
        if (State.History.Count > 200)
            State.History.RemoveRange(200, State.History.Count - 200);
        ShowPopup(State.History, keepOpen: false);
        if (State.Popups.Sound)
            System.Media.SystemSounds.Asterisk.Play();
    }

    private static bool Matches(Subscription feed, FeedItem item)
    {
        var searchable = string.Join(" ", item.Title, item.Author, item.Summary);
        bool HasMatch(string terms) => terms.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(term => searchable.Contains(term, StringComparison.OrdinalIgnoreCase));
        return (string.IsNullOrWhiteSpace(feed.Include) || HasMatch(feed.Include)) && !HasMatch(feed.Exclude);
    }

    private void ShowPopup(IReadOnlyList<Notification> notifications, bool keepOpen)
    {
        if (popup is { IsVisible: true })
        {
            popup.Update(notifications, keepOpen);
            return;
        }

        popup = new NotificationWindow(State.Popups);
        popup.Closed += (_, _) => popup = null;
        popup.Update(notifications, keepOpen);
        popup.Show();
    }

    internal void ApplySettings(SettingsSelection selection)
    {
        State.Popups = selection.Popups;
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
            tray.Text = State.Paused ? T("TrayPaused") : "Feed Notifier 2";
        if (pauseMenu is not null)
            pauseMenu.Text = T(State.Paused ? "Resume" : "Pause");
        if (checkMenu is not null)
            checkMenu.Enabled = !State.Paused && State.Feeds.Any(feed => feed.Enabled);
        dashboard.Refresh(saveError?.ToString());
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
            key.SetValue(RunValue, $"\"{Environment.ProcessPath}\" --background");
        else
            key.DeleteValue(RunValue, throwOnMissingValue: false);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Exiting = true;
        timer.Stop();
        stopping.Cancel();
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
        activation?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
