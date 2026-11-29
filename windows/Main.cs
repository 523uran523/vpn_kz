using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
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
                    // Applies the owner's option: when it is off no Claude filters are added.
                    if (!preview) ClaudeProtection.Start(settings);
                    var window = new MainWindow(settings, preview, error);
                    if (render)
                    {
                        string folder = System.IO.Path.GetFullPath(args[1]); Directory.CreateDirectory(folder);
                        Ui.WritePng(window.Surface, System.IO.Path.Combine(folder, "kz-vpn-main.png"), 422, 560);
                        var info = new SettingsWindow(settings, true); Ui.WritePng(info.Surface, System.IO.Path.Combine(folder, "kz-vpn-info.png"), 460, 520);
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
        private static readonly Brush PowerOffBg = Ui.Gradient("#17263D", "#0D182A");
        private static readonly Brush PowerKzBg = Ui.Gradient("#34D399", "#0E9F6E");
        private static readonly Brush PowerVkBg = Ui.Gradient("#4C8DFF", "#2563EB");
        private static readonly Brush PowerErrBg = Ui.Gradient("#7F1D2B", "#4C1119");
        private static readonly Brush PowerGlowKz = MakeGlow(0x34, 0xD3, 0x99);
        private static readonly Brush PowerGlowVk = MakeGlow(0x4C, 0x8D, 0xFF);
        private static readonly Brush PowerGlowErr = MakeGlow(0xFF, 0x73, 0x7B);

        private static RadialGradientBrush MakeGlow(byte r, byte g, byte b)
        {
            var stops = new GradientStopCollection {
                new GradientStop(Color.FromArgb(0x52, r, g, b), 0.0),
                new GradientStop(Color.FromArgb(0x1E, r, g, b), 0.58),
                new GradientStop(Color.FromArgb(0x00, r, g, b), 1.0)
            };
            var brush = new RadialGradientBrush(stops);
            brush.Freeze();
            return brush;
        }

        private Settings settings;
        private readonly bool preview;
        private readonly TextBlock status, guard, receive, transmit, powerLabel;
        private readonly Ellipse dot, claudeDot, powerGlow;
        private readonly Button power, claude, gear;
        private readonly ColumnDefinition claudeCol;
        private readonly ModeSwitch mode;
        private readonly DispatcherTimer timer;
        private Snapshot current;
        private Process operation;
        private DateTime operationStarted, sampleTime;
        private bool starting, closeAfterStop, allowClose, helperFinished, changingMode, closeAfterVkStop;
        private int selectedMode;
        private long rx = -1, tx = -1;
        private string tunId;
        private bool watch;
        internal MainWindow(Settings initial, bool readOnly, string loadError) : base(readOnly ? "KZ VPN · Просмотр" : "KZ VPN", 422, 560, true)
        {
            settings = initial; preview = readOnly; watch = initial.ClaudeWatch;
            var panel = new StackPanel { Margin = new Thickness(24, 2, 24, 16) };
            var top = new Grid(); top.ColumnDefinitions.Add(new ColumnDefinition()); top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var caption = Ui.Text("KZ VPN", 16, Ui.Ink);
            caption.FontWeight = FontWeights.SemiBold;
            caption.VerticalAlignment = VerticalAlignment.Center;
            var gearText = Ui.Text("⚙", 17, Ui.Sub); gearText.HorizontalAlignment = HorizontalAlignment.Center;
            gear = Ui.Button(gearText, "Настройки", Info); gear.Width = 44; gear.Height = 44; gear.Padding = new Thickness(0);
            gear.Style = (Style)Application.Current.FindResource("IconCube"); gear.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(gear, 1); top.Children.Add(caption); top.Children.Add(gear); panel.Children.Add(top);

            var powerWrap = new Grid { Width = 172, Height = 172, Margin = new Thickness(0, -6, 0, -6), HorizontalAlignment = HorizontalAlignment.Center };
            powerGlow = new Ellipse { Width = 172, Height = 172, Fill = Brushes.Transparent, IsHitTestVisible = false };
            powerWrap.Children.Add(powerGlow);
            power = Ui.Button(Ui.Power(58, Brushes.White, false), "Включить или отключить выбранный VPN", Power);
            power.Width = 146; power.Height = 146; power.Padding = new Thickness(0);
            power.HorizontalAlignment = HorizontalAlignment.Center; power.VerticalAlignment = VerticalAlignment.Center;
            power.BorderThickness = new Thickness(0);
            var template = new ControlTemplate(typeof(Button));
            var circle = new FrameworkElementFactory(typeof(Border)); circle.SetValue(Border.CornerRadiusProperty, new CornerRadius(80)); circle.SetValue(Border.BorderThicknessProperty, new Thickness(1.5)); circle.SetBinding(Border.BorderBrushProperty, new System.Windows.Data.Binding("BorderBrush") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) }); circle.SetBinding(Border.BackgroundProperty, new System.Windows.Data.Binding("Background") { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.TemplatedParent) });
            var content = new FrameworkElementFactory(typeof(ContentPresenter)); content.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center); content.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center); circle.AppendChild(content); template.VisualTree = circle;
            var hover = new Trigger { Property = Button.IsMouseOverProperty, Value = true }; hover.Setters.Add(new Setter(OpacityProperty, .92)); template.Triggers.Add(hover);
            var pressed = new Trigger { Property = Button.IsPressedProperty, Value = true }; pressed.Setters.Add(new Setter(OpacityProperty, .76)); template.Triggers.Add(pressed);
            var focus = new Trigger { Property = Button.IsKeyboardFocusedProperty, Value = true }; focus.Setters.Add(new Setter(Button.OpacityProperty, .85)); template.Triggers.Add(focus); power.Template = template;
            powerWrap.Children.Add(power);
            panel.Children.Add(powerWrap);
            powerLabel = Ui.Text("ВКЛЮЧИТЬ", 11, Ui.Muted); powerLabel.FontWeight = FontWeights.SemiBold; powerLabel.HorizontalAlignment = HorizontalAlignment.Center;
            powerLabel.Typography.Capitals = FontCapitals.AllSmallCaps; powerLabel.Margin = new Thickness(0, 5, 0, 0); panel.Children.Add(powerLabel);

            var row = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            claudeCol = new ColumnDefinition { Width = new GridLength(watch ? 50 : 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(claudeCol);
            mode = new ModeSwitch { Height = 44, Margin = new Thickness(0, 0, watch ? 8 : 0, 0), ToolTip = "Режим подключения" };
            selectedMode = !preview && VkRuntime.Engaged ? 1 : 0; mode.SelectedIndex = selectedMode;
            mode.PreviewMouseDown += delegate(object sender, System.Windows.Input.MouseButtonEventArgs e) { if (!preview && Probe.Read(settings.Engine).ClaudeBusy) { e.Handled = true; BlockClaude(); } };
            mode.SelectionChanged += ModeChanged; row.Children.Add(mode);
            var claudeIcon = new Grid { Width = 28, Height = 28 }; claudeIcon.Children.Add(Ui.Power(27, Ui.Ink, true));
            claudeDot = new Ellipse { Width = 6, Height = 6, Fill = Ui.Red, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom }; claudeIcon.Children.Add(claudeDot);
            claude = Ui.Button(claudeIcon, "Завершить все локальные процессы Claude", CloseClaude); claude.Width = 44; claude.Height = 44; claude.Padding = new Thickness(0); claude.Style = (Style)Application.Current.FindResource("IconCube"); claude.HorizontalAlignment = HorizontalAlignment.Right; Grid.SetColumn(claude, 1); row.Children.Add(claude);
            panel.Children.Add(row);

            var stateRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 18, 0, 0) };
            dot = new Ellipse { Width = 7, Height = 7, Fill = Ui.Green, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) }; stateRow.Children.Add(dot);
            status = Ui.Text("", 17, Ui.Ink); status.FontWeight = FontWeights.SemiBold; status.ToolTip = "Статус определяется по процессу sing-box и интерфейсу TUN. Он не подтверждает доступность интернета или отсутствие утечек."; stateRow.Children.Add(status); panel.Children.Add(stateRow);
            guard = Ui.Text("", 11.5, Ui.Muted); guard.HorizontalAlignment = HorizontalAlignment.Center; guard.Margin = new Thickness(0, 7, 0, 0); guard.TextAlignment = TextAlignment.Center;
            guard.ToolTip = "Дополнительная информация о текущем подключении и состоянии защиты."; panel.Children.Add(guard);

            var stats = new Grid { Margin = new Thickness(0, 16, 0, 0) }; stats.ColumnDefinitions.Add(new ColumnDefinition()); stats.ColumnDefinitions.Add(new ColumnDefinition());
            var first = Stat("↓  ПРИЁМ", out receive); var second = Stat("↑  ПЕРЕДАЧА", out transmit); first.Margin = new Thickness(0, 0, 7, 0); second.Margin = new Thickness(7, 0, 0, 0); Grid.SetColumn(second, 1); stats.Children.Add(first); stats.Children.Add(second); panel.Children.Add(stats);
            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) }; timer.Tick += delegate { Refresh(); };
            Loaded += delegate { Refresh(); if (!preview) timer.Start(); if (loadError != null) Notice.Show(this, "Настройки", loadError, false); };
            Closing += OnClosing; Closed += delegate { timer.Stop(); if (operation != null) operation.Dispose(); };
            Refresh();
        }
        private static Border Stat(string label, out TextBlock value)
        {
            var stack = new StackPanel(); stack.Children.Add(Ui.Label(label));
            value = Ui.Text("—", 20, Ui.Ink); value.FontWeight = FontWeights.SemiBold; value.Margin = new Thickness(0, 5, 0, 0); stack.Children.Add(value);
            stack.Children.Add(Ui.Text("Мбит/с · текущий", 10, Ui.Muted));
            return Ui.LineCard(stack, 13);
        }
        private void Refresh()
        {
            current = preview ? new Snapshot { State = Tunnel.On, ClaudeCount = watch ? 2 : 0, ClaudeWatch = watch } : Probe.Read(settings.Engine);
            if (!preview && operation != null) CheckOperation();
            var phase = preview ? VkPhase.Off : VkRuntime.Phase;
            bool vk = !preview && VkRuntime.Engaged, busy = operation != null || (!preview && VkRuntime.Busy);
            bool vkError = !preview && VkRuntime.HasError;
            bool connected = preview || (vk ? phase == VkPhase.On : current.State == Tunnel.On);

            status.Text = preview ? "KZ · демонстрация"
                : vk ? (phase == VkPhase.On ? "VK · туннель запущен" : phase == VkPhase.FaultBlocked ? "Проверьте защиту сети" : phase == VkPhase.Stopping ? "Отключение VK…" : "Подключение VK…")
                : busy ? (starting ? "Включение…" : "Отключение…")
                : current.State == Tunnel.On ? "KZ · туннель запущен"
                : current.State == Tunnel.Off ? (vkError ? "Ошибка подключения VK" : "VPN выключен")
                : "Проверьте соединение";
            dot.Fill = vk ? (phase == VkPhase.On ? Ui.Green : phase == VkPhase.FaultBlocked ? Ui.Red : Ui.Orange)
                : busy || current.State == Tunnel.Unknown ? Ui.Orange
                : current.State == Tunnel.On ? Ui.Green
                : vkError ? Ui.Red : Ui.Muted;
            powerLabel.Text = (vk || current.State == Tunnel.On) ? "ОТКЛЮЧИТЬ" : "ВКЛЮЧИТЬ";

            if (preview)
                guard.Text = watch ? "Пример состояния и скорости · Claude под защитой" : "Пример состояния и скорости";
            else if (watch)
            {
                guard.Text = current.ClaudeUnknown ? "Состояние Claude неизвестно" : current.ClaudeCount > 0 ? "Claude работает · " + current.ClaudeCount : "Claude · нет локальных процессов";
                guard.Text += "\n" + ClaudeProtection.Status;
            }
            else
            {
                guard.Text = vk ? (phase == VkPhase.On ? "Весь трафик идёт через VK-туннель" : "Подготовка защищённого VK-канала")
                    : current.State == Tunnel.On ? "Туннель активен · трафик защищён"
                    : "Выберите режим и нажмите для запуска";
            }
            if (!preview && (vk || selectedMode > 0) && !String.IsNullOrWhiteSpace(VkRuntime.Message))
                guard.Text = watch ? guard.Text + "\n" + VkRuntime.Message : VkRuntime.Message;
            if (!preview && phase == VkPhase.On)
                guard.Text += "\n" + VkRuntime.TransportSummary();
            guard.Foreground = vkError ? Ui.Red : Ui.Muted;

            // When Claude Watch is disabled in Settings, remove the Claude button and
            // indicator from the main screen completely so only the mode switcher shows.
            claudeCol.Width = new GridLength(watch ? 50 : 0);
            claude.Visibility = watch ? Visibility.Visible : Visibility.Collapsed;
            mode.Margin = new Thickness(0, 0, watch ? 8 : 0, 0);
            claudeDot.Visibility = watch ? Visibility.Visible : Visibility.Collapsed;
            claudeDot.Fill = current.ClaudeBusy ? Ui.Red : Ui.Green;
            claude.ToolTip = "Завершить все локальные процессы Claude";
            AutomationProperties.SetName(claude, (string)claude.ToolTip);

            bool kzReady = preview || PathRules.Found(settings.StandardConfig);
            bool vkReady = preview || PathRules.Found(VkVariants.HelperPath(settings));
            mode.SetAvailability(kzReady, vkReady);
            mode.SetConnected(connected);

            bool activeMode = vk || current.State == Tunnel.On;
            bool isVkVisual = vk || (selectedMode > 0 && current.State == Tunnel.Off && vkError);
            if (vkError && !activeMode)
            {
                power.Background = PowerErrBg;
                power.BorderBrush = Ui.Red;
                powerGlow.Fill = PowerGlowErr;
            }
            else if (!activeMode)
            {
                power.Background = PowerOffBg;
                power.BorderBrush = Ui.Line;
                powerGlow.Fill = Brushes.Transparent;
            }
            else if (isVkVisual || (preview && selectedMode == 1))
            {
                power.Background = PowerVkBg;
                power.BorderBrush = Ui.Blue;
                powerGlow.Fill = PowerGlowVk;
            }
            else
            {
                power.Background = PowerKzBg;
                power.BorderBrush = Ui.Green;
                powerGlow.Fill = PowerGlowKz;
            }

            power.IsEnabled = !busy; claude.IsEnabled = watch && !busy; gear.IsEnabled = !busy; mode.IsEnabled = !busy;
            if (preview) { receive.Text = "5,80"; transmit.Text = "1,20"; }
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
            if (preview) { selectedMode = wanted; Refresh(); return; }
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
            if (preview) { Notice.Show(this, "Режим просмотра", "Кнопки не управляют VPN или Claude. Настройки можно осмотреть через шестерёнку.", false); return; }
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
            if (!start) args += " " + state.Pid + " " + state.StartTicks + (settings.ClaudeWatch ? " watch" : " nowatch");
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
            if (!watch) { Notice.Show(this, "Слежение выключено", "Слежение за Claude выключено в настройках. Эта кнопка не завершает процессы.", false); return; }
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
            dialog.ShowDialog();
            if (!preview)
            {
                // Re-read the saved file: the dialog may have changed paths or the watch.
                string error; Settings reloaded = Settings.Load(out error);
                if (error == null) settings = reloaded;
                watch = settings.ClaudeWatch;
                ClaudeProtection.Start(settings);
            }
            Refresh();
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
