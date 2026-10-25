using System;
using System.ComponentModel;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace KzVpn
{
    // This window never starts/stops a full VPN. Isolated checks own test children;
    // current-VK checks reuse the existing runtime and own only their short request.
    internal sealed class VkTestWindow : Shell
    {
        private readonly Settings settings;
        private readonly bool preview, currentFull;
        private readonly TextBlock state, message;
        private readonly TextBox details;
        private readonly ProgressBar progressBar;
        private readonly Button offlineButton, liveButton, cancelButton, copyButton, speedButton;
        private VkDiagnosticRunner runner;
        private bool busy, closeRequested, allowClose, cleanupUncertain;
        private string report = "";

        internal static bool CanOpenTests(VkPhase phase, bool runtimeBusy)
        { return !runtimeBusy && (phase == VkPhase.Off || phase == VkPhase.On); }
        internal static bool CanTestCurrent(VkPhase phase, bool runtimeBusy)
        { return !runtimeBusy && phase == VkPhase.On; }
        internal VkTestWindow(Settings initial, bool readOnly) : this(initial, readOnly, false) { }
        internal VkTestWindow(Settings initial, bool readOnly, bool currentPreview) : base("KZ VPN · Проверка VK", 500, 560, true)
        {
            settings = initial.Copy(); preview = readOnly;
            currentFull = preview ? currentPreview : CanTestCurrent(VkRuntime.Phase, VkRuntime.Busy);
            var panel = new StackPanel { Margin = new Thickness(25, 12, 25, 24) };
            var heading = new Grid();
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = Ui.Text(currentFull ? "Проверка текущего VK" : "Проверка VK", currentFull ? 22 : 25, Ui.Ink); title.FontWeight = FontWeights.SemiBold; heading.Children.Add(title);
            var tag = new Border { Background = Ui.Brush("#263955"), CornerRadius = new CornerRadius(9), Padding = new Thickness(9, 5, 9, 5), VerticalAlignment = VerticalAlignment.Center };
            tag.Child = Ui.Text(preview ? "ПРОСМОТР" : "ТЕСТ", 10, Ui.Brush("#85B9FF")); Grid.SetColumn(tag, 1); heading.Children.Add(tag); panel.Children.Add(heading);
            var introduction = Ui.Text(currentFull ? "Без остановки или переключения VPN." : "Без переключения обычного VPN.", 13, Ui.Muted); introduction.Margin = new Thickness(0, 8, 0, 20); panel.Children.Add(introduction);

            var cardContents = new StackPanel();
            state = Ui.Text("Готово к проверке", 18, Ui.Ink); state.FontWeight = FontWeights.SemiBold; cardContents.Children.Add(state);
            message = Ui.Text(preview ? "Это только просмотр интерфейса. Соединения не запускаются." : currentFull ? "Один запрос проверит уже работающий VK-туннель." : "Сначала можно проверить файлы без подключения к сети.", 12, Ui.Muted); message.Margin = new Thickness(0, 9, 0, 0); cardContents.Children.Add(message);
            progressBar = new ProgressBar { Height = 3, Minimum = 0, Maximum = 100, Value = 0, IsIndeterminate = false, Foreground = Ui.Brush("#419EFF"), Background = Ui.Brush("#373B44"), BorderThickness = new Thickness(0), Margin = new Thickness(0, 17, 0, 0) }; cardContents.Children.Add(progressBar);
            panel.Children.Add(Ui.Card(cardContents, 18));

            var actions = new Grid { Margin = new Thickness(0, 18, 0, 0) };
            actions.ColumnDefinitions.Add(new ColumnDefinition()); actions.ColumnDefinitions.Add(new ColumnDefinition());
            offlineButton = Ui.Button("Проверить файлы", currentFull ? "Проверка файлов доступна отдельно, когда полный VK выключен" : "Проверить локальные файлы без сетевых соединений", delegate { Start(true); }); offlineButton.Height = 42; offlineButton.Margin = new Thickness(0, 0, 5, 0); actions.Children.Add(offlineButton);
            liveButton = Ui.Button("Проверить VK", currentFull ? "Один запрос через уже работающий VK-туннель" : "Выполнить один проверочный запрос через отдельный VK-прокси", delegate { Start(false); }); liveButton.Height = 42; liveButton.Margin = new Thickness(5, 0, 0, 0); liveButton.Background = Ui.Brush("#2367B8"); Grid.SetColumn(liveButton, 1); actions.Children.Add(liveButton); panel.Children.Add(actions);
            cancelButton = Ui.Button("Остановить проверку", "Остановить только процессы текущей проверки VK", delegate { Cancel(false); }); cancelButton.Height = 36; cancelButton.Margin = new Thickness(0, 8, 0, 0); cancelButton.Visibility = Visibility.Collapsed; panel.Children.Add(cancelButton);
            speedButton = Ui.Button("Измерить скорость VK", "Две загрузки по 1 МиБ через включённый VK; до 60 секунд", delegate { StartCurrent(true); });
            speedButton.Margin = new Thickness(0, 8, 0, 0); panel.Children.Add(speedButton);
            panel.Children.Add(Ui.Text(currentFull ? "Замер: около 2 МиБ плюс служебный трафик. Без переключения VPN." : "Замер скорости доступен при включённом VK: откройте тесты из «i» главного окна.", 11, Ui.Muted));

            var explanation = Ui.Text(currentFull ? "Тест использует текущий VK-туннель. Новые VPN-компоненты не запускаются, маршруты и сетевая защита не меняются. Запрос завершится сам; закрытие этого окна не отключает VPN." : "Тест делает один запрос через отдельный локальный прокси. Он не переключает весь компьютер на VK и не меняет обычный VPN.", 11, Ui.Muted); explanation.Margin = new Thickness(0, 16, 0, 17); panel.Children.Add(explanation);
            details = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, MaxHeight = 135, MinHeight = 60, FontFamily = new FontFamily("Consolas"), FontSize = 11, Background = Ui.Brush("#202126"), Foreground = Ui.Muted, BorderThickness = new Thickness(0), Padding = new Thickness(10), Text = "Здесь появится отчёт о проверке. Ключи и содержимое профиля в него не включаются." };
            AutomationProperties.SetName(details, "Подробности проверки VK без секретов");
            var expander = new Expander { Header = "Подробности", Content = details, Foreground = Ui.Muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 9) }; panel.Children.Add(expander);
            copyButton = Ui.Button("Копировать отчёт", "Скопировать безопасный отчёт без ключей", CopyReport); copyButton.HorizontalAlignment = HorizontalAlignment.Left; copyButton.Padding = new Thickness(12, 6, 12, 6); copyButton.FontSize = 11; panel.Children.Add(copyButton);
            Body.Children.Add(new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled });
            if (!preview) { report = VkRuntime.SessionReport(); if (!String.IsNullOrEmpty(report)) details.Text = report; }
            Closing += OnClosing; UpdateActions();
        }

        private void UpdateActions()
        {
            liveButton.IsEnabled = !preview && !busy && !cleanupUncertain;
            speedButton.IsEnabled = !preview && !busy && !cleanupUncertain && currentFull;
            offlineButton.IsEnabled = !preview && !busy && !cleanupUncertain && !currentFull;
            copyButton.IsEnabled = !String.IsNullOrEmpty(report);
            cancelButton.Visibility = busy && !currentFull ? Visibility.Visible : Visibility.Collapsed;
            cancelButton.IsEnabled = busy && !closeRequested && !currentFull;
            progressBar.IsIndeterminate = busy;
        }

        private void Start(bool offline)
        {
            if (preview || busy || cleanupUncertain) return;
            if (currentFull)
            {
                if (offline) return;
                StartCurrent(); return;
            }
            try
            {
                if (VkRuntime.Engaged || VkRuntime.Busy || NetworkGuard.Exists())
                { Notice.Show(this, "VK уже занят", "Полный VK-режим или его сетевая защита активны. Отдельный тест не запускается параллельно и не отключает их.", false); return; }
            }
            catch { Notice.Show(this, "Проверьте защиту", "Не удалось проверить состояние полного VK. Тест не запущен.", false); return; }
            if (!offline && !Notice.Show(this, "Запустить проверку VK?", "Будет выполнен один запрос через тестовый VK-прокси. Обычный VPN и его сервер не переключаются и не останавливаются.", true)) return;
            VkDiagnosticRunner next;
            try { next = new VkDiagnosticRunner(); }
            catch (Exception e)
            {
                state.Text = "Проверка не запущена"; state.Foreground = Ui.Red;
                message.Text = "Не удалось подготовить проверку. Обычный VPN не затронут.";
                report = "Подготовка проверки: " + e.GetType().Name; details.Text = report; UpdateActions(); return;
            }
            runner = next; busy = true; closeRequested = false; report = ""; details.Text = "Проверка выполняется…";
            state.Text = offline ? "Проверяем файлы…" : "Подключаем тестовый VK…"; state.Foreground = Ui.Ink;
            message.Text = offline ? "Без сетевых запросов." : "Обычный VPN продолжает работать.";
            progressBar.Value = 0; UpdateActions();
            var thread = new Thread(delegate()
            {
                VkDiagnosticResult result;
                bool cleanupFailed = false;
                try
                {
                    result = next.Run(offline, settings.Engine, delegate(string text)
                    {
                        Dispatch(delegate { if (busy && !closeRequested) message.Text = text ?? ""; });
                    });
                    if (result == null) result = Failure("Проверка не вернула результат.", "Пустой результат проверки.");
                }
                catch (Exception e) { result = Failure("Не удалось завершить проверку.", "Ошибка проверки: " + e.GetType().Name); }
                try { next.Dispose(); }
                catch (Exception e)
                {
                    cleanupFailed = true;
                    result = Failure("Не удалось подтвердить завершение тестовых процессов.", (result.Details ?? "") + "\r\nОшибка завершения: " + e.GetType().Name + ". Повторный запуск заблокирован.");
                }
                VkDiagnosticResult completed = result; bool cleanupIssue = cleanupFailed;
                Dispatch(delegate { Complete(completed, cleanupIssue); });
            });
            thread.IsBackground = false;
            try { thread.Start(); }
            catch (Exception e)
            {
                bool cleanupFailed = false;
                try { next.Dispose(); } catch { cleanupFailed = true; }
                Complete(Failure("Не удалось запустить проверку.", "Ошибка запуска: " + e.GetType().Name), cleanupFailed);
            }
        }

        private void StartCurrent(bool performance = false)
        {
            if (preview || busy || cleanupUncertain || !currentFull) return;
            if (!CanTestCurrent(VkRuntime.Phase, VkRuntime.Busy))
            { Notice.Show(this, "Текущий VK не готов", "Дождитесь завершения операции или восстановите подключение. Тест не будет запускать другой VPN.", false); return; }
            if (!Notice.Show(this, performance ? "Измерить скорость VK?" : "Проверить текущее VK-подключение?", performance ? "Две загрузки по 1 МиБ с Cloudflare через текущий VK. До 60 секунд, без переключения VPN. Проверка создаст дополнительную нагрузку; Claude должен быть закрыт." : "Будут проверены SOCKS и HTTP-прокси через работающий туннель. VPN, маршруты и защита не переключаются.", true)) return;
            busy = true; closeRequested = false; report = ""; details.Text = "Проверка текущего VK выполняется…";
            state.Text = "Проверяем текущий VK…"; state.Foreground = Ui.Ink;
            message.Text = "VPN продолжает работать. Запрос завершится автоматически."; progressBar.Value = 0; UpdateActions();
            var thread = new Thread(delegate()
            {
                VkDiagnosticResult result;
                try { result = (performance ? VkRuntime.TestPerformance() : VkRuntime.TestCurrent()) ?? Failure("Проверка не вернула результат.", "Пустой результат текущего VK."); }
                catch (Exception ex) { result = Failure("Не удалось проверить текущий VK. VPN не переключался.", "Ошибка проверки: " + ex.GetType().Name); }
                Dispatch(delegate { Complete(result, false); });
            });
            thread.IsBackground = false;
            try { thread.Start(); }
            catch (Exception ex) { Complete(Failure("Не удалось запустить запрос. VPN не изменён.", "Ошибка запуска: " + ex.GetType().Name), false); }
        }

        private static VkDiagnosticResult Failure(string summary, string details)
        { return new VkDiagnosticResult { Success = false, Summary = summary, Details = details }; }

        private void Dispatch(Action action)
        {
            try { if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished) Dispatcher.BeginInvoke(action); }
            catch (InvalidOperationException) { }
        }

        private void Complete(VkDiagnosticResult result, bool cleanupFailed)
        {
            busy = false; runner = null; cleanupUncertain = cleanupFailed;
            state.Text = result.Success ? "Проверка пройдена" : "Проверка не пройдена"; state.Foreground = result.Success ? Ui.Green : Ui.Red;
            message.Text = result.Summary ?? "";
            report = (currentFull ? "KZ VPN · Проверка текущего VK\r\n" : "KZ VPN · Проверка VK\r\n") + (result.Success ? "PASS" : "FAIL") + "\r\n" + (result.Summary ?? "") + "\r\n\r\n" + (result.Details ?? "");
            if (currentFull) report = VkRuntime.SessionReport() + "\r\n\r\n" + report;
            details.Text = report; progressBar.Value = result.Success ? 100 : 0; UpdateActions();
            if (closeRequested && !cleanupUncertain) { allowClose = true; Close(); }
            else if (cleanupUncertain) { closeRequested = false; message.Text = "Завершение тестовых процессов не подтверждено. Не запускайте повторный тест; скопируйте отчёт."; }
        }

        private void Cancel(bool closing)
        {
            if (!busy || runner == null || currentFull) return;
            closeRequested = closeRequested || closing;
            state.Text = "Завершаем проверку…"; state.Foreground = Ui.Muted;
            message.Text = "Останавливаются только процессы этой проверки. Обычный VPN не затрагивается.";
            cancelButton.IsEnabled = false;
            try { runner.Cancel(); }
            catch (Exception e) { details.Text = "Запрос остановки: " + e.GetType().Name + ". Ожидаем завершения рабочего потока."; }
        }

        private void CopyReport(object sender, RoutedEventArgs e)
        {
            if (String.IsNullOrEmpty(report)) return;
            try { Clipboard.SetText(report); }
            catch { Notice.Show(this, "Не удалось скопировать", "Выделите текст в разделе «Подробности» и скопируйте его вручную.", false); }
        }

        private void OnClosing(object sender, CancelEventArgs e)
        {
            if (allowClose) return;
            if (cleanupUncertain)
            {
                e.Cancel = true;
                Notice.Show(this, "Завершение не подтверждено", "Скопируйте отчёт проверки. Окно не будет закрыто автоматически, пока завершение тестовых процессов не подтверждено.", false, true);
                return;
            }
            if (!busy) return;
            e.Cancel = true;
            if (closeRequested) return;
            if (currentFull)
            {
                if (Notice.Show(this, "Закрыть после проверки?", "Дождитесь завершения короткого запроса. Окно закроется после него, а VPN продолжит работать.", true))
                { closeRequested = true; message.Text = "Ожидаем завершения запроса. VPN остаётся включённым."; UpdateActions(); }
                return;
            }
            if (Notice.Show(this, "Закрыть проверку?", "Сначала завершится только тест VK. Обычный VPN продолжит работать.", true)) Cancel(true);
        }
    }
}
