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
            if (!IsMouseOver)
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
        Topmost = options.AlwaysOnTop;
        Width = Math.Min(Math.Clamp(options.Width, 310, 620), SystemParameters.WorkArea.Width - 28);
        timeout.Interval = TimeSpan.FromSeconds(Math.Clamp(options.Seconds, 2, 120));
        if (IsVisible)
        {
            Position();
            Display();
        }
    }

    internal void Update(IReadOnlyList<Notification> items, bool keepOpen)
    {
        notifications = items.ToArray();
        index = 0;
        Display();
        timeout.Stop();
        if (!keepOpen)
            timeout.Start();
    }

    private void Position()
    {
        var area = SystemParameters.WorkArea;
        const int inset = 14;
        Left = (options.Corner is 1 or 3 ? area.Left + inset : area.Right - Width - inset);
        Top = (options.Corner is 2 or 3 ? area.Top + inset : area.Bottom - ActualHeight - inset);
    }

    private void Display()
    {
        var notification = notifications[index];
        var item = notification.Item;
        SourceName.Text = notification.Source;
        Headline.Text = item.DisplayTitle;
        Metadata.Text = string.Join(" · ", new[] { item.Author, Age(item.Published ?? notification.ReceivedAt) }
            .Where(value => !string.IsNullOrWhiteSpace(value)));
        Summary.Text = item.Summary;
        Summary.Visibility = item.Summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Newer.IsEnabled = index > 0;
        Older.IsEnabled = index + 1 < notifications.Count;
        OpenArticle.IsEnabled = item.Link is not null;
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
        if (timeout.IsEnabled)
        {
            timeout.Stop();
            timeout.Start();
        }
    }

    private void NewerClick(object sender, RoutedEventArgs e) => Move(-1);
    private void OlderClick(object sender, RoutedEventArgs e) => Move(1);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void OpenClick(object sender, RoutedEventArgs e) =>
        MainWindow.OpenLink(notifications[index].Item.Link);
}
