using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace FeedNotifier2;

internal sealed class Appearance(App app)
{
    private bool? lastDark;
    private string? lastAccent;
    private Color ink;
    private Color surface;
    private Color border;

    internal void Apply()
    {
        bool dark = app.State.Theme switch
        {
            AppearanceMode.Dark => true,
            AppearanceMode.Light => false,
            _ => Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                "AppsUseLightTheme", 1) is 0
        };
        if (lastDark == dark && lastAccent == app.State.AccentColor)
            return;
        var themeChanged = lastDark != dark;
        lastDark = dark;
        lastAccent = app.State.AccentColor;

        // ThemeMode also updates the default controls and the Windows title bar.
#pragma warning disable WPF0001
        app.ThemeMode = dark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001
        ink = dark ? Rgb(0xEDF0F4) : Rgb(0x172624);
        surface = dark ? Rgb(0x202630) : Colors.White;
        border = dark ? Rgb(0x475263) : Rgb(0xC7D8D3);
        var defaultAccent = dark ? Rgb(0x30496D) : Rgb(0x11665B);
        var defaultAccentInk = dark ? Rgb(0xC5D0E1) : defaultAccent;
        var accent = ParseAccent(app.State.AccentColor) ?? defaultAccent;
        var accentStroke = Contrast(accent, surface) >= 3 ? accent : Rgb(0x6E829E);
        var onAccent = Contrast(accent, Colors.White) >= Contrast(accent, Colors.Black)
            ? Colors.White : Colors.Black;

        Set("Paper", dark ? Rgb(0x15191F) : Rgb(0xF5F8F7));
        Set("Surface", surface);
        Set("RowHover", dark ? Rgb(0x2B3442) : Rgb(0xEAF2EF));
        Set("RowSelected", dark ? Rgb(0x334862) : Rgb(0xCCE7DF));
        Set("Ink", ink);
        Set("Muted", dark ? Rgb(0xB1BBC9) : Rgb(0x50655F));
        Set("Line", border);
        Set("Accent", accent);
        Set("AccentInk", Contrast(accent, surface) >= 4.5 ? accent : defaultAccentInk);
        Set("AccentStroke", accentStroke);
        Set("OnAccent", onAccent);
        Set("ErrorInk", dark ? Rgb(0xDDE4EE) : Rgb(0xA01F28));
        Set("ReadInk", dark ? Rgb(0x96DCAA) : Rgb(0x196B36));

        // Keep Fluent's checked states in the same palette as the app buttons.
        foreach (var suffix in new[] { "Checked", "CheckedPointerOver", "CheckedPressed" })
        {
            Set("CheckBoxCheckBackgroundFill" + suffix, accent);
            Set("CheckBoxCheckBackgroundStroke" + suffix, accentStroke);
        }
        Set("CheckBoxCheckGlyphForeground", onAccent);
        Set("CheckBoxCheckGlyphForegroundPressed", onAccent);

        if (themeChanged)
        {
            var address = new Uri($"pack://application:,,,/FeedNotifier2;component/{IconName}", UriKind.Absolute);
            app.Resources["ThemeIcon"] = BitmapFrame.Create(address);
        }
        ApplyTray(app.TrayMenu);
    }

    private string IconName => lastDark == true ? "FeedNotifier.Dark.ico" : "FeedNotifier.ico";

    internal void ApplyTray(Forms.ContextMenuStrip? menu)
    {
        if (menu is null)
            return;
        app.SetTrayIcon(IconName);
        var menuInk = ToDrawing(ink);
        var menuSurface = ToDrawing(surface);
        var menuBorder = ToDrawing(border);
        menu.Renderer = new Forms.ToolStripProfessionalRenderer(new TrayColors(menuSurface, menuBorder))
        {
            RoundedEdges = false
        };
        menu.BackColor = menuSurface;
        menu.ForeColor = menuInk;
        foreach (Forms.ToolStripItem item in menu.Items)
            item.ForeColor = menuInk;
    }

    private void Set(string key, Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        app.Resources[key] = brush;
    }

    internal static Color? ParseAccent(string? value) =>
        value is { Length: 7 } && value[0] == '#' &&
        uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var rgb)
            ? Rgb(rgb) : null;

    private static Color Rgb(uint value) => Color.FromRgb((byte)(value >> 16), (byte)(value >> 8), (byte)value);
    private static Drawing.Color ToDrawing(Color color) => Drawing.Color.FromArgb(color.R, color.G, color.B);

    private static double Contrast(Color first, Color second)
    {
        var a = RelativeLuminance(first);
        var b = RelativeLuminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double RelativeLuminance(Color color)
    {
        static double Linearize(byte component)
        {
            double channel = component / 255.0;
            return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(color.R) + 0.7152 * Linearize(color.G) + 0.0722 * Linearize(color.B);
    }

    private sealed class TrayColors(Drawing.Color surface, Drawing.Color line) : Forms.ProfessionalColorTable
    {
        public override Drawing.Color ToolStripDropDownBackground => surface;
        public override Drawing.Color ImageMarginGradientBegin => surface;
        public override Drawing.Color ImageMarginGradientMiddle => surface;
        public override Drawing.Color ImageMarginGradientEnd => surface;
        public override Drawing.Color MenuItemSelected => line;
        public override Drawing.Color MenuItemBorder => line;
        public override Drawing.Color MenuBorder => line;
        public override Drawing.Color SeparatorDark => line;
        public override Drawing.Color SeparatorLight => surface;
    }
}
