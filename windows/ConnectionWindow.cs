using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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
        private readonly TextBlock status, doneTitle, doneDetail;
        private readonly Button activate, site, download, reset, savePaths, advanced;
        private readonly StackPanel form = new StackPanel(), done = new StackPanel(), paths = new StackPanel();
        private Thread worker;
        private bool running, formatting, reformatScheduled, applying;
        private EnrollmentSetup.Prepared prepared;

        internal ConnectionWindow(Settings current, bool readOnly) : base("Подключение", 480, 856, false)
        {
            settings = current.Copy(); preview = readOnly; wireguard = settings.WireGuard ?? "";
            var panel = new StackPanel { Margin = new Thickness(24, 4, 24, 16) };
            var heading = Ui.Text("Подключение", 20, Ui.Ink); heading.FontWeight = FontWeights.SemiBold; panel.Children.Add(heading);
            var intro = Ui.Text("Один ключ регистрирует одно устройство. Ключ устройства создаётся на этом компьютере и не передаётся в открытом виде.", 11.5, Ui.Muted);
            intro.Margin = new Thickness(0, 5, 0, 10); panel.Children.Add(intro);

            key = RegistrationField();
            key.TextChanged += delegate { ReformatLater(key); };
            form.Children.Add(Entry(key, "Ключ регистрации", "Формат: KZVK-XXXX-XXXX-XXXX", "Вставить ключ регистрации из буфера обмена"));

            callUrl = RegistrationField();
            form.Children.Add(Entry(callUrl, "Ссылка на звонок VK", "vk.com, vk.ru, m.vk.com или vk.me — ссылка вида /call/join/", "Вставить ссылку на звонок из буфера обмена"));

            activate = Ui.Action("Зарегистрировать", "Зарегистрировать устройство ключом", Activate);
            activate.Height = 44; activate.FontSize = 13; activate.Margin = new Thickness(0, 0, 0, 8);
            form.Children.Add(activate);
            site = Ui.QuietAction("Получить ключ на сайте", "Открыть сайт выдачи ключей", delegate { Ui.OpenLink(this, EnrollClient.Site); });
            site.Height = 38; site.FontSize = 12; site.Margin = new Thickness(0, 0, 0, 4); form.Children.Add(site);
            panel.Children.Add(form);

            done.Children.Add(Ui.Text("Устройство зарегистрировано", 15, Ui.Green).Bold());
            doneTitle = Ui.Text("", 12, Ui.Muted); doneTitle.Margin = new Thickness(0, 8, 0, 4); done.Children.Add(doneTitle);
            doneDetail = Ui.Text("", 11, Ui.Muted); doneDetail.Margin = new Thickness(0, 0, 0, 12); done.Children.Add(doneDetail);
            download = Ui.Action("Скачать конфиги", "Скопировать полученные конфиги в папку загрузок", Download, "#34D399", "#0E9F6E", "#34D399");
            done.Children.Add(download);
            reset = Ui.QuietAction("Ввести новый ключ", "Вернуться к вводу ключа", delegate { ShowForm(); });
            done.Children.Add(reset);
            panel.Children.Add(done);
            done.Visibility = Visibility.Collapsed;

            status = Ui.Text("", 11.5, Ui.Red); status.Margin = new Thickness(2, 2, 0, 0); status.Visibility = Visibility.Collapsed; panel.Children.Add(status);

            // The automatic preparation covers the normal case. Manual paths stay in a
            // collapsed section for diagnostics and for an existing owner installation.
            advanced = Ui.QuietAction("Дополнительные пути (вручную)", "Показать ручной выбор программ и профилей", delegate { TogglePaths(); });
            advanced.Height = 38; advanced.FontSize = 12; advanced.Margin = new Thickness(0, 4, 0, 6);
            panel.Children.Add(advanced);

            var pathLabel = Ui.Label("Пути к программам и профилям"); pathLabel.Margin = new Thickness(2, 2, 0, 8); paths.Children.Add(pathLabel);
            var pathHint = Ui.Text("Обычно заполняются автоматически после регистрации. Меняйте только для диагностики.", 10, Ui.Muted);
            pathHint.Margin = new Thickness(2, 0, 0, 8); paths.Children.Add(pathHint);
            engine = Compact(Ui.Field(this, paths, "Клиент sing-box.exe", settings.Engine, "Клиент|sing-box.exe"));
            standard = Compact(Ui.Field(this, paths, "Профиль обычного VPN", settings.StandardConfig, "Профиль JSON|*.json"));
            turnClient = Compact(Ui.Field(this, paths, "Клиент TURN", settings.TurnClient, "Программы|*.exe|Все файлы|*.*"));
            vkConfig = Compact(Ui.Field(this, paths, "Профиль VK", settings.VkConfig, "Профиль sing-box JSON|*.json"));
            savePaths = Ui.Action("Сохранить пути", "Сохранить локальные пути к программам и профилям", SavePaths);
            savePaths.Height = 44; savePaths.Margin = new Thickness(0, 2, 0, 8); paths.Children.Add(savePaths);
            if (preview) { activate.IsEnabled = false; site.IsEnabled = false; download.IsEnabled = false; savePaths.IsEnabled = false; advanced.IsEnabled = false; }
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 4) };
            var downloadLink = Ui.Link(this, "Скачать sing-box 1.14.1", "https://github.com/SagerNet/sing-box/releases/download/v1.14.1/sing-box-1.14.1-windows-amd64.zip");
            downloadLink.Margin = new Thickness(0, 0, 16, 0); links.Children.Add(downloadLink);
            var source = Ui.Link(this, "TURN-проект ↗", "https://github.com/anton48/vk-turn-proxy-ios");
            links.Children.Add(source);
            paths.Children.Add(links);
            var details = Ui.Text("Профиль VK — полный TUN-профиль sing-box, не transport.json. WireGuard встроен.", 10, Ui.Muted);
            details.Margin = new Thickness(0, 6, 0, 0); paths.Children.Add(details);
            paths.Visibility = Visibility.Collapsed;
            panel.Children.Add(paths);

            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            Loaded += delegate { RecoverPending(); };
            Closing += delegate { running = false; };
        }

        // Registration fields are set explicitly instead of relying on the ambient
        // template alone: a field the owner cannot read is worse than no field. The
        // contrast, caret and vertical centring are asserted by the offline checks.
        private static TextBox RegistrationField()
        {
            return new TextBox
            {
                Height = 42, MinHeight = 42, FontSize = 13.5,
                Foreground = Ui.Ink, Background = Ui.Brush("#0F1B2E"),
                BorderBrush = Ui.Line, BorderThickness = new Thickness(1),
                CaretBrush = Brushes.White, SelectionBrush = Ui.Blue,
                Padding = new Thickness(12, 0, 12, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Left
            };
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
            if (preview) paste.IsEnabled = false;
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
            if (preview) foreach (MenuItem item in menu.Items) item.IsEnabled = false;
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
        // Preserve invalid symbols and excess input so validation can reject them;
        // spaces and hyphens are treated as formatting.
        internal static string FormatKey(string value)
        {
            var clean = new System.Text.StringBuilder();
            foreach (char symbol in (value ?? "").ToUpperInvariant())
            {
                if (symbol == '-' || Char.IsWhiteSpace(symbol)) continue;
                clean.Append(symbol);
            }
            string text = clean.ToString();
            if (text.Length == 0) return "";
            // A half-typed prefix stays as typed; the dash appears with the first significant
            // symbol, so "kzvk…" is not doubled into "KZVK-KZVK…".
            if ("KZVK".StartsWith(text, StringComparison.Ordinal) && text.Length < 4) return text;
            if (text.StartsWith("KZVK", StringComparison.Ordinal)) text = text.Substring(4);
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
            next.StandardConfigHash = settings.StandardConfigHash;
            next.VkConnections = 4; next.VkUdp = false; return next;
        }

        private void TogglePaths()
        {
            paths.Visibility = paths.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ShowForm() { form.Visibility = Visibility.Visible; done.Visibility = Visibility.Collapsed; status.Visibility = Visibility.Collapsed; }
        private void ShowDone() { form.Visibility = Visibility.Collapsed; done.Visibility = Visibility.Visible; status.Visibility = Visibility.Collapsed; }

        // Fills the "registered" panel. The text never claims a working tunnel: it
        // lists what is prepared and whether the application already uses it.
        private void ShowPrepared(string title, string detail)
        {
            doneTitle.Text = title;
            doneDetail.Text = detail;
            ShowDone();
        }

        // A registration answer may have been staged but not applied when the window
        // closed, the VPN was running or the computer restarted. The journal makes that
        // recoverable without the server; a lost answer before journaling is not.
        private void RecoverPending()
        {
            if (preview || applying) return;
            if (EnrollmentSetup.HasPrepared && !PathRules.Found(EnrollmentSetup.PendingPath))
            {
                ShowPrepared("Устройство уже зарегистрировано",
                    "Готовые профили найдены в защищённой папке. Регистрация не требуется; при необходимости введите новый ключ.");
                return;
            }
            EnrollmentSetup.Pending pending = EnrollmentSetup.ReadPending();
            if (pending == null)
            {
                if (EnrollClient.HasProfiles)
                    ShowPrepared("Профили регистрации сохранены",
                        "Копии ответа есть в папке профилей, но автоматическая подготовка не завершена. Получите новый ключ и повторите регистрацию.");
                return;
            }
            prepared = pending.Files;
            string message = ApplyPrepared(pending.Files);
            ShowPrepared("Незавершённая регистрация восстановлена", message);
            LogStore.Event("enroll: pending recovered");
        }

        // Applies the prepared files. Returns the text shown to the owner. A failure
        // keeps the previous configuration untouched and says so.
        private string ApplyPrepared(EnrollmentSetup.Prepared value)
        {
            if (preview) return "Режим просмотра: пути не применяются.";
            applying = true;
            try
            {
                if (VkRuntime.Engaged || VkRuntime.Busy || !Probe.CanChangeSettings(Probe.Read(settings.Engine)))
                {
                    LogStore.Event("enroll: prepared, not applied (vpn or Claude busy)");
                    return "Профили подготовлены, но сейчас нельзя менять настройки: остановите VPN и дождитесь завершения Claude, затем откройте это окно снова. Прежняя настройка не изменена.";
                }
                Settings next;
                try { next = EnrollmentSetup.Candidate(settings, value); }
                catch (EnrollmentSetup.Failure failure)
                {
                    LogStore.Event("enroll: apply failed " + failure.Code);
                    return EnrollClient.Message(failure.Code) + " Профили остались подготовленными в защищённой папке.";
                }
                string error = PathRules.Validate(next);
                if (error != null) { LogStore.Event("enroll: apply validation failed"); return error + " Прежняя настройка не изменена."; }
                try { next.Save(Settings.StorePath); }
                catch
                {
                    LogStore.Event("enroll: settings save failed");
                    return "Не удалось сохранить настройки. Профили готовы в защищённой папке; прежняя настройка не изменена.";
                }
                settings.Engine = next.Engine; settings.StandardConfig = next.StandardConfig;
                settings.TurnClient = next.TurnClient; settings.VkConfig = next.VkConfig;
                settings.StandardConfigHash = next.StandardConfigHash;
                settings.VkConnections = next.VkConnections; settings.VkUdp = next.VkUdp;
                engine.Text = next.Engine; standard.Text = next.StandardConfig;
                turnClient.Text = next.TurnClient; vkConfig.Text = next.VkConfig;
                Result = next;
                EnrollmentSetup.ClearPending();
                LogStore.Event("enroll: profiles applied");
                return "Обычный профиль и VK-профиль подключены к приложению автоматически. Перед первым включением проверьте состояние кнопкой питания; приложение не запускает VPN само.";
            }
            finally { applying = false; }
        }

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
            running = true; activate.IsEnabled = false; site.IsEnabled = false; savePaths.IsEnabled = false; advanced.IsEnabled = false;
            status.Text = "Регистрация…"; status.Foreground = Ui.Sub; status.Visibility = Visibility.Visible;
            LogStore.Event("enroll: request");
            worker = new Thread(delegate ()
            {
                string failure = null; EnrollmentSetup.Prepared staged = null;
                try
                {
                    // A local identity problem must not be reported as a network failure.
                    string deviceKey;
                    try { deviceKey = DeviceIdentity.PublicKey; }
                    catch (Exception error) { failure = error is InvalidDataException ? "device_key_file" : "device_key_local"; throw new EnrollClient.Failure(failure); }
                    EnrollClient.Enrolled value = EnrollClient.Activate(text, normalized, deviceKey, Environment.MachineName);
                    // The key is now spent: journal the raw answer before anything else so
                    // an interruption from here on is recoverable without the server.
                    // A journal failure is reported separately: it is the one case where
                    // the answer really is lost and the owner must request a new key.
                    try { EnrollmentSetup.Journal(value.KzProfile, value.VkProfile, value.Address); }
                    catch (IOException) { throw new EnrollClient.Failure("journal_failed"); }
                    catch (UnauthorizedAccessException) { throw new EnrollClient.Failure("journal_failed"); }
                    catch (InvalidOperationException) { throw new EnrollClient.Failure("private_folder"); }
                    if (!EnrollClient.SaveProfiles(value)) throw new EnrollClient.Failure("profile_save_failed");
                    staged = EnrollmentSetup.Stage(value.KzProfile, value.VkProfile, value.Address);
                    EnrollmentSetup.Verify(staged);
                }
                catch (EnrollClient.Failure error) { failure = error.Code; }
                catch (EnrollmentSetup.Failure error) { failure = error.Code; }
                catch (Exception error) { failure = error is InvalidDataException ? "invalid_answer" : "network_error"; }
                Dispatcher.BeginInvoke((Action)delegate
                {
                    running = false; activate.IsEnabled = true; site.IsEnabled = true; savePaths.IsEnabled = true; advanced.IsEnabled = true;
                    if (failure != null)
                    {
                        LogStore.Event("enroll: failed " + failure);
                        Fail(EnrollClient.Message(failure));
                        return;
                    }
                    prepared = staged;
                    LogStore.Event("enroll: activated");
                    string message = ApplyPrepared(staged);
                    ShowPrepared("Устройство зарегистрировано", message);
                    status.Text = "Зарегистрировано"; status.Foreground = Ui.Green; status.Visibility = Visibility.Visible;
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
