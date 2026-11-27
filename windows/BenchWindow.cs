using System;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace KzVpn
{
    // Network check window: a parameter/value list, one explicit repeat action and
    // a round log button. VK tests live here too, since they are also network probes.
    // Nothing here touches the tunnel, the firewall or DNS.
    internal sealed class BenchWindow : Shell
    {
        private readonly Settings settings;
        private readonly bool preview;
        private readonly StackPanel rows = new StackPanel();
        private readonly TextBlock stage, error;
        private readonly Button repeat, log, tests;
        private readonly DispatcherTimer timer;
        private Thread worker;
        private bool running;

        internal BenchWindow(Settings current, bool readOnly) : base("Проверка сети", 470, 764, false)
        {
            settings = current; preview = readOnly;
            var panel = new StackPanel { Margin = new Thickness(24, 6, 24, 20) };
            var heading = Ui.Text("Проверка сети", 21, Ui.Ink); heading.FontWeight = FontWeights.SemiBold; panel.Children.Add(heading);
            var intro = Ui.Text("Замер прямого канала до сервера: DNS, TCP 443, TLS 443, UDP 56001, задержка и скорость. Туннель, firewall и DNS не меняются.", 12, Ui.Muted);
            intro.Margin = new Thickness(0, 8, 0, 16); panel.Children.Add(intro);

            panel.Children.Add(Ui.Card(rows, 16));
            stage = Ui.Text("", 11.5, Ui.Sub); stage.Margin = new Thickness(2, 12, 0, 0); panel.Children.Add(stage);
            error = Ui.Text("", 12, Ui.Red); error.Margin = new Thickness(2, 8, 0, 0); error.Visibility = Visibility.Collapsed; panel.Children.Add(error);

            repeat = Ui.Action("Повторить проверку", "Повторить проверку сети", Repeat);
            repeat.Margin = new Thickness(0, 18, 0, 10); panel.Children.Add(repeat);

            var footer = new Grid();
            footer.ColumnDefinitions.Add(new ColumnDefinition()); footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var note = Ui.Text("Журнал хранится только на этом компьютере и не содержит ключей и профилей.", 10.5, Ui.Muted);
            note.VerticalAlignment = VerticalAlignment.Center; footer.Children.Add(note);
            log = Ui.Button(LogIcon(), "Открыть журнал проверки", OpenLog);
            log.Width = 46; log.Height = 46; log.Padding = new Thickness(0); log.Template = RoundTemplate();
            log.Background = Ui.Gradient("#8B5CF6", "#6D28D9"); log.BorderBrush = Ui.Brush("#8B5CF6"); log.BorderThickness = new Thickness(1);
            log.HorizontalAlignment = HorizontalAlignment.Right; Grid.SetColumn(log, 1); footer.Children.Add(log);
            panel.Children.Add(footer);

            var vk = new StackPanel();
            vk.Children.Add(Ui.Text("Тесты VK", 14, Ui.Ink).Bold());
            var vkDetail = Ui.Text("Один запрос через текущее VK-подключение или отдельная проверка, когда полный VK выключен.", 11.5, Ui.Muted);
            vkDetail.Margin = new Thickness(0, 6, 0, 0); vk.Children.Add(vkDetail);
            tests = Ui.Action("Открыть тесты VK", "Открыть тесты VK без переключения обычного VPN", OpenTests);
            tests.Margin = new Thickness(0, 14, 0, 8); vk.Children.Add(tests);
            vk.Children.Add(Ui.Text("Проверка запускается только по вашей кнопке. PASS не подтверждает обход белых списков или защиту от утечек.", 10.5, Ui.Muted));
            var vkCard = Ui.Card(vk, 16); vkCard.Margin = new Thickness(0, 16, 0, 0); panel.Children.Add(vkCard);

            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; timer.Tick += delegate { Guard(); };
            ShowEmpty();
            Loaded += delegate { Guard(); timer.Start(); if (!preview) Start(); };
            Closed += delegate { timer.Stop(); };
            Closing += delegate { running = false; };
            Guard();
        }

        private bool DirectChannelAvailable()
        {
            if (preview || VkRuntime.Engaged || VkRuntime.Busy) return false;
            return Probe.Read(settings.Engine).State == Tunnel.Off;
        }

        private void Guard()
        {
            bool direct = DirectChannelAvailable();
            repeat.IsEnabled = !running && direct;
            tests.IsEnabled = !preview && VkTestWindow.CanOpenTests(VkRuntime.Phase, VkRuntime.Busy);
        }

        private void DirectChannelBlocked()
        {
            stage.Text = "Проверка не запущена";
            error.Text = "Сначала отключите обычный VPN и завершите операции VK. Проверка не меняет соединение автоматически.";
            error.Visibility = Visibility.Visible;
        }

        private void OpenTests(object sender, RoutedEventArgs e)
        {
            if (preview) return;
            if (!VkTestWindow.CanOpenTests(VkRuntime.Phase, VkRuntime.Busy))
            { Notice.Show(this, "Проверка пока недоступна", "Дождитесь завершения операции VK или восстановите его состояние. Проверка не останавливает и не переключает VPN.", false); return; }
            try
            {
                new VkTestWindow(settings, false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false }.ShowDialog();
                Guard();
            }
            catch { Notice.Show(this, "Проверка не открылась", "Используйте отдельный ярлык «KZ VPN — Проверка VK».", false); }
        }

        private static UIElement LogIcon()
        {
            var canvas = new Canvas { Width = 24, Height = 24 };
            canvas.Children.Add(new Path { Data = Geometry.Parse("M 5 4 L 15 4 L 19 8 L 19 20 L 5 20 Z"), Stroke = Brushes.White, StrokeThickness = 1.9, StrokeLineJoin = PenLineJoin.Round });
            canvas.Children.Add(new Path { Data = Geometry.Parse("M 8 11 L 16 11 M 8 15 L 14 15"), Stroke = Brushes.White, StrokeThickness = 1.9, StrokeStartLineCap = PenLineCap.Round });
            return new Viewbox { Width = 18, Height = 18, Child = canvas, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        }

        private static ControlTemplate RoundTemplate()
        {
            var template = new ControlTemplate(typeof(Button));
            var border = new FrameworkElementFactory(typeof(Border));
            border.SetValue(Border.CornerRadiusProperty, new CornerRadius(23));
            border.SetValue(Border.BorderThicknessProperty, new Thickness(1));
            border.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            border.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            var content = new FrameworkElementFactory(typeof(ContentPresenter));
            content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
            content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
            border.AppendChild(content); template.VisualTree = border;
            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true }; hover.Setters.Add(new Setter(OpacityProperty, .9)); template.Triggers.Add(hover);
            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true }; pressed.Setters.Add(new Setter(OpacityProperty, .7)); template.Triggers.Add(pressed);
            var disabled = new Trigger { Property = Button.IsEnabledProperty, Value = false }; disabled.Setters.Add(new Setter(OpacityProperty, .45)); template.Triggers.Add(disabled);
            return template;
        }

        private void ShowEmpty()
        {
            rows.Children.Clear();
            foreach (string[] row in NetworkBench.Rows(new NetworkBench.Result())) Add(row[0], row[1]);
        }

        private void Add(string name, string value)
        {
            var grid = new Grid { Margin = new Thickness(0, 0, 0, 11) };
            grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.Children.Add(Ui.Text(name, 13, Ui.Sub));
            var text = Ui.Text(value, 13, value == "—" ? Ui.Muted : Ui.Ink);
            text.FontWeight = FontWeights.SemiBold; text.HorizontalAlignment = HorizontalAlignment.Right;
            text.TextAlignment = TextAlignment.Right; Grid.SetColumn(text, 1); grid.Children.Add(text);
            rows.Children.Add(grid);
        }

        private void Repeat(object sender, RoutedEventArgs e)
        {
            if (preview) { Notice.Show(this, "Режим просмотра", "Живые сетевые проверки в просмотре не запускаются.", false); return; }
            Start();
        }

        private void Start()
        {
            if (running) return;
            if (!DirectChannelAvailable()) { DirectChannelBlocked(); Guard(); return; }
            running = true; repeat.IsEnabled = false; log.IsEnabled = false;
            error.Visibility = Visibility.Collapsed; stage.Text = "Подготовка…";
            LogStore.Event("bench: start");
            worker = new Thread(delegate ()
            {
                NetworkBench.Result value = NetworkBench.Run(delegate(string text) { Dispatcher.BeginInvoke((Action)delegate { if (running) stage.Text = text; }); });
                Dispatcher.BeginInvoke((Action)delegate { Finish(value); });
            });
            worker.IsBackground = true; worker.SetApartmentState(ApartmentState.STA); worker.Start();
        }

        private void Finish(NetworkBench.Result value)
        {
            running = false; repeat.IsEnabled = true; log.IsEnabled = true;
            rows.Children.Clear();
            foreach (string[] row in NetworkBench.Rows(value)) Add(row[0], row[1]);
            stage.Text = value.Complete
                ? "Пингов: " + value.PingOk + " из " + value.PingTotal + " · " + DateTime.Now.ToString("HH:mm:ss")
                : "Проверка прервана";
            LogStore.Event(value.Complete ? "bench: complete rtt=" + value.RttMs + " down=" + value.DownBps + " up=" + value.UpBps : "bench: failed " + value.Error);
            if (!value.Complete) { error.Text = NetworkBench.Message(value.Error); error.Visibility = Visibility.Visible; }
        }

        private void OpenLog(object sender, RoutedEventArgs e)
        {
            if (preview) return;
            var dialog = new LogWindow(LogStore.Recent(400));
            dialog.Owner = this; dialog.WindowStartupLocation = WindowStartupLocation.CenterOwner; dialog.ShowInTaskbar = false;
            dialog.ShowDialog();
        }
    }

    // Read-only journal view; the file itself stays in %LOCALAPPDATA%\KzVpnControl\logs.
    internal sealed class LogWindow : Shell
    {
        internal LogWindow(string[] lines) : base("Журнал проверки", 560, 560, false)
        {
            var panel = new StackPanel { Margin = new Thickness(24, 6, 24, 22) };
            var heading = Ui.Text("Журнал", 20, Ui.Ink); heading.FontWeight = FontWeights.SemiBold; panel.Children.Add(heading);
            var body = Ui.Text(lines == null || lines.Length == 0 ? "Записей пока нет." : String.Join(Environment.NewLine, lines), 11.5, Ui.Sub);
            body.Margin = new Thickness(0, 10, 0, 14); panel.Children.Add(body);
            panel.Children.Add(Ui.Action("Закрыть", "Закрыть журнал", delegate { Close(); }));
            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }
    }
}
