using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static RssTray.Texts;

namespace RssTray;

internal abstract class FormDialog : Window
{
    protected StackPanel Fields { get; } = new() { Margin = new Thickness(23, 18, 23, 18) };
    protected TextBlock Error { get; } = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0)
    };

    protected FormDialog(string title)
    {
        Title = title;
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Style = (Style)Application.Current.FindResource(typeof(Window));
        SetResourceReference(IconProperty, "ThemeIcon");
        MaxHeight = SystemParameters.WorkArea.Height;
        Content = new ScrollViewer { Content = Fields, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Error.SetResourceReference(TextBlock.ForegroundProperty, "ErrorInk");
        Fields.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold });
    }

    protected TextBox AddText(string label, string value, Panel? panel = null)
    {
        var box = new TextBox { Text = value, Padding = new Thickness(8, 5, 8, 5), MinHeight = 32 };
        AddField(label, box, panel);
        return box;
    }

    protected void AddField(string title, Control input, Panel? panel = null)
    {
        panel ??= Fields;
        panel.Children.Add(new Label { Content = title, Target = input, Padding = new Thickness(0, 10, 0, 4) });
        AutomationProperties.SetName(input, title);
        panel.Children.Add(input);
    }

    protected CheckBox AddCheck(string text, bool isChecked)
    {
        var box = new CheckBox { Content = text, IsChecked = isChecked, Margin = new Thickness(0, 12, 0, 0) };
        Fields.Children.Add(box);
        return box;
    }

    protected void AddButtons(Func<bool> save, Button? secondary = null)
    {
        Fields.Children.Add(Error);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttons.Children.Add(new Button { Content = T("Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var confirm = new Button { Content = T("Save"), IsDefault = true, Style = (Style)FindResource("PrimaryButton") };
        confirm.Click += (_, _) =>
        {
            if (save())
                DialogResult = true;
        };
        buttons.Children.Add(confirm);
        var footer = new DockPanel { LastChildFill = false };
        if (secondary is not null)
        {
            secondary.Margin = new Thickness(0, 10, 8, 0);
            DockPanel.SetDock(secondary, Dock.Left);
            footer.Children.Add(secondary);
        }
        DockPanel.SetDock(buttons, Dock.Right);
        footer.Children.Add(buttons);
        Fields.Children.Add(footer);
    }

    protected static bool ReadRange(TextBox input, int minimum, int maximum, out int value) =>
        int.TryParse(input.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value)
        && value >= minimum && value <= maximum;

    protected static string NormalizeTerms(string value) => string.Join(", ",
        value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}

internal sealed class GlobalFiltersDialog : FormDialog
{
    public string Include { get; private set; }
    public string Exclude { get; private set; }

    public GlobalFiltersDialog(AppState state, string? suggestion = null) : base(T("GlobalFilters"))
    {
        Include = state.GlobalInclude;
        Exclude = state.GlobalExclude;
        var include = AddText(T("IncludeKeywords"), Include);
        var exclude = AddText(T("ExcludeKeywords"), Exclude);
        if (!string.IsNullOrWhiteSpace(suggestion))
        {
            var term = suggestion.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "";
            var terms = Exclude.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            if (!terms.Contains(term, StringComparer.OrdinalIgnoreCase))
                exclude.Text = NormalizeTerms(string.Join(", ", Exclude, term));
            Loaded += (_, _) => { exclude.Focus(); exclude.SelectAll(); };
        }
        AddButtons(() =>
        {
            Include = NormalizeTerms(include.Text);
            Exclude = NormalizeTerms(exclude.Text);
            return true;
        });
    }
}

internal sealed class FeedDialog : FormDialog
{
    public Subscription? Result { get; private set; }

    public FeedDialog(Subscription? original, IReadOnlyList<Subscription> feeds)
        : base(T(original is null ? "AddFeed" : "EditFeed"))
    {
        var url = AddText(T("FeedUrl"), original?.Url ?? "");
        var name = AddText(T("DisplayName"), original?.Name ?? "");
        var interval = AddText(T("CheckInterval"), (original?.Minutes ?? 5).ToString());
        var include = AddText(T("IncludeKeywords"), original?.Include ?? "");
        var exclude = AddText(T("ExcludeKeywords"), original?.Exclude ?? "");
        var useGlobal = AddCheck(T("UseGlobalFilters"), original?.UseGlobalFilters ?? true);
        var mute = AddCheck(T("MuteFeed"), original?.MuteNotifications ?? false);
        AddButtons(() =>
        {
            if (FeedReader.WebUri(url.Text) is not { } address)
            {
                Error.Text = T("InvalidUrl");
                url.Focus();
                return false;
            }
            if (feeds.Any(feed => feed != original && FeedReader.WebUri(feed.Url) == address))
            {
                Error.Text = T("AlreadyAdded");
                url.Focus();
                return false;
            }
            if (!ReadRange(interval, 1, 10080, out var minutes))
            {
                Error.Text = T("IntervalRange");
                interval.Focus();
                return false;
            }

            var sameUrl = original?.Url == address.AbsoluteUri;
            Result = new Subscription
            {
                Id = original?.Id ?? Guid.NewGuid(),
                Url = address.AbsoluteUri,
                Name = name.Text.Trim(),
                DiscoveredName = sameUrl ? original!.DiscoveredName : "",
                Website = sameUrl ? original!.Website : null,
                PublisherMetadataLoaded = sameUrl && original!.PublisherMetadataLoaded,
                Minutes = minutes,
                Enabled = original?.Enabled ?? true,
                Include = NormalizeTerms(include.Text),
                Exclude = NormalizeTerms(exclude.Text),
                UseGlobalFilters = useGlobal.IsChecked == true,
                MuteNotifications = mute.IsChecked == true,
                Initialized = sameUrl && original!.Initialized,
                Seen = sameUrl ? original!.Seen : [],
                ETag = sameUrl ? original!.ETag : null,
                LastModified = sameUrl ? original!.LastModified : null,
                CheckedAt = sameUrl ? original!.CheckedAt : null
            };
            return true;
        });
        Loaded += (_, _) => url.Focus();
    }

}

internal sealed record SettingsSelection(string Language, PopupOptions Popups, int HistoryLimit);

internal sealed class SettingsDialog : FormDialog
{
    private NotificationWindow? preview;
    public SettingsSelection? Result { get; private set; }

    public SettingsDialog(App app) : base(T("Settings"))
    {
        var options = app.State.Popups;
        var languages = AddChoices(T("Language"), ["English", "Norsk"], app.State.Language == "nb" ? 1 : 0);
        var themeRow = new Grid();
        themeRow.ColumnDefinitions.Add(new ColumnDefinition());
        themeRow.ColumnDefinitions.Add(new ColumnDefinition());
        var themeField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        themeRow.Children.Add(themeField);
        var accentField = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(accentField, 1);
        themeRow.Children.Add(accentField);
        Fields.Children.Add(themeRow);

        var themes = AddChoices(T("Theme"), [T("FollowSystem"), T("Light"), T("Dark")],
            Math.Clamp((int)app.State.Theme, 0, 2), themeField);
        themes.SelectionChanged += (_, _) =>
        {
            if (themes.SelectedIndex >= 0)
                app.ApplyAppearance((AppearanceMode)themes.SelectedIndex, app.State.AccentColor);
        };

        var accentInput = new TextBox
        {
            Text = app.State.AccentColor ?? "",
            MinHeight = 32,
            Padding = new Thickness(8, 5, 8, 5),
            MaxLength = 7,
            ToolTip = T("AccentHint")
        };
        var reset = new Button { Content = T("Reset"), Margin = new Thickness(6, 0, 0, 0) };
        AutomationProperties.SetName(reset, T("ResetAccent"));
        var accentEntry = new DockPanel();
        DockPanel.SetDock(reset, Dock.Right);
        accentEntry.Children.Add(reset);
        accentEntry.Children.Add(accentInput);
        accentField.Children.Add(new Label
        {
            Content = T("AccentColor"), Target = accentInput, Padding = new Thickness(0, 10, 0, 4)
        });
        AutomationProperties.SetName(accentInput, T("AccentColor"));
        accentField.Children.Add(accentEntry);

        bool SaveAccent()
        {
            var input = accentInput.Text.Trim();
            if (input.Length > 0 && Appearance.ParseAccent(input) is null)
            {
                Error.Text = T("InvalidAccent");
                return false;
            }
            if (Error.Text == T("InvalidAccent"))
                Error.Text = "";
            var accent = input.Length > 0 ? input.ToUpperInvariant() : null;
            accentInput.Text = accent ?? "";
            app.ApplyAppearance(app.State.Theme, accent);
            return true;
        }

        // Apply appearance independently of the other settings in this dialog.
        accentInput.LostKeyboardFocus += (_, _) => SaveAccent();
        accentInput.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter)
                return;
            SaveAccent();
            e.Handled = true;
        };
        reset.Click += (_, _) =>
        {
            accentInput.Clear();
            SaveAccent();
        };

        var duration = AddText(T("NotificationSeconds"), options.Seconds.ToString(Texts.Current.Culture));
        var resume = AddText(T("ResumeSeconds"), options.ResumeSeconds.ToString(Texts.Current.Culture));
        var sizeRow = new Grid();
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition());
        sizeRow.ColumnDefinitions.Add(new ColumnDefinition());
        var widthField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var heightField = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(heightField, 1);
        sizeRow.Children.Add(widthField);
        sizeRow.Children.Add(heightField);
        Fields.Children.Add(sizeRow);
        var width = AddText(T("NotificationWidth"), options.Width.ToString(Texts.Current.Culture), widthField);
        var height = AddText(T("NotificationHeight"), options.Height.ToString(Texts.Current.Culture), heightField);
        var opacity = AddText(T("PopupOpacity"), Math.Clamp(options.OpacityPercent, 20, 100).ToString(Texts.Current.Culture));
        var imageSizes = new UniformGrid { Columns = 2 };
        var imageWidthField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var imageHeightField = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        imageSizes.Children.Add(imageWidthField);
        imageSizes.Children.Add(imageHeightField);
        Fields.Children.Add(imageSizes);
        var imageWidth = AddText(T("ImageWidth"), options.ImageWidth.ToString(Texts.Current.Culture), imageWidthField);
        var imageHeight = AddText(T("ImageHeight"), options.ImageHeight.ToString(Texts.Current.Culture), imageHeightField);
        var fonts = Fonts.SystemFontFamilies.Select(font => font.Source)
            .Append(PopupOptions.DefaultFontFamily).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        var fontIndex = Array.FindIndex(fonts, font => string.Equals(font, options.FontFamily, StringComparison.OrdinalIgnoreCase));
        var fontFamily = AddChoices(T("ArticleFont"), fonts,
            fontIndex >= 0 ? fontIndex : Array.IndexOf(fonts, PopupOptions.DefaultFontFamily));
        var fontSizes = new UniformGrid { Columns = 2 };
        var headlineField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        var bodyField = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        fontSizes.Children.Add(headlineField);
        fontSizes.Children.Add(bodyField);
        Fields.Children.Add(fontSizes);
        var headlineSize = AddText(T("HeadlineSize"), options.ArticleHeadlineSize.ToString(Texts.Current.Culture), headlineField);
        var bodySize = AddText(T("BodySize"), options.ArticleBodySize.ToString(Texts.Current.Culture), bodyField);
        var limit = AddText(T("HistoryLimit"), app.State.HistoryLimit.ToString(Texts.Current.Culture));
        var corner = AddChoices(T("NotificationPosition"),
            [T("BottomRight"), T("BottomLeft"), T("TopRight"), T("TopLeft")], Math.Clamp(options.Corner, 0, 3));
        var alwaysOnTop = AddCheck(T("AlwaysOnTop"), options.AlwaysOnTop);
        alwaysOnTop.ToolTip = T("AlwaysOnTopTip");
        var sound = AddCheck(T("PlaySound"), options.Sound);
        var showImages = AddCheck(T("ShowImages"), options.ShowImages);
        var showScrollBar = AddCheck(T("ShowScrollBar"), options.ShowScrollBar);
        var currentStartup = App.StartsWithWindows;
        var startup = AddCheck(T("WindowsStartup"), currentStartup);

        PopupOptions? ReadOptions()
        {
            Error.Text = "";
            if (!ReadRange(duration, 2, 120, out var seconds))
            {
                Error.Text = T("DurationRange");
                duration.Focus();
                return null;
            }
            if (!ReadRange(width, 310, 620, out var pixels))
            {
                Error.Text = T("WidthRange");
                width.Focus();
                return null;
            }
            if (!ReadRange(height, 160, 480, out var popupHeight))
            {
                Error.Text = T("HeightRange");
                height.Focus();
                return null;
            }
            if (!ReadRange(opacity, 20, 100, out var opacityPercent))
            {
                Error.Text = T("OpacityRange");
                opacity.Focus();
                return null;
            }
            if (!ReadRange(imageWidth, 0, 620, out var thumbnailWidth))
            {
                Error.Text = T("ImageSizeRange", T("ImageWidth"), 620);
                imageWidth.Focus();
                return null;
            }
            if (!ReadRange(imageHeight, 0, 480, out var thumbnailHeight))
            {
                Error.Text = T("ImageSizeRange", T("ImageHeight"), 480);
                imageHeight.Focus();
                return null;
            }
            if (!ReadRange(resume, 2, 120, out var resumeSeconds))
            {
                Error.Text = T("DurationRange");
                resume.Focus();
                return null;
            }
            if (!ReadRange(headlineSize, PopupOptions.MinFontSize, PopupOptions.MaxHeadlineSize, out var headline))
            {
                Error.Text = T("FontSizeRange", T("HeadlineSize"), PopupOptions.MinFontSize, PopupOptions.MaxHeadlineSize);
                headlineSize.Focus();
                return null;
            }
            if (!ReadRange(bodySize, PopupOptions.MinFontSize, PopupOptions.MaxBodySize, out var body))
            {
                Error.Text = T("FontSizeRange", T("BodySize"), PopupOptions.MinFontSize, PopupOptions.MaxBodySize);
                bodySize.Focus();
                return null;
            }
            return new PopupOptions
            {
                Seconds = seconds,
                Width = pixels,
                Height = popupHeight,
                ImageWidth = thumbnailWidth,
                ImageHeight = thumbnailHeight,
                Corner = corner.SelectedIndex,
                AlwaysOnTop = alwaysOnTop.IsChecked == true,
                OpacityPercent = opacityPercent,
                Sound = sound.IsChecked == true,
                ShowImages = showImages.IsChecked == true,
                ShowScrollBar = showScrollBar.IsChecked == true,
                ResumeSeconds = resumeSeconds,
                FontFamily = (string)fontFamily.SelectedItem,
                HeadlineSize = headline,
                BodySize = body
            };
        }

        var test = new Button { Content = T("TestNotification") };
        test.Click += (_, _) =>
        {
            if (SaveAccent() && ReadOptions() is { } settings)
                ShowTest(settings);
        };

        AddButtons(() =>
        {
            if (!SaveAccent() || ReadOptions() is not { } settings)
                return false;
            if (!ReadRange(limit, 1, 2000, out var historyLimit))
            {
                Error.Text = T("HistoryLimitRange");
                limit.Focus();
                return false;
            }
            try
            {
                var enabled = startup.IsChecked == true;
                if (enabled || enabled != currentStartup)
                    App.SetWindowsStartup(enabled);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
            {
                Error.Text = T("StartupError", ex.Message);
                return false;
            }
            Result = new SettingsSelection(languages.SelectedIndex == 1 ? "nb" : "en", settings, historyLimit);
            return true;
        }, test);

        var copyright = new TextBlock
        {
            Text = "© 2026 Mads Falch Larsen",
            Margin = new Thickness(0, 14, 0, 0),
            FontSize = 12
        };
        copyright.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Fields.Children.Add(copyright);
        var build = new TextBlock
        {
            Text = T("VersionAndBuild", BuildInfo.Version, BuildInfo.Id),
            Margin = new Thickness(0, 4, 0, 0),
            FontSize = 12
        };
        build.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        Fields.Children.Add(build);
    }

    private ComboBox AddChoices(string label, string[] choices, int selectedIndex, Panel? panel = null)
    {
        var combo = new ComboBox
        {
            ItemsSource = choices,
            SelectedIndex = selectedIndex,
            MinHeight = 32,
            Padding = new Thickness(7, 4, 7, 4)
        };
        AddField(label, combo, panel);
        return combo;
    }

    private void ShowTest(PopupOptions options)
    {
        preview?.Close();
        var now = DateTimeOffset.UtcNow;
        var item = new FeedItem("", T("TestTitle"), null, "", T("TestSummary"), now);
        var sampleImage = options.ShowImages ? TryFindResource("ThemeIcon") as ImageSource : null;
        preview = new NotificationWindow(options, sampleImage) { Owner = this, Title = T("TestWindow") };
        preview.Closed += (_, _) => preview = null;
        preview.Update([new Notification(Guid.Empty, T("TestNotification"), item, now)]);
        if (options.Sound)
            System.Media.SystemSounds.Asterisk.Play();
    }
}
