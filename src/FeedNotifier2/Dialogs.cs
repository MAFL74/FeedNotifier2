using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static FeedNotifier2.Texts;

namespace FeedNotifier2;

internal abstract class FormDialog : Window
{
    protected StackPanel Fields { get; } = new() { Margin = new Thickness(23, 18, 23, 18) };
    protected TextBlock Error { get; } = new()
    {
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 8, 0, 0),
        Foreground = System.Windows.Media.Brushes.Firebrick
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
        Content = Fields;
        Fields.Children.Add(new TextBlock { Text = title, FontSize = 22, FontWeight = FontWeights.SemiBold });
    }

    protected TextBox AddText(string label, string value)
    {
        var box = new TextBox { Text = value };
        AddField(label, box);
        return box;
    }

    protected void AddField(string title, Control input)
    {
        Fields.Children.Add(new Label { Content = title, Target = input, Padding = new Thickness(0, 10, 0, 4) });
        AutomationProperties.SetName(input, title);
        Fields.Children.Add(input);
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
                Minutes = minutes,
                Enabled = original?.Enabled ?? true,
                Include = NormalizeTerms(include.Text),
                Exclude = NormalizeTerms(exclude.Text),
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

    private static string NormalizeTerms(string value) =>
        string.Join(", ", value.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
}

internal sealed record SettingsSelection(string Language, PopupOptions Popups);

internal sealed class SettingsDialog : FormDialog
{
    private NotificationWindow? preview;
    public SettingsSelection? Result { get; private set; }

    public SettingsDialog(string language, PopupOptions options) : base(T("Settings"))
    {
        var languages = AddChoices(T("Language"), ["English", "Norsk"], language == "nb" ? 1 : 0);
        var duration = AddText(T("NotificationSeconds"), options.Seconds.ToString(Texts.Current.Culture));
        var width = AddText(T("NotificationWidth"), options.Width.ToString(Texts.Current.Culture));
        var corner = AddChoices(T("NotificationPosition"),
            [T("BottomRight"), T("BottomLeft"), T("TopRight"), T("TopLeft")], Math.Clamp(options.Corner, 0, 3));
        var alwaysOnTop = AddCheck(T("AlwaysOnTop"), options.AlwaysOnTop);
        alwaysOnTop.ToolTip = T("AlwaysOnTopTip");
        var sound = AddCheck(T("PlaySound"), options.Sound);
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
            return new PopupOptions
            {
                Seconds = seconds,
                Width = pixels,
                Corner = corner.SelectedIndex,
                AlwaysOnTop = alwaysOnTop.IsChecked == true,
                Sound = sound.IsChecked == true
            };
        }

        var test = new Button { Content = T("TestNotification") };
        test.Click += (_, _) =>
        {
            if (ReadOptions() is { } settings)
                ShowTest(settings);
        };

        AddButtons(() =>
        {
            if (ReadOptions() is not { } settings)
                return false;
            try
            {
                var enabled = startup.IsChecked == true;
                if (enabled != currentStartup)
                    App.SetWindowsStartup(enabled);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.IO.IOException or System.Security.SecurityException)
            {
                Error.Text = T("StartupError", ex.Message);
                return false;
            }
            Result = new SettingsSelection(languages.SelectedIndex == 1 ? "nb" : "en", settings);
            return true;
        }, test);
    }

    private ComboBox AddChoices(string label, string[] choices, int selectedIndex)
    {
        var combo = new ComboBox
        {
            ItemsSource = choices,
            SelectedIndex = selectedIndex,
            MinHeight = 32,
            Padding = new Thickness(7, 4, 7, 4)
        };
        AddField(label, combo);
        return combo;
    }

    private void ShowTest(PopupOptions options)
    {
        preview?.Close();
        var now = DateTimeOffset.UtcNow;
        var item = new FeedItem("", T("TestTitle"), null, "", T("TestSummary"), now);
        preview = new NotificationWindow(options) { Owner = this, Title = T("TestWindow") };
        preview.Closed += (_, _) => preview = null;
        preview.Update([new Notification(Guid.Empty, T("TestNotification"), item, now)], keepOpen: false);
        preview.Show();
        if (options.Sound)
            System.Media.SystemSounds.Asterisk.Play();
    }
}
