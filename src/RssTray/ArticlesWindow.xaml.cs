using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static RssTray.Texts;

namespace RssTray;

public partial class ArticlesWindow : Window
{
    private readonly App app;
    private StoryRow[] rows = [];

    private sealed record StoryRow(Notification Notification, ThumbnailSource? Preview, string? Website, string Details)
    {
        public bool HasLink => Notification.Item.Link is not null;
    }

    internal ArticlesWindow(App app)
    {
        this.app = app;
        InitializeComponent();
    }

    internal void Refresh()
    {
        var unreadOnly = UnreadFilter.IsChecked == true;
        var query = SearchBox.Text.Trim();
        var history = app.VisibleHistory.ToArray();
        var options = app.State.Popups;
        FontFamily = options.ArticleFont;
        Resources["ArticleHeadlineSize"] = options.ArticleHeadlineSize;
        Resources["ArticleBodySize"] = options.ArticleBodySize;
        var unread = history.Count(item => item.Unread);
        UnreadFilter.Content = T("UnreadCount", unread);
        ReadAllButton.IsEnabled = unread > 0;
        ClearButton.IsEnabled = app.State.History.Count > 0;
        var result = history.Where(entry => (!unreadOnly || entry.Unread) &&
            (entry.Item.DisplayTitle.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             entry.DisplaySource.Contains(query, StringComparison.OrdinalIgnoreCase) ||
             entry.Source.Contains(query, StringComparison.OrdinalIgnoreCase))).Select(entry => new StoryRow(entry,
            app.State.Popups.ShowImages ? entry.Item.Preview : null, app.ArticleWebsite(entry),
            string.Join(" · ", entry.DisplaySource, entry.ReceivedAt.LocalDateTime.ToString("g", Texts.Current.Culture)))).ToArray();
        if (!rows.SequenceEqual(result))
        {
            var selection = StoryList.SelectedItems.Cast<StoryRow>().Select(row => row.Notification.Identity).ToHashSet();
            rows = result;
            StoryList.ItemsSource = rows;
            foreach (var row in rows.Where(row => selection.Contains(row.Notification.Identity)))
                StoryList.SelectedItems.Add(row);
        }
        Empty.Text = T(query.Length > 0 ? "NoSearchResults" : unreadOnly ? "NoUnread" : "NoNewItems");
        Empty.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void ShowAtRight()
    {
        WindowState = WindowState.Normal;
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = area.Height;
        Left = area.Right - Width;
        Top = area.Top;
        Show();
        Activate();
    }

    private void FilterChanged(object sender, RoutedEventArgs e) => Refresh();
    private void ReadAllClick(object sender, RoutedEventArgs e) => app.MarkAllRead();

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this, T("ClearHistoryPrompt"), T("ClearAll"),
                MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
            app.ClearHistory();
    }

    private void ToggleReadClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: StoryRow row })
            app.SetArticlesRead([row.Notification], row.Notification.Unread);
    }

    private void StoryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None)
            return;
        var source = e.OriginalSource as DependencyObject;
        if (ItemsControl.ContainerFromElement(StoryList, source) is not ListBoxItem { DataContext: StoryRow row })
            return;
        for (var element = source; element is Visual; element = VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase)
                return;
            if (element is ListBoxItem)
                break;
        }
        app.OpenArticle(row.Notification);
        e.Handled = true;
    }

    private void StoryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && e.OriginalSource is ListBoxItem && CanOpen)
        {
            OpenSelected(sender, e);
            e.Handled = true;
        }
    }

    private void SelectContextRow(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(StoryList, e.OriginalSource as DependencyObject) is ListBoxItem row &&
            !row.IsSelected)
        {
            StoryList.SelectedItem = row.DataContext;
            row.Focus();
        }
    }

    private void PrepareContextMenu(object sender, ContextMenuEventArgs e)
    {
        if (StoryList.SelectedItems.Count == 0)
        {
            e.Handled = true;
            return;
        }
        OpenMenu.IsEnabled = CanOpen;
        FilterSimilarMenu.IsEnabled = StoryList.SelectedItems.Count == 1;
        ReadMenu.Header = T(SelectionHasUnread ? "MarkArticleRead" : "MarkArticleUnread");
    }

    private bool CanOpen => StoryList.SelectedItems.Count == 1 && StoryList.SelectedItem is StoryRow { HasLink: true };
    private bool SelectionHasUnread => StoryList.SelectedItems.Cast<StoryRow>().Any(row => row.Notification.Unread);

    private void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (CanOpen && StoryList.SelectedItem is StoryRow row)
            app.OpenArticle(row.Notification);
    }

    private void SetSelectedRead(object sender, RoutedEventArgs e) =>
        app.SetArticlesRead(StoryList.SelectedItems.Cast<StoryRow>().Select(row => row.Notification), SelectionHasUnread);

    private void FilterSimilarClick(object sender, RoutedEventArgs e)
    {
        if (StoryList.SelectedItems.Count == 1 && StoryList.SelectedItem is StoryRow row)
            app.EditGlobalFilters(this, row.Notification.Item.PublisherName ?? row.Notification.Item.Title);
    }

    private void DeleteSelected(object sender, RoutedEventArgs e) =>
        app.DeleteArticles(StoryList.SelectedItems.Cast<StoryRow>().Select(row => row.Notification));
}
