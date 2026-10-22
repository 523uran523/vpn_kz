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
    internal static class Ui
    {
        internal static SolidColorBrush Brush(string hex) { return new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); }
        internal static readonly Brush Ink = Brush("#F5F5F7"), Muted = Brush("#A0A3AD"), Green = Brush("#58D58D"), Red = Brush("#FF737B"), Line = Brush("#383A42");
        internal static BitmapSource Icon;
        internal static void LoadResources()
        {
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KzTheme.xaml"))
                Application.Current.Resources.MergedDictionaries.Add((ResourceDictionary)System.Windows.Markup.XamlReader.Load(stream));
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KzIcon.ico"))
            { var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); Icon = decoder.Frames[decoder.Frames.Count - 1]; Icon.Freeze(); }
        }
        internal static TextBlock Text(string value, double size, Brush color)
        { return new TextBlock { Text = value, FontSize = size, Foreground = color, TextWrapping = TextWrapping.Wrap }; }
        internal static Button Button(object content, string label, RoutedEventHandler click)
        {
            var button = new Button { Content = content, ToolTip = label };
            AutomationProperties.SetName(button, label); if (click != null) button.Click += click; return button;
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
        { return new Border { Background = Brush("#24262B"), CornerRadius = new CornerRadius(13), Padding = new Thickness(padding), Child = content }; }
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
            Surface = new Border { CornerRadius = new CornerRadius(21), Background = Ui.Brush("#18191D"), BorderBrush = Ui.Line, BorderThickness = new Thickness(1), SnapsToDevicePixels = true };
            var root = new Grid(); root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) }); root.RowDefinitions.Add(new RowDefinition());
            var top = new Grid { Margin = new Thickness(17, 0, 8, 0) }; top.ColumnDefinitions.Add(new ColumnDefinition()); top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            titleRow.Children.Add(new Image { Source = Ui.Icon, Width = 20, Height = 20, Margin = new Thickness(0, 0, 9, 0) });
            titleRow.Children.Add(Ui.Text(title, 12, Ui.Muted)); top.Children.Add(titleRow);
            top.MouseLeftButtonDown += delegate(object sender, MouseButtonEventArgs e) { if (e.ChangedButton == MouseButton.Left && (e.OriginalSource is TextBlock || e.OriginalSource == top)) { try { DragMove(); } catch { } } };
            var chrome = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(chrome, 1);
            if (minimize) { var min = Ui.Button("−", "Свернуть — VPN продолжит работу", delegate { WindowState = WindowState.Minimized; }); min.Width = 32; min.Height = 29; min.Padding = new Thickness(0); min.Background = Brushes.Transparent; min.BorderThickness = new Thickness(0); chrome.Children.Add(min); }
            var close = Ui.Button("×", "Закрыть", delegate { Close(); }); close.Width = 32; close.Height = 29; close.FontSize = 21; close.Padding = new Thickness(0); close.Background = Brushes.Transparent; close.BorderThickness = new Thickness(0); chrome.Children.Add(close);
            top.Children.Add(chrome); root.Children.Add(top); Grid.SetRow(Body, 1); root.Children.Add(Body); Surface.Child = root; Content = Surface;
        }
    }
    internal sealed class Notice : Shell
    {
        private Notice(Window owner, string title, string message, bool confirm, bool danger) : base("KZ VPN", 390, 280, false)
        {
            Owner = owner; WindowStartupLocation = WindowStartupLocation.CenterOwner; ShowInTaskbar = false;
            var panel = new StackPanel { Margin = new Thickness(24, 12, 24, 20) };
            var heading = Ui.Text(title, 20, danger ? Ui.Red : Ui.Ink); heading.FontWeight = FontWeights.SemiBold; panel.Children.Add(heading);
            panel.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Ui.Muted, Margin = new Thickness(0, 14, 0, 20) });
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            if (confirm) { var cancel = Ui.Button("Отмена", "Отмена", delegate { DialogResult = false; }); cancel.Margin = new Thickness(0, 0, 8, 0); actions.Children.Add(cancel); }
            var yes = Ui.Button(confirm ? "Да, продолжить" : "Понятно", confirm ? "Подтвердить" : "Закрыть сообщение", delegate { DialogResult = true; }); yes.Background = Ui.Brush(danger ? "#713B3E" : "#2367B8"); actions.Children.Add(yes); panel.Children.Add(actions);
            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
        internal static bool Show(Window owner, string title, string message, bool confirm, bool danger = false)
        { return new Notice(owner, title, message, confirm, danger).ShowDialog() == true; }
    }

    internal sealed class SettingsWindow : Shell
    {
        internal Settings Result;
        private readonly Settings original;
        private readonly bool preview;
        private readonly TextBox engine, standard, wireguard, turnClient, vkConfig;
        private readonly TextBlock hint;
        private readonly Button save, testVk;
        private readonly StackPanel ordinary = new StackPanel(), extra = new StackPanel();
        private readonly System.Windows.Threading.DispatcherTimer timer;
        internal SettingsWindow(Settings settings, bool readOnly) : base("Информация и настройка", 640, 650, false)
        {
            original = settings.Copy(); preview = readOnly;
            var root = new Grid { Margin = new Thickness(24, 8, 24, 22) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); root.RowDefinitions.Add(new RowDefinition()); root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var tabs = new Grid { Margin = new Thickness(0, 0, 0, 18) }; tabs.ColumnDefinitions.Add(new ColumnDefinition()); tabs.ColumnDefinitions.Add(new ColumnDefinition());
            var a = Ui.Button("Обычный VPN", "Настройка обычного режима", delegate { ordinary.Visibility = Visibility.Visible; extra.Visibility = Visibility.Collapsed; });
            var b = Ui.Button("VK-подключение", "Настройка VK-подключения и тесты", delegate { ordinary.Visibility = Visibility.Collapsed; extra.Visibility = Visibility.Visible; }); a.Margin = new Thickness(0, 0, 5, 0); b.Margin = new Thickness(5, 0, 0, 0); Grid.SetColumn(b, 1); tabs.Children.Add(a); tabs.Children.Add(b); root.Children.Add(tabs);
            a.Background = Ui.Brush("#34445A");
            a.Click += delegate { a.Background = Ui.Brush("#34445A"); b.Background = Ui.Brush("#2C2E34"); };
            b.Click += delegate { b.Background = Ui.Brush("#34445A"); a.Background = Ui.Brush("#2C2E34"); };
            var pages = new Grid(); pages.Children.Add(ordinary); pages.Children.Add(extra); extra.Visibility = Visibility.Collapsed;
            var scroll = new ScrollViewer { Content = pages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; Grid.SetRow(scroll, 1); root.Children.Add(scroll);
            Heading(ordinary, "Всё для подключения", "Скачайте клиент, распакуйте ZIP и выберите два файла. Готовый профиль получите у владельца VPN.");
            var download = Ui.Link(this, "↓  Скачать sing-box 1.14.1 · Windows x64", "https://github.com/SagerNet/sing-box/releases/download/v1.14.1/sing-box-1.14.1-windows-amd64.zip"); download.HorizontalAlignment = HorizontalAlignment.Left; download.Margin = new Thickness(0, 14, 0, 18); ordinary.Children.Add(download);
            engine = Field(ordinary, "Клиент sing-box.exe", settings.Engine, "Клиент|sing-box.exe");
            standard = Field(ordinary, "Профиль обычного VPN", settings.StandardConfig, "Профиль JSON|*.json");
            var note = new StackPanel(); note.Children.Add(Ui.Text("Один запрос Windows вместо запроса при каждом включении", 13, Ui.Ink)); note.Children.Add(new TextBlock { Text = "Открывайте ярлык KZ VPN с правами администратора. Защита Claude и подтверждение закрытия сохраняются.", TextWrapping = TextWrapping.Wrap, Foreground = Ui.Muted, FontSize = 12, Margin = new Thickness(0, 7, 0, 0) });
            var card = Ui.Card(note, 14); card.Margin = new Thickness(0, 3, 0, 14); ordinary.Children.Add(card);
            ordinary.Children.Add(Ui.Text("Профиль содержит доступ к VPN. Не публикуйте JSON. Программа сохраняет только пути; запуск разрешён для закреплённой рабочей версии клиента.", 11, Ui.Muted));
            Heading(extra, "VK-подключение", "Экспериментальный маршрут через VK с выходом в Казахстане.");
            var links = new WrapPanel { Margin = new Thickness(0, 14, 0, 16) };
            var source = Ui.Link(this, "TURN-проект ↗", "https://github.com/anton48/vk-turn-proxy-ios"); source.Margin = new Thickness(0, 0, 0, 8); links.Children.Add(source); extra.Children.Add(links);
            wireguard = new TextBox { Text = settings.WireGuard ?? "" }; // Legacy path retained, not shown: WireGuard is embedded.
            turnClient = Field(extra, "Клиент TURN", settings.TurnClient, "Программы|*.exe|Все файлы|*.*");
            vkConfig = Field(extra, "Профиль VK", settings.VkConfig, "Профиль sing-box JSON|*.json");
            var connection = Ui.Text("Профиль VK — полный TUN-профиль sing-box, не transport.json. Полный режим включается в главном окне. WireGuard встроен: отдельная установка не нужна. Тест ниже проверит текущий VK, если он включён; иначе доступна отдельная проверка.", 12, Ui.Muted); connection.Margin = new Thickness(0, 0, 0, 18); extra.Children.Add(connection);
            var tests = new StackPanel();
            var tuning = new StackPanel { Margin = new Thickness(0, 0, 0, 18) };
            Heading(tuning, "TCP ×4", "Четыре TCP-соединения с VK. Выбранный рабочий вариант закреплён; экспериментальные режимы убраны из приложения.");
            tuning.Children.Add(Ui.Text("Обычный VPN не изменён. Переключение выполняется в главном окне. Тесты ниже запускаются только по кнопке и не переключают сеть.", 11, Ui.Muted));
            extra.Children.Add(Ui.Card(tuning, 16));
            Heading(tests, "Тесты VK", "Один запрос через текущее VK-подключение или отдельная проверка, когда полный VK выключен.");
            testVk = Ui.Button("Открыть тесты VK", "Открыть тесты VK без переключения обычного VPN", delegate {
                if (preview) return;
                if (!VkTestWindow.CanOpenTests(VkRuntime.Phase, VkRuntime.Busy)) { Notice.Show(this, "Проверка пока недоступна", "Дождитесь завершения операции VK или восстановите его состояние. Проверка не останавливает и не переключает VPN.", false); return; }
                if (VkRuntime.Phase == VkPhase.On)
                {
                    new VkTestWindow(original, false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false }.ShowDialog();
                    Guard(); return;
                }
                try { new VkTestWindow(original, false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false }.ShowDialog(); Guard(); }
                catch { Notice.Show(this, "Проверка не открылась", "Используйте отдельный ярлык «KZ VPN — Проверка VK».", false); }
            });
            testVk.IsEnabled = !preview; testVk.Margin = new Thickness(0, 16, 0, 10); testVk.Background = Ui.Brush("#2367B8"); tests.Children.Add(testVk);
            tests.Children.Add(Ui.Text("Проверка запускается только по вашей кнопке. PASS не подтверждает обход белых списков или защиту от утечек.", 11, Ui.Muted));
            extra.Children.Add(Ui.Card(tests, 16));
            var footer = new StackPanel { Margin = new Thickness(0, 14, 0, 0) }; hint = Ui.Text("", 11, Ui.Muted); hint.Margin = new Thickness(0, 0, 0, 10); footer.Children.Add(hint);
            var version = Ui.Text("Версия " + ReleaseInfo.Version, 10, Ui.Muted); version.Margin = new Thickness(0, 0, 0, 8); footer.Children.Add(version);
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var done = Ui.Button("Закрыть", "Закрыть настройки", delegate { Close(); }); done.Margin = new Thickness(0, 0, 8, 0); buttons.Children.Add(done);
            save = Ui.Button("Сохранить настройки", "Сохранить локальные пути и параметры VK", Save); save.Background = Ui.Brush("#2367B8"); buttons.Children.Add(save); footer.Children.Add(buttons); Grid.SetRow(footer, 2); root.Children.Add(footer); Body.Children.Add(root);
            timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; timer.Tick += delegate { Guard(); }; Loaded += delegate { Guard(); timer.Start(); }; Closed += delegate { timer.Stop(); }; Guard();
        }
        private static void Heading(Panel parent, string title, string description)
        { var heading = Ui.Text(title, 22, Ui.Ink); heading.FontWeight = FontWeights.SemiBold; parent.Children.Add(heading); var sub = Ui.Text(description, 12, Ui.Muted); sub.Margin = new Thickness(0, 8, 0, 0); parent.Children.Add(sub); }
        private TextBox Field(Panel parent, string label, string value, string filter)
        {
            var group = new StackPanel { Margin = new Thickness(0, 0, 0, 14) }; group.Children.Add(Ui.Text(label, 12, Ui.Ink));
            var row = new Grid { Margin = new Thickness(0, 7, 0, 0) }; row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            var text = new TextBox { Text = value ?? "", Margin = new Thickness(0, 0, 7, 0), VerticalContentAlignment = VerticalAlignment.Center }; AutomationProperties.SetName(text, label);
            row.Children.Add(text); var pick = Ui.Button("…", "Выбрать файл: " + label, delegate { var dialog = new OpenFileDialog { Title = label, Filter = filter, CheckFileExists = true, Multiselect = false }; if (dialog.ShowDialog(this) == true) text.Text = dialog.FileName; }); pick.Padding = new Thickness(0); Grid.SetColumn(pick, 1); row.Children.Add(pick); group.Children.Add(row);
            var status = Ui.Text("", 10, Ui.Muted); status.Margin = new Thickness(0, 5, 0, 0);
            Action update = delegate { bool found = PathRules.Found(text.Text); status.Text = String.IsNullOrWhiteSpace(text.Text) ? "Не выбран" : found ? "●  Файл найден" : "●  Файл не найден"; status.Foreground = found ? Ui.Green : Ui.Muted; text.ToolTip = text.Text; }; text.TextChanged += delegate { update(); }; update(); group.Children.Add(status); parent.Children.Add(group); return text;
        }
        private void Guard()
        {
            bool vk = !preview && (VkRuntime.Engaged || VkRuntime.Busy);
            bool allowed = !preview && !vk && Probe.CanChangeSettings(Probe.Read(original.Engine)); save.IsEnabled = allowed;
            testVk.IsEnabled = !preview && VkTestWindow.CanOpenTests(VkRuntime.Phase, VkRuntime.Busy);
            hint.Text = preview ? "Режим просмотра: ничего не сохраняется и не запускается." : allowed ? "Пути сохраняются только на этом компьютере. Настройки сервера не меняются." : "Сохранение доступно после остановки VPN и завершения Claude. Просмотр и выбор файлов доступны.";
        }
        internal Settings CandidatePaths()
        {
            var next = original.Copy(); next.Engine = engine.Text; next.StandardConfig = standard.Text;
            next.WireGuard = wireguard.Text; next.TurnClient = turnClient.Text; next.VkConfig = vkConfig.Text;
            next.VkConnections = 4; next.VkUdp = false; return next;
        }
        private void Save(object sender, RoutedEventArgs e)
        {
            if (preview || VkRuntime.Engaged || VkRuntime.Busy || !Probe.CanChangeSettings(Probe.Read(original.Engine))) { Guard(); return; }
            var next = CandidatePaths();
            string error = PathRules.Validate(next);
            if (error == null && !Helper.TrustedEngine(next.Engine)) error = Helper.Error(18);
            if (error != null) { Notice.Show(this, "Проверьте файлы", error, false); return; }
            if (VkRuntime.Engaged || VkRuntime.Busy || !Probe.CanChangeSettings(Probe.Read(original.Engine))) { Guard(); return; }
            try { next.Save(Settings.StorePath); Result = next; DialogResult = true; }
            catch { Notice.Show(this, "Не удалось сохранить", "Проверьте права на локальную папку настроек. Текущий профиль не изменён.", false); }
        }
    }
}
