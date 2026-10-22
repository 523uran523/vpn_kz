using System;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KzVpn
{
    internal sealed class ModeSwitch : Control
    {
        private static readonly string[] Labels = { "KZ", "VK" };
        private static readonly Color TrackTop = Color.FromRgb(0x0D, 0x18, 0x2A);
        private static readonly Color TrackBottom = Color.FromRgb(0x17, 0x26, 0x3D);
        private static readonly Color TrackStroke = Color.FromRgb(0x2A, 0x3D, 0x58);
        private static readonly Color TrackStrokeHover = Color.FromRgb(0x3C, 0x54, 0x78);
        private static readonly Color TextIdle = Color.FromRgb(0x8F, 0xA6, 0xC4);
        private static readonly Color VkTop = Color.FromRgb(0x4C, 0x8D, 0xFF);
        private static readonly Color VkBottom = Color.FromRgb(0x25, 0x63, 0xEB);
        private static readonly Color KzTop = Color.FromRgb(0x34, 0xD3, 0x99);
        private static readonly Color KzBottom = Color.FromRgb(0x0E, 0x9F, 0x6E);

        private static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
            "Progress", typeof(double), typeof(ModeSwitch),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsRender));

        private int selected;
        private bool hover;

        internal ModeSwitch()
        {
            Height = 44;
            Cursor = Cursors.Hand;
            Focusable = true;
            SnapsToDevicePixels = true;
            AutomationProperties.SetName(this, "Режим: KZ");
            AutomationProperties.SetHelpText(this, "Переключение между KZ и VK");
            IsEnabledChanged += delegate { InvalidateVisual(); };
        }

        internal event SelectionChangedEventHandler SelectionChanged;

        private double Progress
        {
            get { return (double)GetValue(ProgressProperty); }
            set { SetValue(ProgressProperty, value); }
        }

        internal int SelectedIndex
        {
            get { return selected; }
            set
            {
                if (value < 0 || value > 1 || value == selected) return;
                selected = value;
                AutomationProperties.SetName(this, "Режим: " + Labels[value]);
                if (IsLoaded)
                {
                    var animation = new DoubleAnimation(Progress, value, new Duration(TimeSpan.FromMilliseconds(220)))
                    {
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                    };
                    BeginAnimation(ProgressProperty, animation);
                }
                else
                {
                    BeginAnimation(ProgressProperty, null);
                    Progress = value;
                }
                var handler = SelectionChanged;
                if (handler != null)
                    handler(this, new SelectionChangedEventArgs(Selector.SelectionChangedEvent, new object[0], new object[0]));
            }
        }

        protected override void OnMouseEnter(MouseEventArgs e)
        {
            base.OnMouseEnter(e);
            hover = true;
            InvalidateVisual();
        }

        protected override void OnMouseLeave(MouseEventArgs e)
        {
            base.OnMouseLeave(e);
            hover = false;
            InvalidateVisual();
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            if (!IsEnabled) return;
            Focus();
            int index = e.GetPosition(this).X < ActualWidth / 2 ? 0 : 1;
            e.Handled = true;
            if (index != selected) SelectedIndex = index;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (!IsEnabled) return;
            if (e.Key == Key.Left || e.Key == Key.Up) { SelectedIndex = 0; e.Handled = true; }
            else if (e.Key == Key.Right || e.Key == Key.Down) { SelectedIndex = 1; e.Handled = true; }
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            if (w <= 0 || h <= 0) return;
            if (!IsEnabled) dc.PushOpacity(0.45);

            double pad = 4;
            double radius = Math.Min(h / 2 - 1, 22);
            var track = new Rect(0.5, 0.5, w - 1, h - 1);
            var trackBrush = new LinearGradientBrush(TrackTop, TrackBottom, 90);
            var stroke = new Pen(new SolidColorBrush(hover && IsEnabled ? TrackStrokeHover : TrackStroke), 1);
            dc.DrawRoundedRectangle(trackBrush, stroke, track, radius, radius);

            double segment = (w - pad * 2) / 2;
            double left = pad + Progress * segment;
            var thumb = new Rect(left + 1.5, pad + 1.5, segment - 3, h - (pad + 1.5) * 2);
            var thumbTop = Lerp(KzTop, VkTop, Progress);
            var thumbBottom = Lerp(KzBottom, VkBottom, Progress);
            dc.DrawRoundedRectangle(
                new LinearGradientBrush(thumbTop, thumbBottom, 90), null, thumb,
                Math.Min((h - pad * 2) / 2 - 1.5, 18), Math.Min((h - pad * 2) / 2 - 1.5, 18));

            for (int i = 0; i < 2; i++)
            {
                double emphasis = 1 - Math.Min(1, Math.Abs(Progress - i));
                var color = Lerp(TextIdle, Colors.White, emphasis);
                var typeface = new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal,
                    emphasis > 0.5 ? FontWeights.SemiBold : FontWeights.Normal, FontStretches.Normal);
                var text = new FormattedText(Labels[i], CultureInfo.GetCultureInfo("ru-RU"),
                    FlowDirection.LeftToRight, typeface, 13, new SolidColorBrush(color),
                    VisualTreeHelper.GetDpi(this).PixelsPerDip);
                double centerX = pad + segment * (i + 0.5);
                dc.DrawText(text, new Point(centerX - text.Width / 2, (h - text.Height) / 2));
            }

            if (!IsEnabled) dc.Pop();
        }

        private static Color Lerp(Color a, Color b, double t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (byte)(a.A + (b.A - a.A) * t),
                (byte)(a.R + (b.R - a.R) * t),
                (byte)(a.G + (b.G - a.G) * t),
                (byte)(a.B + (b.B - a.B) * t));
        }
    }
}
