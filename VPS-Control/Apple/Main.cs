using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace KzVpn
{
    internal static class Program
    {
        internal static string Self { get { return Assembly.GetExecutingAssembly().Location; } }
        internal static bool Admin { get { return new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator); } }
        [STAThread] private static int Main(string[] args)
        {
            if (args.Length > 0 && (args[0] == "--helper-start" || args[0] == "--helper-stop")) return Helper.Run(args);
            if (args.Length == 2 && args[0] == "--vk-prepare-local")
            {
                // Preparation only: generates a private full profile, then executes check, never run.
                try
                {
                    string error; Settings preparedSettings = Settings.Load(out error);
                    string report = VkRuntime.PrepareOffline(preparedSettings);
                    using (var file = new FileStream(System.IO.Path.GetFullPath(args[1]), FileMode.CreateNew, FileAccess.Write))
                    using (var writer = new StreamWriter(file)) writer.Write(report);
                    return 0;
                }
                catch (Exception e)
                {
                    try { using (var file = new FileStream(System.IO.Path.GetFullPath(args[1]), FileMode.CreateNew, FileAccess.Write))
                        using (var writer = new StreamWriter(file)) writer.Write("FAIL: offline full-profile preparation. " + e.GetType().Name); } catch { }
                    return 22;
                }
            }
            if (args.Length == 2 && args[0] == "--vk-check-local")
            {
                // Offline-only automation entry. No option permits an unattended live VK run.
                try
                {
                    string settingsError; Settings checkSettings = Settings.Load(out settingsError);
                    using (var runner = new VkDiagnosticRunner())
                    {
                        var result = runner.Run(true, checkSettings.Engine, null);
                        using (var file = new FileStream(System.IO.Path.GetFullPath(args[1]), FileMode.CreateNew, FileAccess.Write))
                        using (var writer = new StreamWriter(file)) writer.Write(result.Summary + Environment.NewLine + result.Details);
                        return result.Success ? 0 : 1;
                    }
                }
                catch { return 20; }
            }
            bool vkRender = args.Length == 2 && args[0] == "--render-vk-preview";
            if (args.Length == 1 && args[0] == "--vk-diagnostics" && !Admin)
            {
                // Inspecting persistent WFP policy requires elevation even for a read-only test.
                try { Process.Start(new ProcessStartInfo(Self, "--vk-diagnostics") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Normal }); return 0; }
                catch { return 10; }
            }
            if (vkRender || (args.Length == 1 && args[0] == "--vk-diagnostics"))
            {
                try
                {
                    bool created;
                    using (var mutex = new Mutex(true, vkRender ? "Local\\KzVkPreviewV1" : "Local\\KzVkDiagnosticWindowV1", out created))
                    {
                        if (!created) { MessageBox.Show("Окно проверки VK уже открыто.", "KZ VPN"); return 0; }
                        var application = new Application(); Ui.LoadResources();
                        string settingsError; var settings = Settings.Load(out settingsError);
                        var window = new VkTestWindow(settings, vkRender);
                        if (vkRender)
                        {
                            string folder = System.IO.Path.GetFullPath(args[1]); Directory.CreateDirectory(folder);
                            Ui.WritePng(window.Surface, System.IO.Path.Combine(folder, "kz-vk-test.png"), 500, 560); return 0;
                        }
                        application.Run(window); return 0;
                    }
                }
                catch { MessageBox.Show("Не удалось открыть проверку VK. Обычный VPN не изменён.", "KZ VPN"); return 21; }
            }
            if (args.Length == 1 && args[0] == "--admin" && !Admin)
            {
                try { Process.Start(new ProcessStartInfo(Self) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Normal }); return 0; }
                catch { return 10; }
            }
            bool render = args.Length == 2 && args[0] == "--render-preview", preview = render || (args.Length == 1 && args[0] == "--preview");
            if (args.Length > 0 && !preview && args[0] != "--admin") return 11;
            try
            {
                bool created;
                using (var mutex = new Mutex(true, preview ? "Local\\KzVpnControlPreviewV2" : "Local\\KzVpnControlV2", out created))
                {
                    if (!created)
                    {
                        if (!preview && MessageBox.Show("KZ VPN уже работает. Он не будет остановлен.\n\nОткрыть информацию и тесты этой версии?", "KZ VPN · " + ReleaseInfo.Version, MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                        {
                            var informationApp = new Application(); Ui.LoadResources();
                            VkRuntime.Initialize();
                            string informationError; Settings informationSettings = Settings.Load(out informationError);
                            new SettingsWindow(informationSettings, false).ShowDialog();
                        }
                        return 0;
                    }
                    var app = new Application(); Ui.LoadResources();
                    string error; Settings settings = Settings.Load(out error);
                    if (!preview) VkRuntime.Initialize();
                    if (!preview) ClaudeProtection.Start(settings);
                    var window = new MainWindow(settings, preview, error);
                    if (render)
                    {
                        string folder = System.IO.Path.GetFullPath(args[1]); Directory.CreateDirectory(folder);
                        Ui.WritePng(window.Surface, System.IO.Path.Combine(folder, "kz-vpn-main.png"), 422, 530);
                        var info = new SettingsWindow(settings, true); Ui.WritePng(info.Surface, System.IO.Path.Combine(folder, "kz-vpn-info.png"), 640, 650);
                        return 0;
                    }
                    app.Run(window); return 0;
                }
            }
            catch (Exception e)
            {
                // Never include profile contents or credentials in diagnostics.
                MessageBox.Show("Не удалось открыть интерфейс KZ VPN.\n" + e.GetType().Name, "KZ VPN", MessageBoxButton.OK, MessageBoxImage.Error); return 19;
            }
        }
    }
    internal sealed class MainWindow : Shell
    {
        private Settings settings;
        private readonly bool preview;
        private readonly TextBlock status, guard, receive, transmit;
        private readonly Ellipse dot, claudeDot;
        private readonly Button power, claude, info;
        private readonly ModeSwitch mode;
        private readonly DispatcherTimer timer;
        private Snapshot current;
        private Process operation;
        private DateTime operationStarted, sampleTime;
        private bool starting, closeAfterStop, allowClose, helperFinished, changingMode, closeAfterVkStop;
        private int selectedMode;
        private long rx = -1, tx = -1;
        private string tunId;
        internal MainWindow(Settings initial, bool readOnly, string loadError) : base(readOnly ? "KZ VPN · Просмотр" : "KZ VPN", 422, 530, true)
        {
            settings = initial; preview = readOnly;
            var panel = new StackPanel { Margin = new Thickness(25, 18, 25, 24) };
            var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(54) });
            mode = new ModeSwitch { Height = 44, Margin = new Thickness(0, 0, 7, 0), ToolTip = "Режим подключения" };
            selectedMode = !preview && VkRuntime.Engaged ? 1 : 0; mode.SelectedIndex = selectedMode;
            mode.PreviewMouseDown += delegate(object sender, System.Windows.Input.MouseButtonEventArgs e) { if (!preview && Probe.Read(settings.Engine).ClaudeBusy) { e.Handled = true; BlockClaude(); } };
            mode.SelectionChanged += ModeChanged; row.Children.Add(mode);
            var claudeIcon = new Grid { Width = 30, Height = 30 }; claudeIcon.Children.Add(Ui.Power(29, Ui.Brush("#D88B68"), true));
            claudeDot = new Ellipse { Width = 6, Height = 6, Fill = Ui.Red, Stroke = Ui.Brush("#2C2E34"), StrokeThickness = 1, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom }; claudeIcon.Children.Add(claudeDot);
            claude = Ui.Button(claudeIcon, "Завершить все локальные процессы Claude", CloseClaude); claude.Width = 44; claude.Height = 44; claude.Padding = new Thickness(0); claude.HorizontalAlignment = HorizontalAlignment.Right; claude.Style = (Style)Application.Current.FindResource("IconCube"); Grid.SetColumn(claude, 1); row.Children.Add(claude);
            var iText = Ui.Text("i", 19, Ui.Ink); iText.FontFamily = new FontFamily("Georgia"); iText.FontStyle = FontStyles.Italic;
            info = Ui.Button(iText, "Информация, загрузки и пути к файлам", Info); info.Width = 44; info.Height = 44; info.Padding = new Thickness(0); info.HorizontalAlignment = HorizontalAlignment.Right; info.Style = (Style)Application.Current.FindResource("IconCube"); Grid.SetColumn(info, 2); row.Children.Add(info); panel.Children.Add(row);
            power = Ui.Button(Ui.Power(61, Brushes.White, false), "Включить или отключить выбранный VPN", Power);
            power.Width = 146; power.Height = 146; power.Margin = new Thickness(0, 39, 0, 0); power.Padding = new Thickness(0); power.BorderThickness = new Thickness(0);
            var template = new ControlTemplate(typeof(Button));
            var circle = new FrameworkElementFactory(typeof(Border)); circle.SetValue(Border.CornerRadiusProperty, new CornerRadius(80)); circle.SetValue(Border.BorderThicknessProperty, new Thickness(1)); circle.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) }); circle.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            var content = new FrameworkElementFactory(typeof(ContentPresenter)); content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center); content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center); circle.AppendChild(content); template.VisualTree = circle;
            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true }; hover.Setters.Add(new Setter(OpacityProperty, .9)); template.Triggers.Add(hover);
            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true }; pressed.Setters.Add(new Setter(OpacityProperty, .7)); template.Triggers.Add(pressed);
            var focus = new Trigger { Property = Button.IsKeyboardFocusedProperty, Value = true }; focus.Setters.Add(new Setter(Button.OpacityProperty, .8)); template.Triggers.Add(focus); power.Template = template;
            panel.Children.Add(power);
            var stateRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 24, 0, 0) };
            dot = new Ellipse { Width = 7, Height = 7, Fill = Ui.Green, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) }; stateRow.Children.Add(dot);
            status = Ui.Text("", 19, Ui.Ink); status.FontWeight = FontWeights.SemiBold; status.ToolTip = "Статус определяется по процессу sing-box и интерфейсу TUN. Он не подтверждает доступность интернета или отсутствие утечек."; stateRow.Children.Add(status); panel.Children.Add(stateRow);
            guard = Ui.Text("", 12, Ui.Muted); guard.HorizontalAlignment = HorizontalAlignment.Center; guard.Margin = new Thickness(0, 9, 0, 0); guard.TextAlignment = TextAlignment.Center;
            guard.ToolTip = "Проверяются локальные Windows-процессы claude.exe. Сессии WSL, браузера и удалённых компьютеров сюда не входят. Сетевая блокировка VK отображается отдельно."; panel.Children.Add(guard);
            var stats = new Grid { Margin = new Thickness(0, 29, 0, 0) }; stats.ColumnDefinitions.Add(new ColumnDefinition()); stats.ColumnDefinitions.Add(new ColumnDefinition());
            var first = Stat("↓  Приём", out receive); var second = Stat("↑  Передача", out transmit); first.Margin = new Thickness(0, 0, 13, 0); second.Margin = new Thickness(13, 0, 0, 0); Grid.SetColumn(second, 1); stats.Children.Add(first); stats.Children.Add(second); panel.Children.Add(stats);
            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; timer.Tick += delegate { Refresh(); };
            Loaded += delegate { Refresh(); if (!preview) timer.Start(); if (loadError != null) Notice.Show(this, "Настройки", loadError, false); };
            Closing += OnClosing; Closed += delegate { timer.Stop(); if (operation != null) operation.Dispose(); };
            Refresh();
        }
        private static Border Stat(string label, out TextBlock value)
        {
            var stack = new StackPanel { Margin = new Thickness(0, 15, 0, 0) }; stack.Children.Add(Ui.Text(label, 12, Ui.Muted));
            value = Ui.Text("—", 25, Ui.Ink); value.FontWeight = FontWeights.SemiBold; value.Margin = new Thickness(0, 6, 0, 0); stack.Children.Add(value); stack.Children.Add(Ui.Text("Мбит/с · текущий трафик", 11, Ui.Muted));
            return new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 1, 0, 0), Child = stack };
        }
        private void Refresh()
        {
            current = preview ? new Snapshot { State = Tunnel.On, ClaudeCount = 2 } : Probe.Read(settings.Engine);
            if (!preview && operation != null) CheckOperation();
            var phase = preview ? VkPhase.Off : VkRuntime.Phase;
            bool vk = !preview && VkRuntime.Engaged, busy = operation != null || (!preview && VkRuntime.Busy);
            status.Text = preview ? "VPN · демонстрация" : vk ? (phase == VkPhase.On ? "VK · туннель запущен" : phase == VkPhase.FaultBlocked ? "Проверьте защиту сети" : phase == VkPhase.Stopping ? "Отключение VK…" : "Подключение VK…") : busy ? (starting ? "Включение…" : "Отключение…") : current.State == Tunnel.On ? "Обычный VPN запущен" : current.State == Tunnel.Off ? "VPN выключен" : "Проверьте соединение";
            dot.Fill = vk ? (phase == VkPhase.On ? Ui.Green : phase == VkPhase.FaultBlocked ? Ui.Red : Ui.Brush("#E8B960")) : busy || current.State == Tunnel.Unknown ? Ui.Brush("#E8B960") : current.State == Tunnel.On ? Ui.Green : Ui.Red;
            guard.Text = preview ? "Пример состояния и скорости" : current.ClaudeUnknown ? "Состояние Claude неизвестно" : current.ClaudeCount > 0 ? "Claude работает · " + current.ClaudeCount : "Claude · нет локальных процессов";
            if (!preview) guard.Text += "\n" + ClaudeProtection.Status;
            if (!preview && (vk || selectedMode > 0) && !String.IsNullOrWhiteSpace(VkRuntime.Message)) guard.Text += "\n" + VkRuntime.Message;
            if (!preview && phase == VkPhase.On) guard.Text += "\n" + VkRuntime.TransportSummary();
            guard.Foreground = phase == VkPhase.FaultBlocked ? Ui.Red : Ui.Muted;
            claudeDot.Fill = current.ClaudeBusy ? Ui.Red : Ui.Green;
            power.Background = !vk && current.State == Tunnel.Off ? (Brush)new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#0D182A"), (Color)ColorConverter.ConvertFromString("#17263D"), 90) : new LinearGradientBrush((Color)ColorConverter.ConvertFromString("#419EFF"), (Color)ColorConverter.ConvertFromString("#1868E5"), 90);
            power.BorderBrush = !vk && current.State == Tunnel.Off ? Ui.Brush("#2A3D58") : Ui.Brush("#6EA8FF");
            power.IsEnabled = !busy; claude.IsEnabled = !busy; info.IsEnabled = !busy; mode.IsEnabled = !busy;
            if (preview) { receive.Text = "5,8"; transmit.Text = "1,2"; }
            else Speeds();
            if (closeAfterVkStop && !vk && !busy)
            {
                closeAfterVkStop = false;
                if (!current.ClaudeBusy && current.State == Tunnel.Off) { allowClose = true; Close(); }
            }
            else if (closeAfterVkStop && phase == VkPhase.FaultBlocked && !busy) closeAfterVkStop = false;
        }
        private void Speeds()
        {
            try
            {
                bool vk = VkRuntime.Engaged;
                var tun = vk ? VkRuntime.TunnelInterface : Probe.ActiveTun();
                if ((vk ? VkRuntime.Phase != VkPhase.On : current.State != Tunnel.On) || tun == null) throw new InvalidOperationException();
                var bytes = tun.GetIPStatistics(); DateTime now = DateTime.UtcNow; double seconds = (now - sampleTime).TotalSeconds;
                if (tunId == tun.Id && rx >= 0 && seconds > .1 && bytes.BytesReceived >= rx && bytes.BytesSent >= tx)
                { receive.Text = ((bytes.BytesReceived - rx) * 8 / seconds / 1000000).ToString("0.00", CultureInfo.GetCultureInfo("ru-RU")); transmit.Text = ((bytes.BytesSent - tx) * 8 / seconds / 1000000).ToString("0.00", CultureInfo.GetCultureInfo("ru-RU")); }
                else receive.Text = transmit.Text = "—";
                rx = bytes.BytesReceived; tx = bytes.BytesSent; sampleTime = now; tunId = tun.Id;
            }
            catch { rx = tx = -1; tunId = null; receive.Text = transmit.Text = "—"; }
        }
        private void BlockClaude()
        { Notice.Show(this, "У вас включён Claude", "Сначала завершите его локальные сессии кнопкой рядом с выбором режима. VPN не отключён.", false, true); }
        private void SelectMode(int value)
        { changingMode = true; selectedMode = value; mode.SelectedIndex = value; changingMode = false; }
        private bool RequireAdministrator()
        {
            if (Program.Admin) return true;
            Notice.Show(this, "Нужны права администратора", "Для полного VK-режима откройте ярлык KZ VPN от имени администратора. Действующий VPN не изменён.", false); return false;
        }
        private bool VkAction(Action action)
        {
            if (!RequireAdministrator()) return false;
            try { action(); Refresh(); return true; }
            catch { Notice.Show(this, "Действие VK не выполнено", String.IsNullOrWhiteSpace(VkRuntime.Message) ? "Проверьте состояние и настройки. Неизвестные процессы не останавливаются." : VkRuntime.Message, false); Refresh(); return false; }
        }
        private bool StartVk(bool fromOrdinary, int variant)
        {
            if (!RequireAdministrator()) return false;
            if (Probe.Read(settings.Engine).ClaudeBusy) { BlockClaude(); return false; }
            string prompt = fromOrdinary ? "Обычный VPN будет переключён на VK. " : "Трафик всего ПК будет направлен через VK. ";
            prompt += "Общего kill switch нет: при отключении или сбое возможен выход с реальным IP. Сеть найденных Claude.exe блокируется отдельно. VK остаётся экспериментальным. Продолжить?";
            if (!Notice.Show(this, "Включить " + VkVariants.Name(variant) + "?", prompt, true)) return false;
            return VkAction(delegate { VkRuntime.Start(VkVariants.Apply(settings, variant), fromOrdinary); });
        }
        private void ModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (changingMode) return;
            int wanted = mode.SelectedIndex, previous = selectedMode;
            if (wanted < 0 || wanted == previous) return;
            if (preview) { selectedMode = wanted; return; }
            if (operation != null || VkRuntime.Busy) { SelectMode(previous); return; }
            var state = Probe.Read(settings.Engine);
            if (state.ClaudeBusy) { SelectMode(previous); BlockClaude(); return; }
            if (VkRuntime.Engaged)
            {
                if (wanted != 0)
                {
                    if (VkRuntime.Phase != VkPhase.On) { SelectMode(previous); Notice.Show(this, "Сначала отключите VK", "Дождитесь подключения или отключите неисправный режим перед сменой варианта.", false); return; }
                    if (!RequireAdministrator() || !Notice.Show(this, "Переключить на " + VkVariants.Name(wanted) + "?", "Текущий VK будет остановлен и запущен выбранный вариант. Связь с чатом может прерваться. Общего kill switch нет; между режимами возможен прямой доступ. Автовозврата по таймеру нет.", true)) { SelectMode(previous); return; }
                    if (VkAction(delegate { VkRuntime.SwitchVariant(VkVariants.Apply(settings, wanted)); })) SelectMode(wanted); else SelectMode(previous);
                    return;
                }
                if (!RequireAdministrator() || !Notice.Show(this, "Переключить на обычный VPN?", "VK будет остановлен и запущен обычный режим. Между режимами возможен прямой доступ остальных программ. Claude получает сеть только через подтверждённый обычный туннель.", true)) { SelectMode(previous); return; }
                if (VkAction(delegate { VkRuntime.SwitchToOrdinary(settings.Copy()); })) SelectMode(wanted); else SelectMode(previous);
                return;
            }
            if (state.State == Tunnel.Unknown)
            { SelectMode(previous); Notice.Show(this, "Состояние VPN неизвестно", "Смена режима заблокирована, чтобы не затронуть неопознанное соединение.", false); return; }
            if (wanted > 0 && state.State == Tunnel.On && !StartVk(true, wanted)) { SelectMode(previous); return; }
            SelectMode(wanted);
        }
        private void StopVk(bool exitAfter)
        {
            if (Probe.Read(settings.Engine).ClaudeBusy) { BlockClaude(); return; }
            if (!RequireAdministrator()) return;
            string title = exitAfter ? "Отключить VPN и выйти?" : "Отключить VPN и вернуть обычную сеть?";
            if (!Notice.Show(this, title, "Будут остановлены компоненты VK этого приложения и восстановлены прежние настройки прокси. Прежняя общая блокировка старых версий будет снята, если она сохранилась. Защита Claude остаётся.", true)) return;
            if (VkAction(delegate { VkRuntime.Stop(); })) closeAfterVkStop = exitAfter;
        }
        private void Power(object sender, RoutedEventArgs e)
        {
            if (preview) { Notice.Show(this, "Режим просмотра", "Кнопки не управляют VPN или Claude. Настройки можно осмотреть через i.", false); return; }
            if (operation != null || VkRuntime.Busy) return; current = Probe.Read(settings.Engine);
            if (VkRuntime.Engaged) { StopVk(false); return; }
            if (current.State != Tunnel.Off && current.ClaudeBusy) { BlockClaude(); return; }
            if (current.State == Tunnel.Unknown) { Notice.Show(this, "Нужно проверить состояние", "Не удалось однозначно определить рабочий туннель. Автоматическая остановка и новый запуск заблокированы.", false); return; }
            if (selectedMode > 0) { StartVk(current.State == Tunnel.On, selectedMode); return; }
            RunOperation(current.State == Tunnel.Off, false);
        }
        private void RunOperation(bool start, bool exitAfter)
        {
            if (preview || operation != null || VkRuntime.Engaged || VkRuntime.Busy) return;
            Snapshot state = Probe.Read(settings.Engine);
            if (!start && state.ClaudeBusy) { BlockClaude(); return; }
            if ((start && state.State != Tunnel.Off) || (!start && state.State != Tunnel.On)) return;
            // Optional experimental paths must never prevent ordinary start/stop.
            var ordinaryPaths = settings.Copy(); ordinaryPaths.TurnClient = ""; ordinaryPaths.VkConfig = "";
            string error = PathRules.Validate(ordinaryPaths);
            if (error != null || (start && !Helper.TrustedEngine(settings.Engine))) { Notice.Show(this, "Проверьте настройки", error ?? Helper.Error(18), false); return; }
            string args = (start ? "--helper-start " : "--helper-stop ") + Helper.Encode(settings.Engine) + " " + Helper.Encode(settings.StandardConfig);
            if (!start) args += " " + state.Pid + " " + state.StartTicks;
            try
            {
                var launch = new ProcessStartInfo(Program.Self, args) { UseShellExecute = !Program.Admin, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                if (!Program.Admin) launch.Verb = "runas";
                operation = Process.Start(launch); if (operation == null) throw new InvalidOperationException();
                starting = start; closeAfterStop = exitAfter; helperFinished = false; operationStarted = DateTime.UtcNow; Refresh();
            }
            catch (Win32Exception ex) { Notice.Show(this, "Запуск отменён", ex.NativeErrorCode == 1223 ? "Вы отменили запрос Windows. Состояние VPN не менялось." : "Windows не разрешила операцию.", false); }
            catch { Notice.Show(this, "Не удалось выполнить", "Проверьте настройки и права доступа.", false); }
        }
        private void CheckOperation()
        {
            try
            {
                if (operation.HasExited)
                {
                    int code = operation.ExitCode;
                    if (code != 0) { FinishOperation(); Notice.Show(this, "Операция не выполнена", Helper.Error(code), false); return; }
                    helperFinished = true;
                }
                if (helperFinished && (starting ? current.State == Tunnel.On : current.State == Tunnel.Off))
                {
                    bool close = closeAfterStop && !current.ClaudeBusy; FinishOperation();
                    if (close) { allowClose = true; Close(); } return;
                }
                if ((DateTime.UtcNow - operationStarted).TotalSeconds > 45)
                { FinishOperation(); Notice.Show(this, "Статус не подтверждён", "Операция заняла больше времени, чем ожидалось. Проверьте состояние. Процессы автоматически не завершаются.", false); }
            }
            catch { FinishOperation(); Notice.Show(this, "Статус неизвестен", "Не удалось прочитать результат операции. VPN автоматически не перезапускается.", false); }
        }
        private void FinishOperation() { if (operation != null) operation.Dispose(); operation = null; closeAfterStop = false; }
        private void CloseClaude(object sender, RoutedEventArgs e)
        {
            if (preview) { Notice.Show(this, "Режим просмотра", "Реальные процессы Claude не затрагиваются.", false); return; }
            if (operation != null || VkRuntime.Busy) return;
            var state = Probe.Read(settings.Engine);
            if (!state.ClaudeBusy) { Notice.Show(this, "Claude закрыт", "Локальные процессы claude.exe не найдены.", false); return; }
            if (!Notice.Show(this, "Точно завершить Claude?", "Будут принудительно закрыты процессы claude.exe вашей Windows-сессии. Незавершённая работа может быть потеряна. VPN останется включён.", true, true)) return;
            int failed = Probe.CloseClaude(); Refresh();
            if (failed > 0 || current.ClaudeBusy) Notice.Show(this, "Claude ещё работает", "Некоторые процессы не завершились. При необходимости запустите приложение от имени администратора. Отключение VPN остаётся заблокировано.", false, true);
        }
        private void Info(object sender, RoutedEventArgs e)
        {
            var dialog = new SettingsWindow(settings, preview) { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
            if (dialog.ShowDialog() == true && dialog.Result != null && !preview) { settings = dialog.Result; ClaudeProtection.Start(settings); Refresh(); }
        }
        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (allowClose || preview) return;
            e.Cancel = true;
            if (operation != null || VkRuntime.Busy) { Notice.Show(this, "Операция выполняется", "Дождитесь её завершения. Окно можно свернуть.", false); return; }
            current = Probe.Read(settings.Engine);
            if (current.ClaudeBusy) { BlockClaude(); return; }
            if (VkRuntime.Engaged) { StopVk(true); return; }
            if (current.State == Tunnel.Unknown) { Notice.Show(this, "Состояние неизвестно", "Закрытие с отключением небезопасно. Пока сверните окно: VPN продолжит работу.", false); return; }
            if (current.State == Tunnel.Off) { e.Cancel = false; return; }
            if (Notice.Show(this, "Отключить VPN и выйти?", "Соединение будет отключено. Чтобы оставить VPN включённым, отмените и сверните окно.", true)) RunOperation(false, true);
        }
    }
}
