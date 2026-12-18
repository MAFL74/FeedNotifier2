using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using static RssTray.Texts;

namespace RssTray;

public partial class NotificationWindow
{
    internal bool EditingLayout { get; private set; }

    internal void EnableLayoutEditor(Action<PopupOptions> changed)
    {
        EditingLayout = true;
        var panel = (Border)Content;
        Content = null;
        var handles = new Canvas();
        Content = new Grid { Children = { panel, handles } };

        Thumb Grip(string label, FrameworkElement target, Action<int, int, int, int> resize)
        {
            var outline = new Border
            {
                BorderThickness = new Thickness(1), Opacity = 0.45, IsHitTestVisible = false
            };
            outline.SetResourceReference(Border.BorderBrushProperty, "AccentInk");
            if (target == ArticleScroll || target == ThumbnailFrame)
            {
                handles.Children.Add(outline);
                outline.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("Visibility") { Source = target });
            }
            var grip = new Thumb
            {
                Tag = outline, Width = 14, Height = 14, ToolTip = T(label),
                Template = (ControlTemplate)FindResource("LayoutGrip")
            };
            AutomationProperties.SetName(grip, T(label));
            handles.Children.Add(grip);
            ScreenPoint origin = default;
            bool tracking = false;
            int width = 0, height = 0;
            // Screen coordinates stay stable when the popup moves under the captured mouse.
            grip.DragStarted += (_, _) =>
            {
                tracking = GetCursorPos(out origin);
                width = (int)Math.Round(target.ActualWidth);
                height = (int)Math.Round(target.ActualHeight);
            };
            grip.DragDelta += (_, _) =>
            {
                if (!tracking || !GetCursorPos(out var current))
                    return;
                var delta = VisualTreeHelper.GetDpi(this);
                var movement = new Vector(current.X - origin.X, current.Y - origin.Y);
                resize(width, height, (int)Math.Round(movement.X / delta.DpiScaleX),
                    (int)Math.Round(movement.Y / delta.DpiScaleY));
                SizePopup();
                ResizeArticle();
                changed(options);
            };
            return grip;
        }

        var popup = Grip("ResizePopup", panel, (w, h, dx, dy) =>
        {
            options.Width = Math.Clamp(w + (LeftCorner ? dx : -dx), 310, 620);
            options.Height = Math.Clamp(h + (TopCorner ? dy : -dy), 160, 480);
        });
        int initialWidth = 0, initialHeight = 0;
        var image = Grip("ResizeImage", ThumbnailFrame, (w, h, dx, dy) =>
        {
            options.ImageWidth = dx == 0 ? initialWidth : Math.Clamp(w + dx, 1, (int)ImageWidthLimit(ArticleContent.ActualWidth));
            options.ImageHeight = dy == 0 ? initialHeight : Math.Clamp(h + dy, 1, (int)ArticleContent.ActualHeight);
        });
        image.DragStarted += (_, _) => (initialWidth, initialHeight) = (options.ImageWidth, options.ImageHeight);
        var text = Grip("ResizeText", ArticleScroll, (w, h, dx, dy) =>
        {
            options.TextWidth = dx == 0 ? initialWidth
                : Math.Clamp(w + (LeftCorner ? dx : -dx), 80, (int)TextWidthLimit(ArticleContent.ActualWidth));
            options.TextHeight = dy == 0 ? initialHeight : Math.Clamp(h + dy, 30, (int)ArticleContent.ActualHeight);
        });
        text.DragStarted += (_, _) => (initialWidth, initialHeight) = (options.TextWidth, options.TextHeight);
        var startOffset = 0;
        var move = Grip("VerticalOffset", PopupHeader, (_, _, _, dy) =>
        {
            var maximum = (int)Math.Max(0, SystemParameters.WorkArea.Height - Height - 28);
            options.VerticalOffset = Math.Clamp(startOffset + (TopCorner ? dy : -dy), 0, maximum);
        });
        move.DragStarted += (_, _) => startOffset = (int)Math.Round(TopCorner
            ? Top - SystemParameters.WorkArea.Top - 14 : SystemParameters.WorkArea.Bottom - Height - Top - 14);
        move.Cursor = Cursors.SizeNS;
        move.Template = (ControlTemplate)FindResource("MoveGrip");

        void Place(Thumb grip, FrameworkElement target, bool left, bool top)
        {
            grip.Visibility = target.Visibility;
            if (!target.IsVisible)
                return;
            var point = target.TranslatePoint(new Point(), handles);
            if (grip.Tag is Border { Parent: not null } outline)
            {
                Canvas.SetLeft(outline, point.X - 1);
                Canvas.SetTop(outline, point.Y - 1);
                outline.Width = target.ActualWidth + 2;
                outline.Height = target.ActualHeight + 2;
            }
            Canvas.SetLeft(grip, point.X + (left ? 0 : target.ActualWidth - grip.Width));
            Canvas.SetTop(grip, point.Y + (top ? 0 : target.ActualHeight - grip.Height));
            grip.Cursor = left == top ? Cursors.SizeNWSE : Cursors.SizeNESW;
        }

        void ArrangeHandles(object? sender, EventArgs args)
        {
            if (!IsVisible)
                return;
            Place(popup, panel, !LeftCorner, !TopCorner);
            Place(image, ThumbnailFrame, false, false);
            Place(text, ArticleScroll, !LeftCorner, false);
            var header = SourceIcon.TranslatePoint(new Point(), handles);
            Canvas.SetLeft(move, header.X);
            Canvas.SetTop(move, header.Y);
            move.Width = SourceName.TranslatePoint(new Point(SourceName.ActualWidth, 0), handles).X - header.X;
            move.Height = SourceIcon.ActualHeight;
        }
        LayoutUpdated += ArrangeHandles;
        Closed += (_, _) => LayoutUpdated -= ArrangeHandles;
    }
}
