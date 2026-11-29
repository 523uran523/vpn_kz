using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace KzVpn
{
    // Settings screen in the Android 0.1.7 style: a single symmetric column of card
    // rows. File paths and VK tests live in their own windows, not here.
    internal sealed class SettingsWindow : Shell
    {
        internal Settings Result;
        private readonly Settings original;
        private readonly bool preview;
        private readonly TextBlock hint, watchDetail, connectionDetail;
        private readonly Button save, watchRow, connectionRow;
        private readonly MiniToggle watchToggle;
        private bool suppressWatch;
        private readonly DispatcherTimer timer;

        internal SettingsWindow(Settings settings, bool readOnly) : base("Настройки", 460, 520, false)
        {
            original = settings.Copy(); preview = readOnly;

            var root = new Grid { Margin = new Thickness(24, 8, 24, 22) };
            root.RowDefinitions.Add(new RowDefinition());
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var main = new StackPanel();
            main.Children.Add(Ui.Section("Настройки"));
            connectionDetail = Ui.Text(ConnectionDetail(), 11.5, Ui.Muted);
            connectionRow = Ui.Row("M 12 3 L 21 8 L 21 16 L 12 21 L 3 16 L 3 8 Z", Ui.Blue, "Подключение",
                connectionDetail, (UIElement)null, "Открыть настройку подключения", OpenConnection);
            main.Children.Add(connectionRow);

            watchToggle = new MiniToggle { IsOn = original.ClaudeWatch, VerticalAlignment = VerticalAlignment.Center };
            watchToggle.Changed += delegate { WatchChanged(); };
            watchDetail = Ui.Text(WatchDetail(), 11.5, Ui.Muted);
            watchRow = Ui.Row("M 9 4 A 13 13 0 1 0 23 4 M 16 1 L 16 9", Ui.Purple, "Следить за Claude",
                watchDetail, watchToggle, "Следить за Claude", delegate { watchToggle.IsOn = !watchToggle.IsOn; });
            main.Children.Add(watchRow);

            main.Children.Add(Ui.Row("M 12 3 A 9 9 0 1 0 12 21 A 9 9 0 1 0 12 3 M 12 8 L 12 12 L 15 14", Ui.Green, "Проверка сети",
                "DNS, TCP, TLS, UDP, скорость и тесты VK", (UIElement)null, "Открыть проверку сети", OpenBench));

            var note = Ui.Text("Пути к программам и профилям, регистрация устройства и тесты VK открываются из этих строк. Настройки сервера приложение не меняет.", 11, Ui.Muted);
            note.Margin = new Thickness(2, 8, 2, 0); main.Children.Add(note);

            var scroll = new ScrollViewer { Content = main, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            Grid.SetRow(scroll, 0); root.Children.Add(scroll);

            var footer = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
            hint = Ui.Text("", 11, Ui.Muted); hint.Margin = new Thickness(0, 0, 0, 8); footer.Children.Add(hint);
            footer.Children.Add(Ui.Text("Версия " + ReleaseInfo.Version, 10, Ui.Muted));
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var close = Ui.Button("Закрыть", "Закрыть настройки", delegate { Close(); }); close.Margin = new Thickness(0, 0, 8, 0); buttons.Children.Add(close);
            save = Ui.Primary("Сохранить настройки", "Сохранить параметры слежения и путей", Save); buttons.Children.Add(save);
            footer.Children.Add(buttons); Grid.SetRow(footer, 1); root.Children.Add(footer);
            Body.Children.Add(root);

            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; timer.Tick += delegate { Guard(); };
            Loaded += delegate { Guard(); timer.Start(); }; Closed += delegate { timer.Stop(); };
            Guard();
        }

        private string ConnectionDetail()
        {
            return EnrollClient.HasProfiles ? "Устройство зарегистрировано · пути к программам" : "Ключ, регистрация и пути к программам";
        }

        private string WatchDetail()
        {
            if (preview) return "В просмотре ничего не меняется";
            return original.ClaudeWatch ? "Кнопка Claude показана на главном экране" : "Слежение выключено · кнопка скрыта с главного экрана";
        }

        private void WatchChanged()
        {
            if (suppressWatch) return;
            bool wanted = watchToggle.IsOn;
            if (preview)
            {
                suppressWatch = true; watchToggle.SetSilently(original.ClaudeWatch); suppressWatch = false;
                return;
            }
            if (!wanted && !Notice.Show(this, "Выключить слежение за Claude?",
                "Claude больше не будет ограничиваться этим приложением, а кнопка Claude скроется с главного экрана. Уже установленные правила блокировки не удаляются.", true, true))
            { suppressWatch = true; watchToggle.SetSilently(true); suppressWatch = false; return; }
            original.ClaudeWatch = wanted;
            try { original.Save(Settings.StorePath); }
            catch { Notice.Show(this, "Не удалось сохранить", "Проверьте права на локальную папку настроек.", false); }
            // Applies the option immediately: off stops the watch, on restarts it.
            ClaudeProtection.Start(original);
            watchDetail.Text = WatchDetail();
            AutomationProperties.SetName(watchRow, "Следить за Claude: " + (wanted ? "включено" : "выключено"));
            Guard();
        }

        private void OpenConnection(object sender, RoutedEventArgs e)
        {
            if (preview) { Notice.Show(this, "Режим просмотра", "Регистрация устройства в просмотре не выполняется.", false); return; }
            var dialog = new ConnectionWindow(original, false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            dialog.ShowDialog();
            if (dialog.Result != null) { original.Engine = dialog.Result.Engine; original.StandardConfig = dialog.Result.StandardConfig; original.TurnClient = dialog.Result.TurnClient; original.VkConfig = dialog.Result.VkConfig; }
            connectionDetail.Text = ConnectionDetail(); Guard();
        }

        private void OpenBench(object sender, RoutedEventArgs e)
        {
            if (preview) { Notice.Show(this, "Режим просмотра", "Живые сетевые проверки в просмотре не запускаются.", false); return; }
            var state = Probe.Read(original.Engine);
            if (VkRuntime.Engaged || VkRuntime.Busy || state.State != Tunnel.Off)
            {
                Notice.Show(this, "Сначала отключите VPN", "Проверка измеряет только прямой канал до сервера. Она доступна, когда обычный VPN выключен, а VK не запускается и не восстанавливается. Приложение ничего не отключает автоматически.", false);
                return;
            }
            if (!Notice.Show(this, "Запустить проверку сети?",
                "Будут выполнены запросы к серверу: DNS, TCP 443, TLS 443, UDP 56001, шесть пингов, скачивание 1 МБ и отправка 256 КБ. Туннель, firewall и DNS не меняются.", true)) return;
            var dialog = new BenchWindow(original, false) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            dialog.ShowDialog();
        }

        private void Guard()
        {
            bool vk = !preview && (VkRuntime.Engaged || VkRuntime.Busy);
            bool allowed = !preview && !vk && Probe.CanChangeSettings(Probe.Read(original.Engine));
            save.IsEnabled = allowed;
            watchToggle.IsEnabled = allowed;
            hint.Text = preview ? "Режим просмотра: ничего не сохраняется и не запускается."
                : allowed ? "Настройки сохраняются только на этом компьютере. Настройки сервера не меняются."
                : "Сохранение доступно после остановки VPN и завершения Claude. Просмотр и выбор файлов доступны.";
        }

        private void Save(object sender, RoutedEventArgs e)
        {
            if (preview || VkRuntime.Engaged || VkRuntime.Busy || !Probe.CanChangeSettings(Probe.Read(original.Engine))) { Guard(); return; }
            var next = original.Copy();
            next.VkConnections = 4; next.VkUdp = false;
            string error = PathRules.Validate(next);
            if (error == null && !Helper.TrustedEngine(next.Engine)) error = Helper.Error(18);
            if (error != null) { Notice.Show(this, "Проверьте файлы", error, false); return; }
            try { next.Save(Settings.StorePath); Result = next; DialogResult = true; }
            catch { Notice.Show(this, "Не удалось сохранить", "Проверьте права на локальную папку настроек. Текущий профиль не изменён.", false); }
        }
    }

    internal static class UiTextLayout
    {
        internal static TextBlock Below(this TextBlock text, double top, double bottom)
        { text.Margin = new Thickness(0, top, 0, bottom); return text; }
        internal static TextBlock Bold(this TextBlock text) { text.FontWeight = FontWeights.SemiBold; return text; }
    }
}
