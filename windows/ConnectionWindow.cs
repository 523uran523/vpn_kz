using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace KzVpn
{
    // Registration screen for the owner's kzvk-enroll service: key + VK call link,
    // then the received profile copies. The program paths live here as well, so the
    // settings screen stays a short list of switches.
    internal sealed class ConnectionWindow : Shell
    {
        internal Settings Result;
        private readonly Settings settings;
        private readonly string wireguard; // Legacy path retained, not shown: WireGuard is embedded.
        private readonly bool preview;
        private readonly TextBox key, callUrl, engine, standard, turnClient, vkConfig;
        private readonly TextBlock status;
        private readonly Button activate, site, download, reset, savePaths;
        private readonly StackPanel form = new StackPanel(), done = new StackPanel();
        private Thread worker;
        private bool running, formatting, reformatScheduled;

        internal ConnectionWindow(Settings current, bool readOnly) : base("Подключение", 480, 856, false)
        {
            settings = current.Copy(); preview = readOnly; wireguard = settings.WireGuard ?? "";
            var panel = new StackPanel { Margin = new Thickness(24, 4, 24, 16) };
            var heading = Ui.Text("Подключение", 20, Ui.Ink); heading.FontWeight = FontWeights.SemiBold; panel.Children.Add(heading);
            var intro = Ui.Text("Один ключ регистрирует одно устройство. Ключ устройства создаётся на этом компьютере и не передаётся в открытом виде.", 11.5, Ui.Muted);
            intro.Margin = new Thickness(0, 5, 0, 10); panel.Children.Add(intro);

            key = new TextBox { Height = 38, VerticalContentAlignment = VerticalAlignment.Center };
            key.TextChanged += delegate { ReformatLater(key); };
            form.Children.Add(Entry(key, "Ключ регистрации", "Формат: KZVK-XXXX-XXXX-XXXX", "Вставить ключ регистрации из буфера обмена"));

            callUrl = new TextBox { Height = 38, VerticalContentAlignment = VerticalAlignment.Center };
            form.Children.Add(Entry(callUrl, "Ссылка на звонок VK", "vk.com, vk.ru, m.vk.com или vk.me — ссылка вида /call/join/", "Вставить ссылку на звонок из буфера обмена"));

            activate = Ui.Action("Зарегистрировать", "Зарегистрировать устройство ключом", Activate);
            activate.Height = 44; activate.FontSize = 13; activate.Margin = new Thickness(0, 0, 0, 8);
            form.Children.Add(activate);
            site = Ui.QuietAction("Получить ключ на сайте", "Открыть сайт выдачи ключей", delegate { Ui.OpenLink(this, EnrollClient.Site); });
            site.Height = 38; site.FontSize = 12; site.Margin = new Thickness(0, 0, 0, 4); form.Children.Add(site);
            panel.Children.Add(form);

            done.Children.Add(Ui.Text("Устройство зарегистрировано", 15, Ui.Green).Bold());
            var saved = Ui.Text("Профили сохранены локально и скопированы в папку загрузок. Путь к нужному профилю выбирается ниже.", 12, Ui.Muted);
            saved.Margin = new Thickness(0, 8, 0, 14); done.Children.Add(saved);
            download = Ui.Action("Скачать конфиги", "Скопировать полученные конфиги в папку загрузок", Download, "#34D399", "#0E9F6E", "#34D399");
            done.Children.Add(download);
            reset = Ui.QuietAction("Ввести новый ключ", "Вернуться к вводу ключа", delegate { ShowForm(); });
            done.Children.Add(reset);
            panel.Children.Add(done);
            done.Visibility = Visibility.Collapsed;

            if (EnrollClient.HasProfiles) ShowDone();

            status = Ui.Text("", 11.5, Ui.Red); status.Margin = new Thickness(2, 2, 0, 0); status.Visibility = Visibility.Collapsed; panel.Children.Add(status);

            // Paths to the local programs belong to the connection setup, not to the
            // short settings list: they are edited here and saved in one place.
            var paths = new StackPanel();
            var pathLabel = Ui.Label("Пути к программам"); pathLabel.Margin = new Thickness(2, 12, 0, 8); paths.Children.Add(pathLabel);
            engine = Compact(Ui.Field(this, paths, "Клиент sing-box.exe", settings.Engine, "Клиент|sing-box.exe"));
            standard = Compact(Ui.Field(this, paths, "Профиль обычного VPN", settings.StandardConfig, "Профиль JSON|*.json"));
            turnClient = Compact(Ui.Field(this, paths, "Клиент TURN", settings.TurnClient, "Программы|*.exe|Все файлы|*.*"));
            vkConfig = Compact(Ui.Field(this, paths, "Профиль VK", settings.VkConfig, "Профиль sing-box JSON|*.json"));
            savePaths = Ui.Action("Сохранить пути", "Сохранить локальные пути к программам и профилям", SavePaths);
            savePaths.Height = 44; savePaths.Margin = new Thickness(0, 2, 0, 8); paths.Children.Add(savePaths);
            if (preview) { activate.IsEnabled = false; site.IsEnabled = false; download.IsEnabled = false; savePaths.IsEnabled = false; }
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            var downloadLink = Ui.Link(this, "Скачать sing-box 1.14.1", "https://github.com/SagerNet/sing-box/releases/download/v1.14.1/sing-box-1.14.1-windows-amd64.zip");
            downloadLink.Margin = new Thickness(0, 0, 16, 0); links.Children.Add(downloadLink);
            var source = Ui.Link(this, "TURN-проект ↗", "https://github.com/anton48/vk-turn-proxy-ios");
            links.Children.Add(source);
            paths.Children.Add(links);
            var details = Ui.Text("Профиль VK — полный TUN-профиль sing-box, не transport.json. WireGuard встроен.", 10, Ui.Muted);
            details.Margin = new Thickness(0, 6, 0, 0); paths.Children.Add(details);
            panel.Children.Add(paths);

            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            Loaded += delegate { if (EnrollClient.HasProfiles) ShowDone(); };
            Closing += delegate { running = false; };
        }

        // Path fields share one compact padding so the whole form fits without scrolling.
        private static TextBox Compact(TextBox field)
        {
            field.Padding = new Thickness(11, 6, 11, 6);
            return field;
        }

        // A registration entry is label + field + paste button + hint. The paste button is
        // drawn on purpose: a plain WPF TextBox has no context menu of its own, so an owner
        // whose Ctrl+V is swallowed by an elevated window had no way to enter a key at all.
        private FrameworkElement Entry(TextBox field, string label, string hint, string pasteLabel)
        {
            var group = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
            group.Children.Add(Ui.Label(label));
            var row = new Grid { Margin = new Thickness(0, 5, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            field.Margin = new Thickness(0, 0, 7, 0);
            AutomationProperties.SetName(field, label);
            field.ContextMenu = EditMenu(field, pasteLabel);
            row.Children.Add(field);
            var paste = Ui.Button("Вставить", pasteLabel, delegate { PasteInto(field); });
            paste.Width = 84; paste.Height = 38; paste.FontSize = 12; paste.Padding = new Thickness(0);
            Grid.SetColumn(paste, 1); row.Children.Add(paste);
            group.Children.Add(row);
            group.Children.Add(Ui.Text(hint, 10, Ui.Muted).Below(4, 0));
            return group;
        }

        private ContextMenu EditMenu(TextBox field, string pasteLabel)
        {
            var menu = new ContextMenu();
            menu.Items.Add(MenuItem("Вставить", pasteLabel, delegate { PasteInto(field); }));
            menu.Items.Add(MenuItem("Скопировать", "Скопировать выделенное", delegate
            {
                if (!String.IsNullOrEmpty(field.SelectedText)) Clipboard.SetText(field.SelectedText);
            }));
            menu.Items.Add(MenuItem("Очистить", "Очистить поле", delegate { field.Clear(); }));
            return menu;
        }

        private static MenuItem MenuItem(string title, string label, RoutedEventHandler click)
        {
            var item = new MenuItem { Header = title, ToolTip = label };
            AutomationProperties.SetName(item, label);
            item.Click += click; return item;
        }

        // The clipboard is read here instead of relying on ApplicationCommands.Paste:
        // an elevated window does not always receive Ctrl+V from an unelevated source,
        // and a busy clipboard must report that instead of silently dropping the key.
        private void PasteInto(TextBox box)
        {
            string text = ReadClipboard();
            if (text.Length == 0) { Fail("Буфер обмена пуст или занят. Скопируйте значение заново и повторите."); return; }
            string current = box.Text ?? "";
            int start = Math.Min(box.SelectionStart, current.Length);
            int length = Math.Min(box.SelectionLength, current.Length - start);
            box.Text = current.Substring(0, start) + text + current.Substring(start + length);
            box.CaretIndex = Math.Min(start + text.Length, box.Text.Length);
            box.Focus();
            if (box == key) ReformatLater(key);
            status.Visibility = Visibility.Collapsed;
        }

        private static string ReadClipboard()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                try { return Clipboard.ContainsText() ? Clipboard.GetText().Trim() : ""; }
                catch { System.Threading.Thread.Sleep(30); }
            }
            return "";
        }

        // Deferring the reformat to Background priority keeps the paste/typing operation
        // intact; rewriting Text synchronously inside TextChanged truncated the input.
        private void ReformatLater(TextBox box)
        {
            if (formatting || reformatScheduled) return;
            reformatScheduled = true;
            Dispatcher.BeginInvoke((Action)delegate
            {
                reformatScheduled = false;
                if (box != key) return;
                string formatted = FormatKey(key.Text);
                if (formatted == key.Text) return;
                formatting = true;
                try { key.Text = formatted; key.CaretIndex = formatted.Length; }
                finally { formatting = false; }
            }, DispatcherPriority.Background);
        }

        // Keeps the owner's key shape while typing or pasting: KZVK-XXXX-XXXX-XXXX.
        // The server alphabet excludes 0, 1, I and O; such symbols are kept in place so
        // pasted text is never silently shortened — ValidKey then rejects it visibly.
        internal static string FormatKey(string value)
        {
            var clean = new System.Text.StringBuilder();
            foreach (char symbol in (value ?? "").ToUpperInvariant())
                if (symbol >= 'A' && symbol <= 'Z' || symbol >= '0' && symbol <= '9') clean.Append(symbol);
            string text = clean.ToString();
            if (text.Length == 0) return "";
            // A half-typed prefix stays as typed; the dash appears with the first significant
            // symbol, so "kzvk…" is not doubled into "KZVK-KZVK…".
            if ("KZVK".StartsWith(text, StringComparison.Ordinal) && text.Length < 4) return text;
            if (text.StartsWith("KZVK", StringComparison.Ordinal)) text = text.Substring(4);
            if (text.Length > 12) text = text.Substring(0, 12);
            var parts = new System.Text.StringBuilder("KZVK");
            for (int i = 0; i < text.Length; i++)
            {
                if (i % 4 == 0) parts.Append('-');
                parts.Append(text[i]);
            }
            return parts.ToString();
        }

        internal Settings CandidatePaths()
        {
            var next = settings.Copy();
            next.Engine = engine.Text; next.StandardConfig = standard.Text;
            next.WireGuard = wireguard; next.TurnClient = turnClient.Text; next.VkConfig = vkConfig.Text;
            next.VkConnections = 4; next.VkUdp = false; return next;
        }

        private void ShowForm() { form.Visibility = Visibility.Visible; done.Visibility = Visibility.Collapsed; status.Visibility = Visibility.Collapsed; }
        private void ShowDone() { form.Visibility = Visibility.Collapsed; done.Visibility = Visibility.Visible; status.Visibility = Visibility.Collapsed; }

        private void SavePaths(object sender, RoutedEventArgs e)
        {
            if (preview) { Notice.Show(this, "Режим просмотра", "Пути в просмотре не сохраняются.", false); return; }
            if (!Probe.CanChangeSettings(Probe.Read(settings.Engine)))
            { Notice.Show(this, "Сейчас нельзя сохранять", "Остановите VPN и дождитесь завершения Claude. Просмотр и выбор файлов доступны.", false); return; }
            var next = CandidatePaths();
            string error = PathRules.Validate(next);
            if (error == null && !Helper.TrustedEngine(next.Engine)) error = Helper.Error(18);
            if (error != null) { Notice.Show(this, "Проверьте файлы", error, false); return; }
            try
            {
                next.Save(Settings.StorePath);
                Result = next;
                status.Text = "Пути сохранены."; status.Foreground = Ui.Green; status.Visibility = Visibility.Visible;
                LogStore.Event("settings: paths saved");
            }
            catch { Notice.Show(this, "Не удалось сохранить", "Проверьте права на локальную папку настроек. Текущий профиль не изменён.", false); }
        }

        private void Activate(object sender, RoutedEventArgs e)
        {
            if (preview) { Notice.Show(this, "Режим просмотра", "Регистрация в просмотре не выполняется.", false); return; }
            if (running) return;
            string text = ConnectionWindow.FormatKey(key.Text), link = callUrl.Text;
            if (!EnrollClient.ValidKey(text)) { Fail("Проверьте ключ: ожидается KZVK-XXXX-XXXX-XXXX."); return; }
            string normalized = EnrollClient.NormalizeCallUrl(link);
            if (!EnrollClient.ValidCallUrl(normalized)) { Fail("Проверьте ссылку на звонок VK."); return; }
            running = true; activate.IsEnabled = false; site.IsEnabled = false; savePaths.IsEnabled = false;
            status.Text = "Регистрация…"; status.Foreground = Ui.Sub; status.Visibility = Visibility.Visible;
            LogStore.Event("enroll: request");
            worker = new Thread(delegate ()
            {
                string failure = null, local = null;
                try
                {
                    // A local identity problem must not be reported as a network failure.
                    string deviceKey;
                    try { deviceKey = DeviceIdentity.PublicKey; }
                    catch (Exception error) { local = error is InvalidDataException ? "device_key_file" : "device_key_local"; deviceKey = null; }
                    if (deviceKey == null) throw new EnrollClient.Failure(local);
                    EnrollClient.Enrolled value = EnrollClient.Activate(text, normalized, deviceKey, Environment.MachineName);
                    if (!EnrollClient.SaveProfiles(value)) throw new EnrollClient.Failure("profile_save_failed");
                    Dispatcher.BeginInvoke((Action)delegate { LogStore.Event("enroll: activated"); ShowDone(); running = false; activate.IsEnabled = true; site.IsEnabled = true; status.Text = "Зарегистрировано"; status.Foreground = Ui.Green; status.Visibility = Visibility.Visible; });
                    return;
                }
                catch (EnrollClient.Failure error) { failure = error.Code; }
                catch (Exception error) { failure = error is InvalidDataException ? "invalid_answer" : "network_error"; }
                Dispatcher.BeginInvoke((Action)delegate
                {
                    LogStore.Event("enroll: failed " + failure);
                    Fail(EnrollClient.Message(failure)); running = false; activate.IsEnabled = true; site.IsEnabled = true; savePaths.IsEnabled = true;
                });
            });
            worker.IsBackground = true; worker.SetApartmentState(ApartmentState.STA); worker.Start();
        }

        private void Fail(string message) { status.Text = message; status.Foreground = Ui.Red; status.Visibility = Visibility.Visible; }

        private void Download(object sender, RoutedEventArgs e)
        {
            if (preview) return;
            try
            {
                string folder = EnrollClient.SaveCopies();
                if (folder == null) { Fail("Локальные профили не найдены. Зарегистрируйте устройство заново."); return; }
                status.Text = "Конфиги скопированы: " + folder; status.Foreground = Ui.Green; status.Visibility = Visibility.Visible;
                LogStore.Event("enroll: profiles copied");
            }
            catch { Fail("Не удалось скопировать конфиги. Проверьте права на папку загрузок."); }
        }
    }
}
