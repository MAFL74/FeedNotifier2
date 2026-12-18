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

    protected CheckBox AddCheck(string text, bool isChecked, Panel? panel = null)
    {
        var box = new CheckBox { Content = text, IsChecked = isChecked, Margin = new Thickness(0, 12, 0, 0) };
        (panel ?? Fields).Children.Add(box);
        return box;
    }

    protected void AddButtons(Func<bool> save, Button? secondary = null, bool defaultSave = true)
    {
        Fields.Children.Add(Error);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 10, 0, 0)
        };
        buttons.Children.Add(new Button { Content = T("Cancel"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        var confirm = new Button { Content = T("Save"), IsDefault = defaultSave, Style = (Style)FindResource("PrimaryButton") };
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
        Width = 540;
        var tabs = new TabControl { Margin = new Thickness(0, 12, 0, 0), Height = Math.Clamp(SystemParameters.WorkArea.Height - 200, 120, 420) };
        tabs.SetResourceReference(Control.BackgroundProperty, "Surface");
        tabs.SetResourceReference(Control.ForegroundProperty, "Ink");
        tabs.SetResourceReference(Control.BorderBrushProperty, "Line");
        Fields.Children.Add(tabs);
        StackPanel AddTab(string title)
        {
            var panel = new StackPanel { Margin = new Thickness(12, 2, 12, 12) };
            tabs.Items.Add(new TabItem { Header = title, Content = new ScrollViewer
                { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } });
            return panel;
        }
        (StackPanel left, StackPanel right) AddPair(Panel parent)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition());
            var left = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
            var right = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
            Grid.SetColumn(right, 1);
            row.Children.Add(left);
            row.Children.Add(right);
            parent.Children.Add(row);
            return (left, right);
        }
        var general = AddTab(T("GeneralTab"));
        var popup = AddTab(T("PopupTab"));
        var dimensions = AddTab(T("DimensionsTab"));
        var typography = AddTab(T("FontsTab"));
        tabs.SelectedIndex = 0;
        void FocusField(Control input)
        {
            // Select the page containing an invalid input before bringing it into view.
            for (DependencyObject? parent = input; parent is not null; parent = LogicalTreeHelper.GetParent(parent))
            {
                if (parent is TabItem tab)
                {
                    tabs.SelectedItem = tab;
                    break;
                }
            }
            input.Focus();
            input.BringIntoView();
        }
        var languages = AddChoices(T("Language"), ["English", "Norsk"], app.State.Language == "nb" ? 1 : 0, general);
        var themeRow = new Grid();
        themeRow.ColumnDefinitions.Add(new ColumnDefinition());
        themeRow.ColumnDefinitions.Add(new ColumnDefinition());
        var themeField = new StackPanel { Margin = new Thickness(0, 0, 8, 0) };
        themeRow.Children.Add(themeField);
        var accentField = new StackPanel { Margin = new Thickness(8, 0, 0, 0) };
        Grid.SetColumn(accentField, 1);
        themeRow.Children.Add(accentField);
        general.Children.Add(themeRow);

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

        var modeChoices = new[] { PopupMode.Minimal, PopupMode.Limited, PopupMode.Standard, PopupMode.Extended };
        var modeIndex = Array.IndexOf(modeChoices, options.Mode);
        var mode = AddChoices(T("PopupMode"), modeChoices.Select(choice => T("Mode" + choice)).ToArray(),
            modeIndex >= 0 ? modeIndex : 2, popup);
        mode.ToolTip = T("PopupModeHint");
        var (durationField, resumeField) = AddPair(popup);
        var duration = AddText(T("DurationShort"), options.Seconds.ToString(Texts.Current.Culture), durationField);
        var resume = AddText(T("ResumeShort"), options.ResumeSeconds.ToString(Texts.Current.Culture), resumeField);
        AutomationProperties.SetName(duration, T("NotificationSeconds"));
        AutomationProperties.SetName(resume, T("ResumeSeconds"));
        var (widthField, heightField) = AddPair(dimensions);
        var width = AddText(T("NotificationWidth"), options.Width.ToString(Texts.Current.Culture), widthField);
        var height = AddText(T("NotificationHeight"), options.Height.ToString(Texts.Current.Culture), heightField);
        var (imageWidthField, imageHeightField) = AddPair(dimensions);
        var imageWidth = AddText(T("ImageWidth"), options.ImageWidth.ToString(Texts.Current.Culture), imageWidthField);
        var imageHeight = AddText(T("ImageHeight"), options.ImageHeight.ToString(Texts.Current.Culture), imageHeightField);
        var (textWidthField, textHeightField) = AddPair(dimensions);
        var textWidth = AddText(T("TextWidth"), options.TextWidth.ToString(Texts.Current.Culture), textWidthField);
        var textHeight = AddText(T("TextHeight"), options.TextHeight.ToString(Texts.Current.Culture), textHeightField);
        textWidth.ToolTip = T("TextSizeHint");
        textHeight.ToolTip = textWidth.ToolTip;
        var (offsetField, editField) = AddPair(dimensions);
        var offset = AddText(T("VerticalOffset"), options.VerticalOffset.ToString(Texts.Current.Culture), offsetField);
        var edit = new Button { Content = T("EditLayout"), Margin = new Thickness(0, 30, 0, 0) };
        editField.Children.Add(edit);
        var hint = new TextBlock { Text = T("LayoutHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 0) };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "Muted");
        dimensions.Children.Add(hint);
        var fonts = Fonts.SystemFontFamilies.Select(font => font.Source)
            .Append(PopupOptions.DefaultFontFamily).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        var fontIndex = Array.FindIndex(fonts, font => string.Equals(font, options.FontFamily, StringComparison.OrdinalIgnoreCase));
        var fontFamily = AddChoices(T("ArticleFont"), fonts,
            fontIndex >= 0 ? fontIndex : Array.IndexOf(fonts, PopupOptions.DefaultFontFamily), typography);
        var (headlineField, bodyField) = AddPair(typography);
        var headlineSize = AddText(T("HeadlineSize"), options.ArticleHeadlineSize.ToString(Texts.Current.Culture), headlineField);
        var bodySize = AddText(T("BodySize"), options.ArticleBodySize.ToString(Texts.Current.Culture), bodyField);
        var magnify = AddCheck(T("MagnifyHover"), options.MagnifyOnHover, typography);
        var magnification = AddText(T("MagnificationPercent"), options.HoverMagnificationPercent.ToString(Texts.Current.Culture), typography);
        magnification.IsEnabled = magnify.IsChecked == true;
        magnify.Checked += (_, _) => magnification.IsEnabled = true;
        magnify.Unchecked += (_, _) => magnification.IsEnabled = false;
        var limit = AddText(T("HistoryLimit"), app.State.HistoryLimit.ToString(Texts.Current.Culture), general);
        var (cornerField, opacityField) = AddPair(popup);
        var corner = AddChoices(T("NotificationPosition"),
            [T("BottomRight"), T("BottomLeft"), T("TopRight"), T("TopLeft")], Math.Clamp(options.Corner, 0, 3), cornerField);
        var opacity = AddText(T("PopupOpacity"), Math.Clamp(options.OpacityPercent, 20, 100).ToString(Texts.Current.Culture), opacityField);
        var alwaysOnTop = AddCheck(T("AlwaysOnTop"), options.AlwaysOnTop, popup);
        alwaysOnTop.ToolTip = T("AlwaysOnTopTip");
        var sound = AddCheck(T("PlaySound"), options.Sound, popup);
        var showImages = AddCheck(T("ShowImages"), options.ShowImages, popup);
        var showScrollBar = AddCheck(T("ShowScrollBar"), options.ShowScrollBar, popup);
        var currentStartup = App.StartsWithWindows;
        var startup = AddCheck(T("WindowsStartup"), currentStartup, general);

        PopupOptions? ReadOptions()
        {
            Error.Text = "";
            if (!ReadRange(duration, 2, 120, out var seconds))
            {
                Error.Text = T("DurationRange");
                FocusField(duration);
                return null;
            }
            if (!ReadRange(width, 310, 620, out var pixels))
            {
                Error.Text = T("WidthRange");
                FocusField(width);
                return null;
            }
            if (!ReadRange(height, 160, 480, out var popupHeight))
            {
                Error.Text = T("HeightRange");
                FocusField(height);
                return null;
            }
            if (!ReadRange(offset, 0, 10000, out var verticalOffset))
            {
                Error.Text = T("OffsetRange");
                FocusField(offset);
                return null;
            }
            if (!ReadRange(opacity, 20, 100, out var opacityPercent))
            {
                Error.Text = T("OpacityRange");
                FocusField(opacity);
                return null;
            }
            if (!ReadRange(imageWidth, 0, 620, out var thumbnailWidth))
            {
                Error.Text = T("ImageSizeRange", T("ImageWidth"), 620);
                FocusField(imageWidth);
                return null;
            }
            if (!ReadRange(imageHeight, 0, 480, out var thumbnailHeight))
            {
                Error.Text = T("ImageSizeRange", T("ImageHeight"), 480);
                FocusField(imageHeight);
                return null;
            }
            if (!ReadRange(textWidth, 0, 620, out var articleWidth) || articleWidth is > 0 and < 80)
            {
                Error.Text = T("TextSizeRange", T("TextWidth"), 80, 620);
                FocusField(textWidth);
                return null;
            }
            if (!ReadRange(textHeight, 0, 480, out var articleHeight) || articleHeight is > 0 and < 30)
            {
                Error.Text = T("TextSizeRange", T("TextHeight"), 30, 480);
                FocusField(textHeight);
                return null;
            }
            if (!ReadRange(resume, 2, 120, out var resumeSeconds))
            {
                Error.Text = T("DurationRange");
                FocusField(resume);
                return null;
            }
            if (!ReadRange(headlineSize, PopupOptions.MinFontSize, PopupOptions.MaxHeadlineSize, out var headline))
            {
                Error.Text = T("FontSizeRange", T("HeadlineSize"), PopupOptions.MinFontSize, PopupOptions.MaxHeadlineSize);
                FocusField(headlineSize);
                return null;
            }
            if (!ReadRange(bodySize, PopupOptions.MinFontSize, PopupOptions.MaxBodySize, out var body))
            {
                Error.Text = T("FontSizeRange", T("BodySize"), PopupOptions.MinFontSize, PopupOptions.MaxBodySize);
                FocusField(bodySize);
                return null;
            }
            if (!ReadRange(magnification, 0, PopupOptions.MaxHoverMagnification, out var zoom))
            {
                if (magnify.IsChecked == true)
                {
                    Error.Text = T("MagnificationRange", PopupOptions.MaxHoverMagnification);
                    FocusField(magnification);
                    return null;
                }
                zoom = Math.Clamp(options.HoverMagnificationPercent, 0, PopupOptions.MaxHoverMagnification);
            }
            return new PopupOptions
            {
                Seconds = seconds,
                Width = pixels,
                Height = popupHeight,
                ImageWidth = thumbnailWidth,
                ImageHeight = thumbnailHeight,
                TextWidth = articleWidth,
                TextHeight = articleHeight,
                Mode = modeChoices[mode.SelectedIndex],
                MagnifyOnHover = magnify.IsChecked == true,
                HoverMagnificationPercent = zoom,
                Corner = corner.SelectedIndex,
                VerticalOffset = verticalOffset,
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

        void UpdateFields(PopupOptions layout)
        {
            width.Text = layout.Width.ToString(Texts.Current.Culture);
            height.Text = layout.Height.ToString(Texts.Current.Culture);
            imageWidth.Text = layout.ImageWidth.ToString(Texts.Current.Culture);
            imageHeight.Text = layout.ImageHeight.ToString(Texts.Current.Culture);
            textWidth.Text = layout.TextWidth.ToString(Texts.Current.Culture);
            textHeight.Text = layout.TextHeight.ToString(Texts.Current.Culture);
            offset.Text = layout.VerticalOffset.ToString(Texts.Current.Culture);
        }

        void Preview(bool editing)
        {
            if (!SaveAccent())
                FocusField(accentInput);
            else if (ReadOptions() is { } settings)
            {
                if (editing && preview is { EditingLayout: true })
                    preview.ApplyOptions(settings);
                else
                    ShowTest(settings, editing ? UpdateFields : null);
            }
        }

        var test = new Button { Content = T("TestNotification") };
        test.Click += (_, _) => Preview(false);
        edit.Click += (_, _) => Preview(true);
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Enter || e.OriginalSource is not TextBox input || input == accentInput)
                return;
            e.Handled = true;
            Preview(tabs.SelectedIndex == 2 || preview is { EditingLayout: true });
        };
        corner.SelectionChanged += RefreshEditor;
        mode.SelectionChanged += RefreshEditor;
        showImages.Click += RefreshEditor;
        showScrollBar.Click += RefreshEditor;
        void RefreshEditor(object sender, RoutedEventArgs args)
        {
            if (preview is { EditingLayout: true })
                Preview(true);
        }

        AddButtons(() =>
        {
            if (!SaveAccent())
            {
                FocusField(accentInput);
                return false;
            }
            if (ReadOptions() is not { } settings)
                return false;
            if (!ReadRange(limit, 1, 2000, out var historyLimit))
            {
                Error.Text = T("HistoryLimitRange");
                FocusField(limit);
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
        }, test, defaultSave: false);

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

    private void ShowTest(PopupOptions options, Action<PopupOptions>? onResize)
    {
        preview?.Close();
        var now = DateTimeOffset.UtcNow;
        var item = new FeedItem("", T("TestTitle"), null, "", T("TestSummary"), now);
        var sampleImage = TryFindResource("ThemeIcon") as ImageSource;
        preview = new NotificationWindow(options, sampleImage) { Owner = this, Title = T("TestWindow") };
        if (onResize is not null)
            preview.EnableLayoutEditor(onResize);
        preview.Closed += (_, _) => preview = null;
        preview.Update([new Notification(Guid.Empty, T("TestNotification"), item, now)]);
        if (onResize is null && options.Sound)
            System.Media.SystemSounds.Asterisk.Play();
    }
}
