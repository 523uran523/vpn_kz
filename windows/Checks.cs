using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;

namespace KzVpn
{
    internal static class Checks
    {
        private static int count;
        private static void Expect(bool value, string name) { if (!value) throw new Exception(name); count++; Console.WriteLine("PASS " + name); }
        private static bool Rejected(string path) { try { PathRules.Normalize(path); return false; } catch { return true; } }
        private static System.Collections.Generic.IEnumerable<T> Children<T>(DependencyObject parent) where T : DependencyObject
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            { var child = VisualTreeHelper.GetChild(parent, i); if (child is T) yield return (T)child; foreach (var item in Children<T>(child)) yield return item; }
        }
        [STAThread] private static int Main(string[] args)
        {
            try
            {
                // ── VkPerformance ──────────────────────────────────────────────
                Expect(VkPerformance.Parse("200|1048576|0.3|2.0|524288", 0).Complete, "complete speed sample");
                Expect(!VkPerformance.Parse("200|100|0.3|25.0|4", 28).Complete, "partial timeout is not speed success");
                Expect(!VkPerformance.Parse("403|0|0.3|0.5|0", 22).Complete, "HTTP error is not speed success");
                foreach (string invalid in new[] { "PRIVATE", "200|NaN|0|1|0", "200|1048577|0|1|0", "200|1|2|1|0", "200|1|0|1|Infinity" })
                { bool rejected = false; try { VkPerformance.Parse(invalid, 0); } catch (InvalidDataException) { rejected = true; } Expect(rejected, "invalid speed metric rejected"); }

                // ── Settings / variants ────────────────────────────────────────
                Expect(new Settings().VkArguments() == " -connections 4 -transport tcp", "TCP4 is the only default");
                Expect(new Settings { VkConnections = 4, VkUdp = true }.VkArguments() == " -connections 4 -transport tcp", "legacy UDP setting cannot override TCP4");
                Expect(new Settings { VkConnections = 11 }.VkArguments() == " -connections 4 -transport tcp", "legacy connection count cannot override TCP4");
                var savedTuning = new Settings { Engine = "C:\\engine.exe", StandardConfig = "C:\\ordinary.json", TurnClient = "C:\\custom.exe", VkConfig = "C:\\vk.json", VkConnections = 7, VkUdp = true };
                string[] variantArguments = { "", " -connections 4 -transport tcp" };
                for (int variant = 1; variant < VkVariants.Count; variant++)
                {
                    var preset = VkVariants.Apply(savedTuning, variant);
                    Expect(preset.VkVariant == variant && preset.VkArguments() == variantArguments[variant], "variant CLI " + variant);
                    Expect(preset.Engine == savedTuning.Engine && preset.StandardConfig == savedTuning.StandardConfig && preset.VkConfig == savedTuning.VkConfig, "variant preserves ordinary and private paths " + variant);
                    Expect(VkVariants.ExpectedHash(preset) == VkRuntime.FullHelperHash, "variant pins correct binary " + variant);
                }
                Expect(savedTuning.VkVariant == 0 && savedTuning.VkConnections == 7 && savedTuning.VkUdp && savedTuning.TurnClient == "C:\\custom.exe", "presets do not mutate saved settings");
                foreach (int invalidVariant in new[] { -1, 0, 2, 3, 4, 5, 6, 99 })
                { bool rejected = false; try { VkVariants.Apply(savedTuning, invalidVariant); } catch (InvalidDataException) { rejected = true; } Expect(rejected, "invalid variant rejected " + invalidVariant); }

                // ── ClaudeProtection / NetworkGuard ────────────────────────────
                Expect(VkBrowserProxyChecks.Run() >= 12, "browser proxy recovery and ownership checks (synthetic only)");
                Expect(NetworkGuard.ClaudePolicyOffline() == 4, "Claude filters always image scoped; permits additionally ordinary interface scoped");
                Expect(VkRuntime.SafeTransportError("{\"state\":\"error\",\"code\":\"bootstrap_timeout\",\"message\":\"PRIVATE\"}") == "bootstrap_timeout", "structured failure excludes raw message");
                Expect(VkRuntime.SafeTransportError("{\"state\":\"error\",\"code\":\"PRIVATE\"}") == "unclassified_transport_error", "unknown failure code is redacted");
                Expect(VkRuntime.SafeTransportError("{\"state\":\"transport_ready\",\"code\":\"bootstrap_failed\"}") == "status_unavailable", "nonerror state is not misclassified");
                Expect(VkRuntime.SafeTransportError(null) == "status_unavailable" && VkRuntime.SafeTransportError("PRIVATE") == "status_unavailable", "missing and malformed status safe");
                Expect(VkRuntime.SafeTransportError(new string('x', 8193)) == "status_unavailable", "oversized status rejected");
                Expect(NetworkGuard.CheckOfflinePolicy() == 117, "117 pure WFP policy, returned INDEXED metadata and strict invariant cases");
                Expect(VkNetworkChecks.CheckOffline() == 32, "32 pure subnet and health-listener cases");
                Expect(FilePathSafety.CheckOffline() == 65, "65 pure cloud placeholder and unsafe reparse cases");

                // ── PathRules / Helper ─────────────────────────────────────────
                Expect(Rejected("..\\x.json"), "reject relative path"); Expect(Rejected("\\\\server\\x.json"), "reject UNC");
                Expect(Rejected("C:\\x.json\n--x"), "reject newline"); Expect(Rejected("C:\\x.json:stream"), "reject ADS"); Expect(Rejected("\"C:\\x.json\""), "reject quoted value");
                Expect(PathRules.Normalize(" C:\\VPS\\sub\\..\\x.json ") == "C:\\VPS\\x.json", "normalize absolute path");
                string config = "C:\\VPN Files\\x.json";
                Expect(Helper.MatchesConfig("C:\\app\\sing-box.exe run -c \"" + config + "\"", config), "absolute exact config");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe check -c \"" + config + "\"", config), "not run verb");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe run -c x.json", config), "refuse legacy relative config");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe run -c \"" + config + "\" -c C:\\other.json", config), "refuse extra config");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe run -c \"" + config + "\" -C C:\\extra", config), "refuse config directory");

                // ── Probe / Core ───────────────────────────────────────────────
                Expect(Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off }), "settings allowed idle");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.On }), "settings locked active VPN");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Unknown }), "settings locked unknown VPN");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off, ClaudeCount = 1 }), "settings locked Claude");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off, ClaudeUnknown = true }), "settings locked unknown Claude");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off, ClaudeWatch = true, ClaudeCount = 1 }), "settings locked ClaudeBusy via Count");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off, ClaudeWatch = true, ClaudeUnknown = true }), "settings locked ClaudeBusy via Unknown");
                Expect(Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off, ClaudeWatch = false, ClaudeCount = 1 }), "Claude busy ignored when watch off");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.On, ClaudeWatch = false }), "settings locked even if watch off");

                // ── Settings persistence ───────────────────────────────────────
                Settings defaults = Settings.Defaults(); Expect(Path.IsPathRooted(defaults.Engine), "absolute default engine"); Expect(Path.IsPathRooted(Settings.StorePath), "absolute settings storage");
                Expect(Helper.TrustedEngine(defaults.Engine), "working engine matches embedded hash"); Expect(!Helper.TrustedEngine(typeof(Checks).Assembly.Location), "changed executable rejected");
                string folder = Path.Combine(Path.GetFullPath(args[0]), "checks-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, "settings.xml"); var sample = defaults.Copy(); sample.Save(file); var loaded = Settings.Read(file); Expect(loaded.Engine == sample.Engine && loaded.StandardConfig == sample.StandardConfig, "settings round trip");
                sample.VkConfig = "C:\\private\\vk.json"; sample.Save(file); loaded = Settings.Read(file); Expect(loaded.VkConfig == sample.VkConfig, "atomic settings replacement");
                sample.VkConnections = 4; sample.VkUdp = true; sample.Save(file); loaded = Settings.Read(file);
                Expect(loaded.VkConnections == 4 && loaded.VkUdp, "tuning settings round trip");
                sample.VkVariant = 1; sample.Save(file); loaded = Settings.Read(file);
                Expect(loaded.VkVariant == 0, "runtime variant never becomes persisted custom settings");
                var legacyXml = System.Xml.Linq.XElement.Load(file); legacyXml.Element("VkConnections").Remove(); legacyXml.Element("VkUdp").Remove(); legacyXml.Save(file);
                loaded = Settings.Read(file); Expect(loaded.VkConnections == 0 && !loaded.VkUdp, "legacy settings preserve transport defaults");

                // ClaudeWatch persistence — default true, absent element → true.
                var minimalXml = System.Xml.Linq.XElement.Load(file);
                minimalXml.Element("ClaudeWatch").Remove(); minimalXml.Save(file);
                loaded = Settings.Read(file); Expect(loaded.ClaudeWatch, "absent ClaudeWatch defaults to true");
                sample.ClaudeWatch = false; sample.Save(file); loaded = Settings.Read(file);
                Expect(!loaded.ClaudeWatch, "explicit ClaudeWatch false persists");
                sample.ClaudeWatch = true; sample.Save(file); loaded = Settings.Read(file);
                Expect(loaded.ClaudeWatch, "explicit ClaudeWatch true persists");

                // ── EnrollClient ───────────────────────────────────────────────
                Expect(EnrollClient.ValidKey("KZVK-2345-6789-ABCD"), "valid 19-char key");
                Expect(!EnrollClient.ValidKey("KZVK-2345-6789-ABCDE"), "20-char key rejected");
                Expect(!EnrollClient.ValidKey("KZVK-2345-6789-ABC"), "too short rejected");
                Expect(!EnrollClient.ValidKey("kzvk-2345-6789-abcd"), "lowercase rejected");
                Expect(!EnrollClient.ValidKey("KZVK-2345-6789-ABG"), "invalid chars rejected");
                Expect(!EnrollClient.ValidKey("KZ-2345-6789-ABCD"), "missing segment rejected");
                Expect(EnrollClient.ValidCallUrl("https://vk.ru/call/join/abc123456789"), "vk.ru call url valid");
                Expect(EnrollClient.ValidCallUrl("https://vk.com/call/join/abc123456789"), "vk.com call url valid");
                Expect(EnrollClient.ValidCallUrl("https://m.vk.com/call/join/abc123456789"), "m.vk.com call url valid");
                Expect(EnrollClient.ValidCallUrl("https://vk.me/call/join/abc123456789"), "vk.me call url valid");
                Expect(!EnrollClient.ValidCallUrl("https://facebook.com/call/join/abc123456789"), "non-VK host rejected");
                Expect(!EnrollClient.ValidCallUrl("short"), "too short call url rejected");
                Expect(!EnrollClient.ValidCallUrl("https://vk.ru/call/join/ab"), "id too short rejected");
                Expect(EnrollClient.NormalizeCallUrl("https://vk.ru/call/join/abc123456789") == "https://vk.ru/call/join/abc123456789", "normalize vk.ru");
                Expect(EnrollClient.NormalizeCallUrl("https://vk.com/call/join/abc123456789") == "https://vk.ru/call/join/abc123456789", "normalize vk.com → vk.ru");
                Expect(EnrollClient.Message("unknown_key") == "Ключ не найден. Проверьте ввод.", "message unknown_key");
                Expect(EnrollClient.Message("network_error") == "Нет связи с сервером регистрации.", "message network_error");
                Expect(EnrollClient.Message("invalid_request") == "Проверьте ключ и ссылку на звонок.", "message invalid_request");
                Expect(EnrollClient.Message("unexpected_kz_inbound") == "Конфигурация сервера неожиданно изменилась.", "message unexpected_kz_inbound");
                Expect(!String.IsNullOrWhiteSpace(EnrollClient.Base), "base url not empty");
                Expect(!String.IsNullOrWhiteSpace(EnrollClient.Host), "host not empty");
                Expect(EnrollClient.ProfileFolder.Contains("KzVpnControl"), "profile folder under KzVpnControl");
                Expect(EnrollClient.DownloadsFolder.Contains("VK Tunnel"), "downloads folder under VK Tunnel");

                // ── DeviceIdentity / X25519 ────────────────────────────────────
                Expect(X25519.SelfTest(), "X25519 self-test vectors pass");
                Expect(!String.IsNullOrWhiteSpace(DeviceIdentity.PublicKey), "device public key not empty");
                Expect(DeviceIdentity.PublicKey.Length > 30, "device public key is substantial");
                Expect(DeviceIdentity.Folder.Contains("KzVpnControl"), "device folder under KzVpnControl");
                Expect(!String.IsNullOrWhiteSpace(DeviceIdentity.KeyPath), "device key path not empty");

                // ── LogStore ───────────────────────────────────────────────────
                Expect(!String.IsNullOrWhiteSpace(LogStore.Folder), "log store folder not empty");
                Expect(LogStore.Folder.Contains("KzVpnControl"), "log folder under KzVpnControl");
                LogStore.Event("test_event_1");
                LogStore.Event("test_event_2");
                var recent = LogStore.Recent(10);
                Expect(recent.Length >= 2, "recent events contain at least two entries");
                Expect(recent.Any(l => l.Contains("test_event_1")), "recent contains test_event_1");
                Expect(recent.Any(l => l.Contains("test_event_2")), "recent contains test_event_2");
                Expect(recent.All(l => !l.Contains("KZVK-")), "recent logs contain no keys");
                Expect(recent.All(l => !l.Contains("vk_call_url")), "recent logs contain no call urls");

                // ── Main window UI ─────────────────────────────────────────────
                var app = new Application(); Ui.LoadResources(); var main = new MainWindow(defaults, true, null);
                Ui.WritePng(main.Surface, Path.Combine(args[0], "kz-vpn-main.png"), 422, 560);
                var modes = Children<ModeSwitch>(main.Surface).Single(); Expect(modes.SelectedIndex == 0, "preview starts in KZ");
                Expect(AutomationProperties.GetName(modes) == "Режим: KZ", "KZ is the left mode and ordinary VPN");
                var runtimeBeforePreviewSelection = VkRuntime.Phase; modes.SelectedIndex = 1;
                Expect(modes.SelectedIndex == 1 && AutomationProperties.GetName(modes) == "Режим: VK" && VkRuntime.Phase == runtimeBeforePreviewSelection && !VkRuntime.Busy, "preview VK label does not start runtime");
                modes.SelectedIndex = 0;
                Expect(AutomationProperties.GetName(modes) == "Режим: KZ", "KZ label remains paired with ordinary VPN");

                // Power button and label
                var powerButtons = Children<Button>(main.Surface).Where(b => (b.ToolTip as string ?? "").Contains("Включить или отключить")).ToList();
                Expect(powerButtons.Count == 1, "single power button present");
                Expect(powerButtons[0].Width == 146, "power button width 146");
                Expect(powerButtons[0].Height == 146, "power button height 146");
                var powerLabel = Children<TextBlock>(main.Surface).FirstOrDefault(t => t.Text == "ОТКЛЮЧИТЬ");
                Expect(powerLabel != null, "power label ОТКЛЮЧИТЬ present");

                // Claude button and dot
                var claudeButtons = Children<Button>(main.Surface).Where(b => (b.ToolTip as string ?? "").Contains("Claude")).ToList();
                Expect(claudeButtons.Count >= 1, "Claude button present");
                var claudeDots = Children<System.Windows.Shapes.Ellipse>(main.Surface).ToList();
                Expect(claudeDots.Count >= 1, "Claude dot present");

                // Mode switch size
                Expect(modes.Height == 44, "mode switch height 44");

                // Status text and dot
                var statusText = Children<TextBlock>(main.Surface).FirstOrDefault(t => t.FontSize == 17 && t.FontWeight == FontWeights.SemiBold);
                Expect(statusText != null, "status text present");
                var statusDot = Children<System.Windows.Shapes.Ellipse>(main.Surface).FirstOrDefault(e => e.Width == 7 && e.Height == 7);
                Expect(statusDot != null, "status dot present");

                // Stats cards
                var statLabels = Children<TextBlock>(main.Surface).Where(t => t.Typography.Capitals == FontCapitals.AllSmallCaps).ToList();
                Expect(statLabels.Any(t => t.Text.Contains("ПРИЁМ")), "receive stat label present");
                Expect(statLabels.Any(t => t.Text.Contains("ПЕРЕДАЧА")), "transmit stat label present");

                // Info button was removed: the gear opens the same settings window.
                var infoButtons = Children<Button>(main.Surface).Where(b => (b.ToolTip as string ?? "").Contains("Информация")).ToList();
                Expect(infoButtons.Count == 0, "no duplicate info button next to the gear");
                Expect(Children<Button>(main.Surface).Count(b => (b.ToolTip as string ?? "") == "Настройки") == 1, "single gear opens settings");

                // ── Settings window UI ─────────────────────────────────────────
                var settings = new SettingsWindow(defaults, true); Ui.WritePng(settings.Surface, Path.Combine(args[0], "kz-vpn-info.png"), 460, 520);

                // One symmetric column of card rows; no second column can be clipped.
                var rowButtons = Children<Button>(settings.Surface).Where(b => b.Style != null && Application.Current.FindResource("RowButton") != null && b.Style == (Style)Application.Current.FindResource("RowButton")).ToList();
                Expect(rowButtons.Count == 3, "exactly three row buttons in settings");

                // Row titles
                var rowTitles = Children<TextBlock>(settings.Surface).Where(t => t.FontSize == 14 && t.FontWeight == FontWeights.SemiBold).ToList();
                Expect(rowTitles.Any(t => t.Text == "Подключение"), "connection row title present");
                Expect(rowTitles.Any(t => t.Text == "Следить за Claude"), "Claude watch row title present");
                Expect(rowTitles.Any(t => t.Text == "Проверка сети"), "network bench row title present");

                // MiniToggle
                var toggles = Children<MiniToggle>(settings.Surface).ToList();
                Expect(toggles.Count == 1, "single mini toggle present");
                Expect(toggles[0].IsOn == defaults.ClaudeWatch, "toggle reflects default ClaudeWatch");
                Expect(AutomationProperties.GetName(toggles[0]) == "Следить за Claude", "toggle automation name");

                // Save button
                var save = Children<Button>(settings.Surface).Single(b => (b.Content as string) == "Сохранить настройки"); Expect(!save.IsEnabled, "preview cannot save");
                var close = Children<Button>(settings.Surface).Single(b => (b.Content as string) == "Закрыть"); Expect(close.IsEnabled, "close button enabled in preview");

                // File paths and VK tests no longer live in the short settings list.
                Expect(Children<TextBox>(settings.Surface).Count() == 0, "no file path fields in settings window");
                Expect(!Children<TextBlock>(settings.Surface).Any(t => t.Text == "Тесты VK"), "VK tests moved out of settings");
                Expect(!Children<Button>(settings.Surface).Any(b => (b.Content as string) == "Открыть тесты VK"), "VK test action moved to the network check window");

                // Section labels
                var sections = Children<TextBlock>(settings.Surface).Where(t => t.Typography.Capitals == FontCapitals.AllSmallCaps).ToList();
                Expect(sections.Any(t => t.Text == "Настройки"), "Настройки section present");
                Expect(!sections.Any(t => t.Text == "Дополнительно"), "Дополнительно column removed from settings");

                // Links moved to the connection window together with the paths.
                Expect(!Children<Button>(settings.Surface).Any(b => (b.ToolTip as string ?? "").Contains("anton48/vk-turn-proxy-ios")), "TURN project link moved to connection");
                Expect(!Children<Button>(settings.Surface).Any(b => (b.ToolTip as string ?? "").Contains("sing-box-1.14.1")), "sing-box download link moved to connection");
                Expect(!Children<TextBlock>(settings.Surface).Any(t => t.Text.IndexOf("Яндекс", StringComparison.OrdinalIgnoreCase) >= 0), "no Yandex text in settings");
                Expect(Children<TextBlock>(settings.Surface).Any(t => t.Text == "Версия " + ReleaseInfo.Version), "information window identifies final build");

                // ── Bench window UI ────────────────────────────────────────────
                var bench = new BenchWindow(defaults, true); Ui.WritePng(bench.Surface, Path.Combine(args[0], "kz-vpn-bench-preview.png"), 470, 660);
                var benchRows = Children<TextBlock>(bench.Surface).ToList();
                Expect(benchRows.Any(t => t.Text.Contains("DNS")), "bench has DNS row");
                Expect(benchRows.Any(t => t.Text.Contains("TCP")), "bench has TCP row");
                Expect(benchRows.Any(t => t.Text.Contains("TLS")), "bench has TLS row");
                Expect(benchRows.Any(t => t.Text.Contains("UDP")), "bench has UDP row");
                Expect(benchRows.Any(t => t.Text.Contains("Скачивание")), "bench has download row");
                Expect(benchRows.Any(t => t.Text.Contains("Отправка")), "bench has upload row");
                var benchActions = Children<Button>(bench.Surface).ToList();
                Expect(benchActions.Any(b => (b.Content as string) == "Повторить проверку"), "repeat check button present");
                Expect(benchActions.Any(b => b.Width == 46 && b.Height == 46), "round journal button 46x46 present");
                Expect(benchRows.Any(t => t.Text == "Тесты VK"), "VK tests card present in network check");
                var benchTests = benchActions.Single(b => (b.Content as string) == "Открыть тесты VK");
                Expect(!benchTests.IsEnabled, "preview cannot open live VK tests from the network check");
                int benchWindows = Application.Current.Windows.Count; benchTests.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(Application.Current.Windows.Count == benchWindows, "preview VK test action creates no window");

                // ── Connection window UI ───────────────────────────────────────
                var conn = new ConnectionWindow(defaults, true);
                Ui.WritePng(conn.Surface, Path.Combine(args[0], "kz-vpn-connection.png"), 480, 800);
                var connFields = Children<TextBox>(conn.Surface).ToList();
                Expect(connFields.Count == 6, "connection window has key, call URL and four path fields");
                Expect(AutomationProperties.GetName(connFields[0]) == "Ключ регистрации", "key field automation name");
                Expect(AutomationProperties.GetName(connFields[1]) == "Ссылка на звонок VK", "call URL field automation name");
                Expect(AutomationProperties.GetName(connFields[2]) == "Клиент sing-box.exe", "first path field automation name");
                Expect(AutomationProperties.GetName(connFields[3]) == "Профиль обычного VPN", "second path field automation name");
                Expect(AutomationProperties.GetName(connFields[4]) == "Клиент TURN", "third path field automation name");
                Expect(AutomationProperties.GetName(connFields[5]) == "Профиль VK", "fourth path field automation name");
                var connButtons = Children<Button>(conn.Surface).ToList();
                Expect(connButtons.Any(b => (b.Content as string) == "Зарегистрировать"), "register button present");
                Expect(connButtons.Any(b => (b.Content as string) == "Получить ключ на сайте"), "get key on site button present");
                Expect(connButtons.Any(b => (b.Content as string) == "Сохранить пути"), "save paths button present");
                // Both registration entries carry a visible paste control: an elevated window
                // does not reliably receive Ctrl+V, and a bare TextBox has no context menu.
                Expect(connButtons.Count(b => (b.Content as string) == "Вставить") == 2, "key and call URL each have a paste button");
                Expect(connFields[0].ContextMenu != null && connFields[1].ContextMenu != null, "registration entries have an edit context menu");
                Expect(connButtons.Any(b => (b.ToolTip as string ?? "").Contains("anton48/vk-turn-proxy-ios")), "TURN project link preserved in connection");
                Expect(connButtons.Any(b => (b.ToolTip as string ?? "").Contains("sing-box-1.14.1")), "sing-box download link preserved in connection");
                Expect(Children<TextBlock>(conn.Surface).Any(t => t.Text.Contains("TUN-профиль sing-box, не transport.json")), "full VPN profile distinguished from transport configuration");
                Expect(ConnectionWindow.FormatKey("KZVK-2345-6789-ABCD") == "KZVK-2345-6789-ABCD", "FormatKey identity");
                Expect(ConnectionWindow.FormatKey("kzvk23456789abcd") == "KZVK-2345-6789-ABCD", "FormatKey cleans lowercase");
                Expect(ConnectionWindow.FormatKey("KZVK-2345-67") == "KZVK-2345-67", "FormatKey partial key");
                Expect(ConnectionWindow.FormatKey("invalid") == "KZVK-INVA-LID", "FormatKey formats non-prefix input");
                // The server alphabet has no 0, 1, I or O: a pasted key must not be shortened.
                Expect(ConnectionWindow.FormatKey("KZVK-1111-2222-3333") == "KZVK-1111-2222-3333", "FormatKey keeps pasted digits visible");
                Expect(!EnrollClient.ValidKey("KZVK-1111-2222-3333"), "forbidden alphabet is rejected, not silently trimmed");
                Expect(ConnectionWindow.FormatKey("KZVK") == "KZVK" && ConnectionWindow.FormatKey("KZ") == "KZ", "FormatKey keeps a half-typed prefix");
                Expect(ConnectionWindow.FormatKey("kzvkabcdefghjklm") == "KZVK-ABCD-EFGH-JKLM", "FormatKey normalizes an unformatted paste");

                // ── VkTestWindow ───────────────────────────────────────────────
                var vkWindow = new VkTestWindow(defaults, true);
                Ui.WritePng(vkWindow.Surface, Path.Combine(args[0], "kz-vk-test.png"), 500, 560);
                Expect(!Children<Button>(vkWindow.Surface).Single(b => (b.Content as string) == "Проверить VK").IsEnabled, "VK preview cannot start live transport");
                Expect(!Children<Button>(vkWindow.Surface).Single(b => (b.Content as string) == "Проверить файлы").IsEnabled, "VK preview cannot start offline worker");
                Expect(!Children<Button>(vkWindow.Surface).Single(b => (b.Content as string) == "Копировать отчёт").IsEnabled, "VK report unavailable before explicit check");
                foreach (VkPhase phase in Enum.GetValues(typeof(VkPhase)))
                {
                    Expect(VkTestWindow.CanOpenTests(phase, false) == (phase == VkPhase.Off || phase == VkPhase.On), "test window eligibility idle " + phase);
                    Expect(VkTestWindow.CanTestCurrent(phase, false) == (phase == VkPhase.On), "current connection test eligibility " + phase);
                    Expect(!VkTestWindow.CanOpenTests(phase, true) && !VkTestWindow.CanTestCurrent(phase, true), "busy runtime blocks both tests " + phase);
                }
                var currentVkPreview = new VkTestWindow(defaults, true, true);
                Ui.WritePng(currentVkPreview.Surface, Path.Combine(args[0], "kz-vk-current-test.png"), 500, 560);
                Expect(Children<TextBlock>(currentVkPreview.Surface).Any(t => t.Text == "Проверка текущего VK"), "current tunnel test identified separately");
                var currentLive = Children<Button>(currentVkPreview.Surface).Single(b => (b.Content as string) == "Проверить VK");
                var currentOffline = Children<Button>(currentVkPreview.Surface).Single(b => (b.Content as string) == "Проверить файлы");
                Expect(!currentLive.IsEnabled && !currentOffline.IsEnabled, "current tunnel preview cannot start request or offline worker");
                var speed = Children<Button>(currentVkPreview.Surface).Single(b => (b.Content as string) == "Измерить скорость VK");
                Expect(!speed.IsEnabled, "speed preview inert"); speed.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(Children<Button>(currentVkPreview.Surface).Single(b => (b.Content as string) == "Остановить проверку").Visibility == Visibility.Collapsed, "current tunnel preview has no VPN stop action");
                int previewWindows = Application.Current.Windows.Count; var phaseBeforeClicks = VkRuntime.Phase;
                currentLive.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); currentOffline.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(Application.Current.Windows.Count == previewWindows && VkRuntime.Phase == phaseBeforeClicks && !VkRuntime.Busy, "current test preview actions are inert");
                // ── CandidatePaths on the connection window ────────────────────
                var legacy = defaults.Copy(); legacy.WireGuard = "C:\\old\\wireguard.exe"; legacy.TurnClient = "C:\\old\\turn.exe"; legacy.VkConfig = "C:\\old\\vk.json";
                var legacyWindow = new ConnectionWindow(legacy, true); var preserved = legacyWindow.CandidatePaths();
                Expect(preserved.WireGuard == legacy.WireGuard && preserved.TurnClient == legacy.TurnClient && preserved.VkConfig == legacy.VkConfig, "restored VK fields retain saved values");
                Expect(preserved.Engine == legacy.Engine && preserved.StandardConfig == legacy.StandardConfig, "ordinary editor keeps configured engine and profile");
                Expect(preserved.VkConnections == 4 && !preserved.VkUdp, "CandidatePaths sets TCP4 defaults");

                // ── Edited paths → settings ────────────────────────────────────
                var edits = connFields.ToDictionary(t => AutomationProperties.GetName(t));
                edits["Клиент sing-box.exe"].Text = "C:\\edited\\sing-box.exe";
                edits["Профиль обычного VPN"].Text = "C:\\edited\\ordinary.json";
                edits["Клиент TURN"].Text = "C:\\edited\\turn.exe";
                edits["Профиль VK"].Text = "C:\\edited\\vk.json";
                var edited = conn.CandidatePaths();
                Expect(edited.Engine == edits["Клиент sing-box.exe"].Text && edited.StandardConfig == edits["Профиль обычного VPN"].Text && edited.WireGuard == defaults.WireGuard && edited.TurnClient == edits["Клиент TURN"].Text && edited.VkConfig == edits["Профиль VK"].Text, "four edited paths flow to settings; legacy WireGuard path retained");
                string editedFolder = Path.Combine(Path.GetFullPath(args[0]), "edited-checks-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(editedFolder);
                string editedFile = Path.Combine(editedFolder, "settings.xml"); edited.Save(editedFile); var editedReloaded = Settings.Read(editedFile);
                Expect(editedReloaded.Engine == edited.Engine && editedReloaded.StandardConfig == edited.StandardConfig && editedReloaded.WireGuard == edited.WireGuard && editedReloaded.TurnClient == edited.TurnClient && editedReloaded.VkConfig == edited.VkConfig, "all five edited paths persist in isolated settings round trip");
                File.Delete(editedFile); Directory.Delete(editedFolder);

                // ── Symmetric settings layout / main window height ─────────────
                // The settings column is single and its content fits without a clipped side.
                var settingsScroll = Children<ScrollViewer>(settings.Surface).Single(s => s.Content is StackPanel);
                settings.Surface.Measure(new Size(460, 520)); settings.Surface.Arrange(new Rect(0, 0, 460, 520)); settings.Surface.UpdateLayout();
                Expect(settingsScroll.HorizontalScrollBarVisibility == ScrollBarVisibility.Disabled, "settings has no horizontal scroll");
                Expect(settings.Surface.ActualWidth >= 440, "settings window keeps full card width");
                Expect(settingsScroll.ScrollableHeight <= 0, "settings content fits its window without scrolling");
                main.Surface.Measure(new Size(422, 560)); main.Surface.Arrange(new Rect(0, 0, 422, 560)); main.Surface.UpdateLayout();
                var mainScroll = Children<ScrollViewer>(main.Surface).Single();
                Expect(mainScroll.ScrollableHeight <= 0, "main window fits without vertical scrolling");
                Expect(main.Height >= 556, "main window is tall enough for both stat cards");

                // ── Resize / render ────────────────────────────────────────────
                var small = new MainWindow(defaults, true, null); Ui.WritePng(small.Surface, Path.Combine(args[0], "kz-vpn-small.png"), 380, 560);
                Console.WriteLine("Read-only UI and synthetic checks: " + count + " passed. No tunnel/Claude operations invoked."); return 0;
            }
            catch (Exception e) { Console.WriteLine("FAIL " + e.GetType().Name + ": " + e.Message); return 1; }
        }
    }
}
