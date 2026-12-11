using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using static FeedNotifier2.Texts;

namespace FeedNotifier2;

public partial class MainWindow : Window
{
    private readonly App app;
    private bool historyVisible;
    private string? saveError;
    private Subscription? SelectedFeed => FeedList.SelectedItem as Subscription;
    private Notification? SelectedNotification => (HistoryList.SelectedItem as HistoryRow)?.Notification;

    private sealed record HistoryRow(Notification Notification)
    {
        public FeedItem Item => Notification.Item;
        public string Source => Notification.Source;
        public string LocalTime => Notification.ReceivedAt.LocalDateTime.ToString("g", Texts.Current.Culture);
    }

    internal MainWindow(App app)
    {
        this.app = app;
        InitializeComponent();
        SelectHistory(false);
    }

    internal void Refresh(string? error)
    {
        saveError = error;
        var active = app.State.Feeds.Count(feed => feed.Enabled);
        Overview.Text = app.State.Paused ? T("UpdatesPaused")
            : active == 1 ? T("ActiveFeed") : T("ActiveFeeds", active);
        PauseButton.Content = T(app.State.Paused ? "Resume" : "Pause");
        CheckButton.IsEnabled = !app.State.Paused && active > 0;
        EmptyFeeds.Visibility = app.State.Feeds.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyHistory.Visibility = app.State.History.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        var selectedFeed = SelectedFeed?.Id;
        FeedList.ItemsSource = app.State.Feeds.ToArray();
        FeedList.SelectedItem = app.State.Feeds.FirstOrDefault(feed => feed.Id == selectedFeed);
        var selectedNotification = SelectedNotification;
        if (historyVisible)
        {
            var rows = app.State.History.Select(notification => new HistoryRow(notification)).ToArray();
            HistoryList.ItemsSource = rows;
            HistoryList.SelectedItem = rows.FirstOrDefault(row => row.Notification == selectedNotification);
        }
        UpdateSelection();
    }

    internal void ShowHistory() => SelectHistory(true);

    private void SelectHistory(bool show)
    {
        historyVisible = show;
        var standard = (Style)FindResource(typeof(Button));
        var selected = (Style)FindResource("PrimaryButton");
        FeedsTab.Style = show ? standard : selected;
        HistoryTab.Style = show ? selected : standard;
        FeedView.Visibility = FeedActions.Visibility = SelectedFeedActions.Visibility =
            show ? Visibility.Collapsed : Visibility.Visible;
        HistoryView.Visibility = OpenButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Refresh(saveError);
    }

    private void UpdateSelection()
    {
        var feed = SelectedFeed;
        EditButton.IsEnabled = RemoveButton.IsEnabled = ToggleButton.IsEnabled = feed is not null;
        ToggleButton.Content = T(feed is { Enabled: false } ? "Enable" : "Disable");
        OpenButton.IsEnabled = SelectedNotification?.Item.Link is not null;
        Detail.Text = saveError ?? (historyVisible ? SelectedNotification?.Item.Summary : feed?.Error?.ToString() ??
            (feed?.CheckedAt is { } time ? T("LastChecked", time.LocalDateTime) : null))
            ?? (historyVisible ? "" : T("CloseToTray"));
        Detail.ToolTip = Detail.Text;
    }

    internal void EditFeed(Subscription? original)
    {
        var dialog = new FeedDialog(original, app.State.Feeds) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result is not { } feed)
            return;
        if (original is null)
            app.State.Feeds.Add(feed);
        else
            app.State.Feeds[app.State.Feeds.IndexOf(original)] = feed;
        SelectHistory(false);
        app.Save();
        FeedList.SelectedItem = feed;
        app.CheckFeeds();
    }

    private void ToggleClick(object sender, RoutedEventArgs e)
    {
        if (SelectedFeed is not { } feed)
            return;
        feed.Enabled = !feed.Enabled;
        feed.NextCheck = default;
        app.Save();
        app.CheckFeeds();
    }

    private void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (SelectedFeed is not { } feed || MessageBox.Show(this, T("RemovePrompt", feed.DisplayName),
                Title, MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        app.State.Feeds.Remove(feed);
        app.Save();
    }

    private void SettingsClick(object sender, RoutedEventArgs e)
    {
        var dialog = new SettingsDialog(app.State.Language, app.State.Popups) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Result is { } selection)
            app.ApplySettings(selection);
    }

    internal static void OpenLink(string? link)
    {
        if (FeedReader.WebUri(link) is not { } url)
            return;
        try
        {
            Process.Start(new ProcessStartInfo(url.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            MessageBox.Show(ex.Message, T("BrowserError"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (app.Exiting)
            return;
        e.Cancel = true;
        Hide();
    }

    private void FeedsClick(object sender, RoutedEventArgs e) => SelectHistory(false);
    private void HistoryClick(object sender, RoutedEventArgs e) => ShowHistory();
    private void CheckClick(object sender, RoutedEventArgs e) => app.CheckFeeds(force: true);
    private void AddClick(object sender, RoutedEventArgs e) => EditFeed(null);
    private void EditClick(object sender, RoutedEventArgs e) => EditFeed(SelectedFeed);
    private void PauseClick(object sender, RoutedEventArgs e) => app.TogglePause();
    private void OpenClick(object sender, RoutedEventArgs e) => OpenLink(SelectedNotification?.Item.Link);
    private void FeedSelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void HistorySelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    private void FeedDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (SelectedFeed is { } feed && ItemsControl.ContainerFromElement(FeedList, e.OriginalSource as DependencyObject) is not null)
            EditFeed(feed);
    }

    private void HistoryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(HistoryList, e.OriginalSource as DependencyObject) is not null)
            OpenLink(SelectedNotification?.Item.Link);
    }
}
