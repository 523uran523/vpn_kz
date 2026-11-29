using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace KzVpn
{
    // Shared palette and primitives for Windows and Android clients: deep navy
    // canvas, gradient cards with 1px borders, tracked caps labels and flat icons.
    internal static class Ui
    {
        internal static SolidColorBrush Brush(string hex)
        {
            var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            brush.Freeze();
            return brush;
        }
        internal static readonly Brush Ink = Brush("#E7EEF8"), Muted = Brush("#7C93B1"), Sub = Brush("#9FB2CC"),
            Green = Brush("#34D399"), Red = Brush("#FF737B"), Line = Brush("#2A3D58"),
            Blue = Brush("#4C8DFF"), Purple = Brush("#8B5CF6"), Orange = Brush("#F59E0B");
        internal static BitmapSource Icon;
        internal static LinearGradientBrush Gradient(string top, string bottom)
        {
            var gradient = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(top), (Color)ColorConverter.ConvertFromString(bottom), 90);
            gradient.Freeze();
            return gradient;
        }
        internal static void LoadResources()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KzTheme.xaml"))
                Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream));
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KzIcon.ico"))
            { var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); Icon = decoder.Frames[decoder.Frames.Count - 1]; Icon.Freeze(); }
        }
        internal static TextBlock Text(string value, double size, Brush color)
        { return new TextBlock { Text = value, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap }; }
        internal static TextBlock Label(string value)
        {
            var text = Text(value, 10.5, Muted); text.FontWeight = FontWeights.SemiBold;
            text.Typography.Capitals = FontCapitals.AllSmallCaps;
            return text;
        }
        internal static Button Button(object content, string label, RoutedEventHandler click)
        {
            var button = new Button { Content = content, ToolTip = label };
            AutomationProperties.SetName(button, label); if (click != null) button.Click += click; return button;
        }
        internal static Button Primary(object content, string label, RoutedEventHandler click)
        {
            var button = Button(content, label, click); button.Style = (Style)Application.Current.FindResource("PrimaryButton"); return button;
        }
        internal static FrameworkElement Power(double size, Brush stroke, bool claude)
        {
            var canvas = new Canvas { Width = 32, Height = 32 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(claude ? "M 9 4 A 13 13 0 1 0 23 4" : "M 8 5 A 13 13 0 1 0 24 5"), Stroke = stroke, StrokeThickness = claude ? 1.65 : 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(claude ? "M 16 1 L 16 9" : "M 16 1 L 16 15"), Stroke = stroke, StrokeThickness = claude ? 1.65 : 2.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
            if (claude)
                for (int i = 0; i < 6; i++)
                {
                    double a = Math.PI * i / 6;
                    canvas.Children.Add(new Line { X1 = 16 - Math.Cos(a) * 6, Y1 = 20 - Math.Sin(a) * 6, X2 = 16 + Math.Cos(a) * 6, Y2 = 20 + Math.Sin(a) * 6, Stroke = stroke, StrokeThickness = 1.45, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                }
            return new Viewbox { Width = size, Height = size, Child = canvas };
        }
        internal static Border Card(UIElement content, double padding)
        {
            return new Border { Background = Gradient("#17263D", "#0D182A"), BorderBrush = Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(18), Padding = new Thickness(padding), Child = content };
        }
        internal static Border LineCard(UIElement content, double padding)
        {
            return new Border { Background = Gradient("#14243A", "#0F1B2E"), BorderBrush = Brush("#24344E"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(padding), Child = content };
        }
        internal static Border Badge(Brush accent, string hint, string path)
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse(path), Stroke = Brushes.White, StrokeThickness = 1.9, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
            var circle = new Ellipse { Width = 40, Height = 40, Fill = accent, Opacity = 0.95 };
            var grid = new Grid { Width = 40, Height = 40 }; grid.Children.Add(circle); grid.Children.Add(new Viewbox { Width = 19, Height = 19, Child = canvas, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
            AutomationProperties.SetHelpText(grid, hint);
            return new Border { Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Child = grid, ToolTip = hint };
        }
        // Android-style full-width action button: 48 px, gradient fill, rounded.
        internal static Button Action(object content, string label, RoutedEventHandler click, string top, string bottom, string border)
        {
            var button = Primary(content, label, click);
            button.Height = 48; button.Margin = new Thickness(0, 0, 0, 10); button.FontSize = 13.5;
            button.FontWeight = FontWeights.SemiBold; button.Background = Gradient(top, bottom);
            button.BorderBrush = Brush(border); button.BorderThickness = new Thickness(1);
            return button;
        }
        internal static Button Action(object content, string label, RoutedEventHandler click)
        { return Action(content, label, click, "#4C8DFF", "#2563EB", "#4C8DFF"); }
        internal static Button QuietAction(object content, string label, RoutedEventHandler click)
        {
            var button = Button(content, label, click);
            button.Height = 46; button.Margin = new Thickness(0, 0, 0, 10); button.FontSize = 13;
            return button;
        }
        internal static TextBlock Section(string value)
        { var text = Label(value); text.Margin = new Thickness(2, 22, 0, 9); return text; }
        internal static FrameworkElement Chevron()
        {
            var canvas = new Canvas { Width = 10, Height = 16 };
            canvas.Children.Add(new System.Windows.Shapes.Path { Data = Geometry.Parse("M 1 1 L 8 8 L 1 15"), Stroke = Muted, StrokeThickness = 1.8, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round });
            return new Viewbox { Width = 9, Height = 15, Child = canvas, VerticalAlignment = VerticalAlignment.Center };
        }
        // One settings card row: round icon, title, subtitle and a trailing control.
        internal static Button Row(string icon, Brush accent, string title, string subtitle, UIElement trailing, string label, RoutedEventHandler click)
        { return Row(icon, accent, title, String.IsNullOrEmpty(subtitle) ? null : Text(subtitle, 11.5, Muted), trailing, label, click); }
        internal static Button Row(string icon, Brush accent, string title, UIElement subtitle, UIElement trailing, string label, RoutedEventHandler click)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            // Keep the badge at its native 40 px: shrinking the border used to clip the icon.
            var badge = Badge(accent, title, icon);
            badge.VerticalAlignment = VerticalAlignment.Center; grid.Children.Add(badge);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(13, 0, 10, 0) };
            var heading = Text(title, 14, Ink); heading.FontWeight = FontWeights.SemiBold; text.Children.Add(heading);
            if (subtitle != null)
            {
                var subtitleElement = subtitle as FrameworkElement;
                if (subtitleElement != null) { subtitleElement.VerticalAlignment = VerticalAlignment.Center; subtitleElement.Margin = new Thickness(0, 3, 0, 0); }
                text.Children.Add(subtitle);
            }
            Grid.SetColumn(text, 1); grid.Children.Add(text);
            var tail = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (trailing != null)
            {
                var trailingElement = trailing as FrameworkElement;
                if (trailingElement != null) trailingElement.VerticalAlignment = VerticalAlignment.Center;
                tail.Children.Add(trailing);
            }
            var arrow = Chevron(); arrow.Margin = new Thickness(trailing == null ? 0 : 12, 0, 0, 0); tail.Children.Add(arrow);
            Grid.SetColumn(tail, 2); grid.Children.Add(tail);
            var card = Card(grid, 14);
            var button = Button(card, label, click);
            button.Style = (Style)Application.Current.FindResource("RowButton");
            button.Margin = new Thickness(0, 0, 0, 10); button.Padding = new Thickness(0);
            return button;
        }
        internal static TextBox Field(Window owner, Panel parent, string label, string value, string filter)
        {
            var group = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            group.Children.Add(Text(label, 11.5, Sub));
            var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40) });
            var text = new TextBox { Text = value ?? "", Margin = new Thickness(0, 0, 7, 0), VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(11, 7, 11, 7) };
            AutomationProperties.SetName(text, label); row.Children.Add(text);
            var pick = Button("…", "Выбрать файл: " + label, delegate
            { var dialog = new OpenFileDialog { Title = label, Filter = filter, CheckFileExists = true, Multiselect = false }; if (dialog.ShowDialog(owner) == true) text.Text = dialog.FileName; });
            pick.Padding = new Thickness(0); Grid.SetColumn(pick, 1); row.Children.Add(pick); group.Children.Add(row);
            // The status line only appears when it says something useful: one line saved per found file.
            var status = Text("", 10, Muted); status.Margin = new Thickness(0, 4, 0, 0);
            Action update = delegate
            {
                bool found = PathRules.Found(text.Text);
                bool blank = String.IsNullOrWhiteSpace(text.Text);
                status.Text = blank ? "Не выбран" : found ? "" : "●  Файл не найден";
                status.Foreground = found ? Green : Muted;
                status.Visibility = blank || !found ? Visibility.Visible : Visibility.Collapsed;
                text.ToolTip = text.Text;
            };
            text.TextChanged += delegate { update(); }; update(); group.Children.Add(status); parent.Children.Add(group);
            return text;
        }
        internal static void OpenLink(Window owner, string url)
        {
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { Notice.Show(owner, "Ссылка не открылась", "Откройте официальный адрес вручную:\n" + url, false); }
        }
        internal static Button Link(Window owner, string title, string url)
        { return Button(title, url, delegate { OpenLink(owner, url); }); }
        internal static void WritePng(FrameworkElement view, string path, double width, double height)
        {
            view.Measure(new Size(width, height)); view.Arrange(new Rect(0, 0, width, height)); view.UpdateLayout();
            var bitmap = new RenderTargetBitmap((int)(width * 2), (int)(height * 2), 192, 192, PixelFormats.Pbgra32); bitmap.Render(view);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap)); using (var stream = File.Create(path)) encoder.Save(stream);
        }
    }

    internal class Shell : Window
    {
        internal readonly Grid Body = new Grid();
        internal readonly Border Surface;
        internal Shell(string title, double width, double height, bool minimize)
        {
            Title = title; Width = width; Height = height; MaxWidth = SystemParameters.WorkArea.Width; MaxHeight = SystemParameters.WorkArea.Height;
            FontFamily = new FontFamily("Segoe UI"); FontSize = 13; Foreground = Ui.Ink; Background = Brushes.Transparent; Icon = Ui.Icon;
            WindowStyle = WindowStyle.None; AllowsTransparency = true; ResizeMode = ResizeMode.NoResize; WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Surface = new Border { CornerRadius = new CornerRadius(22), Background = Ui.Brush("#0C1423"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1), SnapsToDevicePixels = true };
            var root = new Grid(); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) }); root.RowDefinitions.Add(new RowDefinition());
            var top = new Grid { Margin = new Thickness(18, 0, 8, 0) }; top.ColumnDefinitions.Add(new ColumnDefinition()); top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new Image { Source = Ui.Icon, Width = 18, Height = 18, Margin = new Thickness(0, 0, 8, 0) });
            titleRow.Children.Add(Ui.Text(title, 11, Ui.Muted)); top.Children.Add(titleRow);
            top.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left && (e.OriginalSource is TextBlock || e.OriginalSource == top)) { try { DragMove(); } catch { } } };
            var chrome = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(chrome, 1);
            if (minimize) { var min = Ui.Button("−", "Свернуть — VPN продолжит работу", delegate { WindowState = WindowState.Minimized; }); StyleChrome(min); chrome.Children.Add(min); }
            var close = Ui.Button("×", "Закрыть", delegate { Close(); }); close.FontSize = 20; StyleChrome(close); chrome.Children.Add(close);
            top.Children.Add(chrome); root.Children.Add(top); Grid.SetRow(Body, 1); root.Children.Add(Body); Surface.Child = root; Content = Surface;
        }
        private static void StyleChrome(Button button)
        {
            button.Width = 32; button.Height = 28; button.Padding = new Thickness(0);
            button.Background = Brushes.Transparent; button.BorderThickness = new Thickness(0); button.Foreground = Ui.Muted;
        }
    }

    internal sealed class Notice : Shell
    {
        private Notice(Window owner, string title, string message, bool confirm, bool danger) : base("KZ VPN", 400, 290, false)
        {
            Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
            var panel = new StackPanel { Margin = new Thickness(24, 10, 24, 20) };
            var heading = Ui.Text(title, 19, danger ? Ui.Red : Ui.Ink); heading.FontWeight = FontWeights.SemiBold; panel.Children.Add(heading);
            var text = Ui.Text(message, 13, Ui.Sub); text.Margin = new Thickness(0, 14, 0, 20); panel.Children.Add(text);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (confirm) { var cancel = Ui.Button("Отмена", "Отмена", delegate { DialogResult = false; }); cancel.Margin = new Thickness(0, 0, 8, 0); actions.Children.Add(cancel); }
            var yes = Ui.Primary(confirm ? "Да, продолжить" : "Понятно", confirm ? "Подтвердить" : "Закрыть сообщение", delegate { DialogResult = true; });
            actions.Children.Add(yes); panel.Children.Add(actions);
            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        internal static bool Show(Window owner, string title, string message, bool confirm, bool danger = false)
        { return new Notice(owner, title, message, confirm, danger).ShowDialog() == true; }
    }

    // Small Android-style switch used by the settings row.
    internal sealed class MiniToggle : Control
    {
        private static readonly DependencyProperty IsOnProperty = DependencyProperty.Register("IsOn", typeof(bool), typeof(MiniToggle),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));
        private bool hover;
        internal event EventHandler Changed;
        internal MiniToggle()
        {
            Width = 52; Height = 30; Cursor = Cursors.Hand; Focusable = true; SnapsToDevicePixels = true;
            AutomationProperties.SetName(this, "Следить за Claude");
            AutomationProperties.SetHelpText(this, "Переключатель слежения за Claude");
            IsEnabledChanged += delegate { InvalidateVisual(); };
        }
        internal bool IsOn
        {
            get { return (bool)GetValue(IsOnProperty); }
            set { if ((bool)GetValue(IsOnProperty) == value) return; SetValue(IsOnProperty, value); var handler = Changed; if (handler != null) handler(this, EventArgs.Empty); }
        }
        // Used to revert a cancelled confirmation without firing Changed again.
        internal void SetSilently(bool value) { SetValue(IsOnProperty, value); InvalidateVisual(); }
        protected override void OnMouseEnter(MouseEventArgs e) { base.OnMouseEnter(e); hover = true; InvalidateVisual(); }
        protected override void OnMouseLeave(MouseEventArgs e) { base.OnMouseLeave(e); hover = false; InvalidateVisual(); }
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e); if (!IsEnabled) return;
            Focus(); e.Handled = true; IsOn = !IsOn;
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (!IsEnabled) return;
            if (e.Key == Key.Space || e.Key == Key.Enter) { IsOn = !IsOn; e.Handled = true; }
        }
        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight; if (w <= 0 || h <= 0) return;
            if (!IsEnabled) dc.PushOpacity(0.45);
            double radius = h / 2;
            var stroke = new Pen(new SolidColorBrush(hover && IsEnabled ? Color.FromRgb(0x3C, 0x54, 0x78) : Color.FromRgb(0x2A, 0x3D, 0x58)), 1);
            Brush track = IsOn ? (Brush)Ui.Gradient("#34D399", "#0E9F6E") : Ui.Brush("#17263D");
            dc.DrawRoundedRectangle(track, stroke, new Rect(0.5, 0.5, w - 1, h - 1), radius, radius);
            double knob = h - 8, x = IsOn ? w - knob - 4 : 4;
            dc.DrawEllipse(IsOn ? Brushes.White : Ui.Brush("#9FB2CC"), null, new Point(x + knob / 2, h / 2), knob / 2, knob / 2);
            if (!IsEnabled) dc.Pop();
        }
    }
}
