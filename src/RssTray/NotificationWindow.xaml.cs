using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using static RssTray.Texts;

namespace RssTray;

public partial class NotificationWindow : Window
{
    private PopupOptions options;
    private readonly DispatcherTimer timeout = new();
    private readonly DispatcherTimer hoverCheck = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private const int HoverExitDelay = 150;
    private long? outsideSince;
    private IReadOnlyList<Notification> notifications = Array.Empty<Notification>();
    private int index;
    private bool emptyNotice;
    private bool pointerOver;
    private bool LeftCorner => options.Corner is 1 or 3;
    private bool TopCorner => options.Corner is 2 or 3;
    private bool IsExpanded => !EditingLayout && (pointerOver || options.Mode == PopupMode.Extended);
    private bool ShowsArticleImage => options.ShowImages && options.Mode is not (PopupMode.Minimal or PopupMode.Limited);
    private readonly ImageSource? sampleImage;
    private CancellationTokenSource? pendingImage;
    private Notification? presented;
    private Action? onPresented;
    private (IReadOnlyList<Notification> Items, Action OnPresented)? deferredArrival;
    internal bool IsRecap { get; private set; }
    internal Action<Notification>? ArticleOpened { get; init; }
    internal Action<Notification>? RecapPresented { get; init; }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);

    [StructLayout(LayoutKind.Sequential)]
    private struct ScreenPoint { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowBounds { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr window, out WindowBounds bounds);

    internal NotificationWindow(PopupOptions options, ImageSource? sampleImage = null)
    {
        this.options = options;
        InitializeComponent();
        this.sampleImage = sampleImage;
        ApplyOptions(options);
        timeout.Tick += (_, _) =>
        {
            if (pointerOver)
            {
                timeout.Stop();
                return;
            }
            if (IsRecap && index + 1 < notifications.Count)
                Move(1);
            else
                Close();
        };
        MouseEnter += (_, _) =>
        {
            if (EditingLayout || pointerOver)
                return;
            pointerOver = true;
            timeout.Stop();
            hoverCheck.Start();
            ApplyTypography();
            ResizeArticle();
            FitReadingHeight();
        };
        hoverCheck.Tick += (_, _) => CheckHover();
        // ScrollChanged corrects overflow after layout. The old viewport may still belong to the previous story.
        ArticleScroll.ScrollChanged += (_, _) => ExpandForReading();
        SizeChanged += (_, _) => Position();
        Closed += (_, _) =>
        {
            timeout.Stop();
            hoverCheck.Stop();
            CancelPresentation();
        };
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
        var previouslyShowedImages = ShowsArticleImage;
        options = settings;
        Article.FontFamily = options.ArticleFont;
        ApplyTypography();
        ArticleScroll.VerticalScrollBarVisibility = options.ShowScrollBar ? ScrollBarVisibility.Auto : ScrollBarVisibility.Hidden;
        ArticleText.Margin = new Thickness(0, 0, options.ShowScrollBar ? 12 : 0, 0);
        Topmost = options.AlwaysOnTop;
        Opacity = Math.Clamp(options.OpacityPercent, 20, 100) / 100.0;
        SizePopup();
        ApplyContentVisibility();
        UpdateImageVisibility();
        ResizeArticle();
        SetDuration();
        if (presented is not null)
        {
            FitReadingHeight();
            if (!previouslyShowedImages && ShowsArticleImage && Thumbnail.Source is null && pendingImage is null)
                PresentArticle();
        }
    }

    private void SizePopup()
    {
        var width = emptyNotice ? 270 : Math.Clamp(options.Width, 310, 620);
        var height = emptyNotice ? 92 : Math.Clamp(options.Height, 160, 480);
        Width = Math.Min(width, SystemParameters.WorkArea.Width - 28);
        Height = Math.Min(height, SystemParameters.WorkArea.Height - 28);
        Position();
    }

    private void CheckHover()
    {
        var window = new WindowInteropHelper(this).Handle;
        // Moving or resizing a layered window can raise MouseLeave while the cursor stays in place.
        if (!GetCursorPos(out var cursor) || !GetWindowRect(window, out var bounds))
            return;
        if (cursor.X >= bounds.Left && cursor.X < bounds.Right &&
            cursor.Y >= bounds.Top && cursor.Y < bounds.Bottom)
        {
            outsideSince = null;
            return;
        }

        var now = Environment.TickCount64;
        outsideSince ??= now;
        if (now - outsideSince < HoverExitDelay)
            return;

        outsideSince = null;
        pointerOver = false;
        hoverCheck.Stop();
        ApplyTypography();
        if (options.Mode != PopupMode.Extended)
            SizePopup();
        ResizeArticle();
        FitReadingHeight();
        if (deferredArrival is { } arrival)
        {
            deferredArrival = null;
            Update(arrival.Items, onPresented: arrival.OnPresented);
        }
        else if (pendingImage is null && IsVisible)
            timeout.Start();
    }

    private void ArticleSizeChanged(object sender, SizeChangedEventArgs e) => ResizeArticle();

    private void ExpandForReading()
    {
        if (!IsExpanded || !IsVisible || emptyNotice || ArticleScroll.ViewportHeight <= 0)
            return;
        var maxHeight = SystemParameters.WorkArea.Height - 28;
        var target = Math.Min(maxHeight, ActualHeight + Math.Ceiling(ArticleScroll.ScrollableHeight));
        if (target > Height + 1)
        {
            Height = target;
            Position();
        }
    }

    private double ImageWidthLimit(double availableWidth)
    {
        const double minimumTextWidth = 120;
        return Math.Max(0, availableWidth - ThumbnailFrame.Margin.Right - minimumTextWidth);
    }

    private double ImageWidthFor(double availableWidth)
    {
        var maxWidth = ImageWidthLimit(availableWidth);
        var preferredWidth = options.ImageWidth > 0 ? options.ImageWidth : Math.Round(availableWidth / 4);
        return Math.Min(preferredWidth, maxWidth);
    }

    private double TextWidthLimit(double availableWidth)
    {
        var imageSpace = Thumbnail.Visibility == Visibility.Visible
            ? ImageWidthFor(availableWidth) + ThumbnailFrame.Margin.Right : 0;
        return Math.Max(0, availableWidth - imageSpace);
    }

    // Reclaim the image column when an illustrated layout has no thumbnail.
    // Intentionally text-only modes still honor their custom width.
    private bool FixedTextWidth => options.TextWidth > 0 &&
        (!ShowsArticleImage || Thumbnail.Visibility == Visibility.Visible);

    private double AvailableTextWidth(double availableWidth)
    {
        var remainder = TextWidthLimit(availableWidth);
        return FixedTextWidth ? Math.Min(options.TextWidth, remainder) : remainder;
    }

    private void ResizeArticle()
    {
        var availableWidth = ArticleContent.ActualWidth;
        ThumbnailFrame.Width = ImageWidthFor(availableWidth);

        var availableHeight = ArticleContent.ActualHeight;
        ThumbnailFrame.Height = options.ImageHeight > 0 ? Math.Min(options.ImageHeight, availableHeight) : availableHeight;
        ArticleScroll.Width = FixedTextWidth ? AvailableTextWidth(availableWidth) : double.NaN;
        ArticleScroll.HorizontalAlignment = !FixedTextWidth ? HorizontalAlignment.Stretch
            : LeftCorner ? HorizontalAlignment.Left : HorizontalAlignment.Right;
        var fixedHeight = options.TextHeight > 0 && !IsExpanded;
        ArticleScroll.Height = fixedHeight ? Math.Min(options.TextHeight, availableHeight) : double.NaN;
        ArticleScroll.VerticalAlignment = fixedHeight ? VerticalAlignment.Top : VerticalAlignment.Stretch;
    }

    private void ApplyTypography()
    {
        var scale = pointerOver && options.MagnifyOnHover
            ? 1 + Math.Clamp(options.HoverMagnificationPercent, 0, PopupOptions.MaxHoverMagnification) / 100.0
            : 1;
        Headline.FontSize = options.ArticleHeadlineSize * scale;
        Metadata.FontSize = Summary.FontSize = options.ArticleBodySize * scale;
    }

    private void ApplyContentVisibility()
    {
        var minimal = options.Mode == PopupMode.Minimal;
        Metadata.Visibility = minimal ? Visibility.Collapsed : Visibility.Visible;
        Summary.Visibility = !minimal && Summary.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void FitReadingHeight()
    {
        if (EditingLayout || emptyNotice || presented is null || (!IsExpanded && options.Mode != PopupMode.Minimal))
            return;
        // Measure with the same content width as the popup, before displaying a new article.
        const double chrome = 30;
        var insideWidth = Math.Max(1, Width - chrome);
        var unconstrained = new Size(insideWidth, double.PositiveInfinity);
        PopupHeader.Measure(unconstrained);
        RecapLabel.Measure(unconstrained);
        // A new story can arrive before WPF propagates the changed text measurements.
        ArticleText.InvalidateMeasure();
        ArticleText.Measure(new Size(Math.Max(1, AvailableTextWidth(insideWidth)), double.PositiveInfinity));
        var textHeight = ArticleText.DesiredSize.Height;
        if (!IsExpanded && options.TextHeight > 0)
            textHeight = Math.Min(textHeight, options.TextHeight);
        var needed = Math.Ceiling(chrome + PopupHeader.DesiredSize.Height + RecapLabel.DesiredSize.Height + textHeight);
        var baseHeight = Math.Clamp(options.Height, 160, 480);
        var target = options.Mode == PopupMode.Minimal && !pointerOver
            ? Math.Min(baseHeight, needed) : Math.Max(baseHeight, needed);
        Height = Math.Min(target, SystemParameters.WorkArea.Height - 28);
        Position();
    }

    internal void ShowEmptyNotice()
    {
        CancelPresentation();
        emptyNotice = true;
        IsRecap = false;
        notifications = [];
        presented = null;
        onPresented = null;
        deferredArrival = null;
        Thumbnail.Source = null;
        SizePopup();
        Display();
        ShowAndStartTimer();
    }

    private void SetDuration() =>
        timeout.Interval = TimeSpan.FromSeconds(Math.Clamp(IsRecap ? options.ResumeSeconds : options.Seconds, 2, 120));

    internal void Update(IReadOnlyList<Notification> items, bool recap = false, Action? onPresented = null)
    {
        if (!recap && onPresented is not null && pointerOver && presented is not null)
        {
            deferredArrival = (items, onPresented);
            return;
        }
        deferredArrival = null;
        this.onPresented = onPresented;
        IsRecap = recap;
        notifications = items.ToArray();
        index = 0;
        PresentArticle();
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
        if (pendingImage is null)
            UpdateNavigation();
    }

    private void Position()
    {
        var area = SystemParameters.WorkArea;
        const int inset = 14;
        var offset = Math.Clamp(options.VerticalOffset, 0, Math.Max(0, area.Height - Height - 2 * inset));
        Left = LeftCorner ? area.Left + inset : area.Right - Width - inset;
        Top = TopCorner ? area.Top + inset + offset : area.Bottom - Height - inset - offset;
    }

    private void Display()
    {
        Navigation.Visibility = ArticleContent.Visibility = emptyNotice ? Visibility.Collapsed : Visibility.Visible;
        EmptyMessage.Visibility = emptyNotice ? Visibility.Visible : Visibility.Collapsed;
        RecapLabel.Visibility = IsRecap ? Visibility.Visible : Visibility.Collapsed;
        if (emptyNotice)
        {
            SourceName.Text = T("LatestNews");
            SourceIcon.Website = null;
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
        ApplyContentVisibility();
        UpdateNavigation();
        Article.IsEnabled = item.Link is not null;
        Article.Cursor = item.Link is null ? System.Windows.Input.Cursors.Arrow : System.Windows.Input.Cursors.Hand;
        System.Windows.Automation.AutomationProperties.SetName(Article, item.DisplayTitle);
    }

    private void UpdateNavigation()
    {
        Newer.IsEnabled = index > 0;
        Older.IsEnabled = index + 1 < notifications.Count;
        Count.Text = $"{index + 1} / {notifications.Count}";
    }

    private void UpdateImageVisibility() =>
        Thumbnail.Visibility = ShowsArticleImage && Thumbnail.Source is not null ? Visibility.Visible : Visibility.Collapsed;

    private void CancelPresentation()
    {
        var previous = pendingImage;
        pendingImage = null;
        previous?.Cancel();
    }

    private async void PresentArticle()
    {
        CancelPresentation();
        timeout.Stop();
        var notification = notifications[index];
        var image = sampleImage;
        if (ShowsArticleImage && image is null && notification.Item.Preview is { } source && Application.Current is App app)
        {
            using var loading = new CancellationTokenSource();
            pendingImage = loading;
            var token = loading.Token;
            try
            {
                var download = Task.Run(() => app.Thumbnails.LoadAsync(source, token));
                image = await download.WaitAsync(TimeSpan.FromSeconds(3), token);
            }
            catch (TimeoutException)
            {
                loading.Cancel();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            if (pendingImage != loading)
                return;
            pendingImage = null;
        }
        var resize = emptyNotice || !pointerOver;
        emptyNotice = false;
        presented = notification;
        Thumbnail.Source = image;
        UpdateImageVisibility();
        if (resize)
            SizePopup();
        Display();
        ResizeArticle();
        FitReadingHeight();
        ShowAndStartTimer();
        var callback = onPresented;
        onPresented = null;
        callback?.Invoke();
        if (IsRecap)
            RecapPresented?.Invoke(notification);
    }

    private void ShowAndStartTimer()
    {
        if (!IsVisible)
            Show();
        timeout.Stop();
        SetDuration();
        if (!pointerOver && !EditingLayout)
            timeout.Start();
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
        var next = Math.Clamp(index + change, 0, notifications.Count - 1);
        if (change != 0 && next == index)
            return;
        index = next;
        PresentArticle();
    }

    private void NewerClick(object sender, RoutedEventArgs e) => Move(-1);
    private void OlderClick(object sender, RoutedEventArgs e) => Move(1);
    private void CloseClick(object sender, RoutedEventArgs e) => Close();
    private void ArticleClick(object sender, RoutedEventArgs e)
    {
        if (presented is { } notification)
            ArticleOpened?.Invoke(notification);
    }
}
