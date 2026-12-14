using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using static FeedNotifier2.Texts;

namespace FeedNotifier2;

public partial class NotificationWindow : Window
{
    private PopupOptions options;
    private readonly DispatcherTimer timeout = new();
    private IReadOnlyList<Notification> notifications = Array.Empty<Notification>();
    private int index;
    private bool emptyNotice;
    internal bool IsRecap { get; private set; }
    internal Action<Notification>? ArticleOpened { get; init; }
    internal Action<Notification>? RecapPresented { get; init; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    internal NotificationWindow(PopupOptions options)
    {
        this.options = options;
        InitializeComponent();
        ApplyOptions(options);
        timeout.Tick += (_, _) =>
        {
            if (IsMouseOver)
                return;
            if (IsRecap && index + 1 < notifications.Count)
                Move(1);
            else
                Close();
        };
        SizeChanged += (_, _) => Position();
        Closed += (_, _) => timeout.Stop();
        SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(this).Handle;
            const int extendedStyle = -20;
            const int noActivate = 0x08000000;
            SetWindowLong(handle, extendedStyle, GetWindowLong(handle, extendedStyle) | noActivate);
            Position();
        };
    }

    internal void ApplyOptions(PopupOptions settings)
    {
        options = settings;
        Article.FontFamily = options.ArticleFont;
        Headline.FontSize = options.ArticleHeadlineSize;
        Metadata.FontSize = Summary.FontSize = options.ArticleBodySize;
        Topmost = options.AlwaysOnTop;
        SizePopup();
        SetDuration();
        if (IsVisible)
        {
            Position();
            Display();
        }
    }

    private void SizePopup()
    {
        var width = emptyNotice ? 270 : Math.Clamp(options.Width, 310, 620);
        var height = emptyNotice ? 92 : Math.Clamp(options.Height, 160, 480);
        Width = Math.Min(width, SystemParameters.WorkArea.Width - 28);
        Height = Math.Min(height, SystemParameters.WorkArea.Height - 28);
    }

    internal void ShowEmptyNotice()
    {
        emptyNotice = true;
        IsRecap = false;
        notifications = [];
        SizePopup();
        Display();
        timeout.Stop();
        SetDuration();
        timeout.Start();
    }

    private void SetDuration() =>
        timeout.Interval = TimeSpan.FromSeconds(Math.Clamp(IsRecap ? options.ResumeSeconds : options.Seconds, 2, 120));

    internal void Update(IReadOnlyList<Notification> items, bool recap = false)
    {
        if (emptyNotice)
        {
            emptyNotice = false;
            SizePopup();
        }
        IsRecap = recap;
        notifications = items.ToArray();
        index = 0;
        Display();
        timeout.Stop();
        SetDuration();
        timeout.Start();
        if (IsRecap)
            RecapPresented?.Invoke(notifications[index]);
    }

    internal void AppendRecap(IReadOnlyList<Notification> items, IReadOnlyList<Notification> history)
    {
        var current = notifications[index];
        var retained = history.Select(item => (item.FeedId, item.Item.Key)).ToHashSet();
        var updated = notifications.Concat(items).Where(item => retained.Contains((item.FeedId, item.Item.Key))).ToArray();
        notifications = updated;
        index = Array.IndexOf(updated, current);
        if (index < 0)
        {
            index = 0;
            Move(0);
            return;
        }
        Newer.IsEnabled = index > 0;
        Older.IsEnabled = index + 1 < notifications.Count;
        Count.Text = $"{index + 1} / {notifications.Count}";
    }

    private void Position()
    {
        var area = SystemParameters.WorkArea;
        const int inset = 14;
        Left = (options.Corner is 1 or 3 ? area.Left + inset : area.Right - Width - inset);
        Top = (options.Corner is 2 or 3 ? area.Top + inset : area.Bottom - Height - inset);
    }

    private void Display()
    {
        Navigation.Visibility = ArticleScroll.Visibility = emptyNotice ? Visibility.Collapsed : Visibility.Visible;
        EmptyMessage.Visibility = emptyNotice ? Visibility.Visible : Visibility.Collapsed;
        RecapLabel.Visibility = IsRecap ? Visibility.Visible : Visibility.Collapsed;
        if (emptyNotice)
        {
            SourceName.Text = T("LatestNews");
            SourceIcon.Website = null;
            Thumbnail.Preview = null;
            return;
        }
        var notification = notifications[index];
        var item = notification.Item;
        ArticleScroll.ScrollToHome();
        SourceName.Text = notification.DisplaySource;
        SourceIcon.Website = (Application.Current as App)?.ArticleWebsite(notification);
        Headline.Text = item.DisplayTitle;
        Metadata.Text = string.Join(" · ", new[] { item.Author, Age(item.Published ?? notification.ReceivedAt) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        Summary.Text = item.Summary;
        Summary.Visibility = item.Summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Newer.IsEnabled = index > 0;
        Older.IsEnabled = index + 1 < notifications.Count;
        Thumbnail.Width = Width >= 420 ? 116 : 88;
        Thumbnail.Preview = options.ShowImages ? item.Preview : null;
        Article.IsEnabled = item.Link is not null;
        Article.Cursor = item.Link is null ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(Article, item.DisplayTitle);
        Count.Text = $"{index + 1} / {notifications.Count}";
    }


    private static string Age(DateTimeOffset published)
    {
        var age = DateTimeOffset.UtcNow - published;
        if (age.TotalMinutes < 1)
            return T("Now");
        if (age.TotalHours < 1)
            return T("MinutesAgo", (int)age.TotalMinutes);
        if (age.TotalDays < 1)
            return T("HoursAgo", (int)age.TotalHours);
        var days = (int)age.TotalDays;
        return days == 1 ? T("OneDayAgo") : T("DaysAgo", days);
    }

    private void Move(int change)
    {
        index = Math.Clamp(index + change, 0, notifications.Count - 1);
        Display();
        if (IsRecap)
            RecapPresented?.Invoke(notifications[index]);
        if (timeout.IsEnabled)
        {
            timeout.Stop();
            timeout.Start();
        }
    }

    private void NewerClick(object sender, RoutedEventArgs e) => Move(-1);
    private void OlderClick(object sender, RoutedEventArgs e) => Move(1);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void ArticleClick(object sender, RoutedEventArgs e) =>
        ArticleOpened?.Invoke(notifications[index]);
}
