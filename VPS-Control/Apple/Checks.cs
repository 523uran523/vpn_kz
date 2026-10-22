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
                Expect(VkPerformance.Parse("200|1048576|0.3|2.0|524288", 0).Complete, "complete speed sample");
                Expect(!VkPerformance.Parse("200|100|0.3|25.0|4", 28).Complete, "partial timeout is not speed success");
                Expect(!VkPerformance.Parse("403|0|0.3|0.5|0", 22).Complete, "HTTP error is not speed success");
                foreach (string invalid in new[] { "PRIVATE", "200|NaN|0|1|0", "200|1048577|0|1|0", "200|1|2|1|0", "200|1|0|1|Infinity" })
                { bool rejected = false; try { VkPerformance.Parse(invalid, 0); } catch (InvalidDataException) { rejected = true; } Expect(rejected, "invalid speed metric rejected"); }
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
                Expect(Rejected("..\\x.json"), "reject relative path"); Expect(Rejected("\\\\server\\x.json"), "reject UNC");
                Expect(Rejected("C:\\x.json\n--x"), "reject newline"); Expect(Rejected("C:\\x.json:stream"), "reject ADS"); Expect(Rejected("\"C:\\x.json\""), "reject quoted value");
                Expect(PathRules.Normalize(" C:\\VPS\\sub\\..\\x.json ") == "C:\\VPS\\x.json", "normalize absolute path");
                string config = "C:\\VPN Files\\x.json";
                Expect(Helper.MatchesConfig("C:\\app\\sing-box.exe run -c \"" + config + "\"", config), "absolute exact config");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe check -c \"" + config + "\"", config), "not run verb");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe run -c x.json", config), "refuse legacy relative config");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe run -c \"" + config + "\" -c C:\\other.json", config), "refuse extra config");
                Expect(!Helper.MatchesConfig("C:\\app\\sing-box.exe run -c \"" + config + "\" -C C:\\extra", config), "refuse config directory");
                Expect(Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off }), "settings allowed idle");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.On }), "settings locked active VPN");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Unknown }), "settings locked unknown VPN");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off, ClaudeCount = 1 }), "settings locked Claude");
                Expect(!Probe.CanChangeSettings(new Snapshot { State = Tunnel.Off, ClaudeUnknown = true }), "settings locked unknown Claude");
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
                // These are test-owned files. No real settings, VPN profiles, or processes are changed.
                File.Delete(file); Directory.Delete(folder);
                var app = new Application(); Ui.LoadResources(); var main = new MainWindow(defaults, true, null);
                Ui.WritePng(main.Surface, Path.Combine(args[0], "kz-vpn-main.png"), 422, 530);
                var modes = Children<ModeSwitch>(main.Surface).Single(); Expect(modes.SelectedIndex == 0, "preview starts in KZ");
                Expect(AutomationProperties.GetName(modes) == "Режим: KZ", "KZ is the left mode and ordinary VPN");
                var runtimeBeforePreviewSelection = VkRuntime.Phase; modes.SelectedIndex = 1;
                Expect(modes.SelectedIndex == 1 && AutomationProperties.GetName(modes) == "Режим: VK" && VkRuntime.Phase == runtimeBeforePreviewSelection && !VkRuntime.Busy, "preview VK label does not start runtime");
                modes.SelectedIndex = 0;
                Expect(AutomationProperties.GetName(modes) == "Режим: KZ", "KZ label remains paired with ordinary VPN");
                var settings = new SettingsWindow(defaults, true); Ui.WritePng(settings.Surface, Path.Combine(args[0], "kz-vpn-info.png"), 640, 650);
                var save = Children<Button>(settings.Surface).Single(b => (b.Content as string) == "Сохранить настройки"); Expect(!save.IsEnabled, "preview cannot save");
                var tab = Children<Button>(settings.Surface).Single(b => (b.Content as string) == "VK-подключение"); tab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Ui.WritePng(settings.Surface, Path.Combine(args[0], "kz-vpn-modes.png"), 640, 650);
                Expect(Children<TextBox>(settings.Surface).Count() == 4, "only four relevant file selectors");
                Expect(save.Visibility == Visibility.Visible && !save.IsEnabled, "VK tab keeps guarded save action visible");
                Expect(Children<TextBlock>(settings.Surface).Any(t => t.Text == "Тесты VK"), "VK tests section belongs to connection tab");
                Expect(!Children<Button>(settings.Surface).Any(b => (b.ToolTip as string ?? "").Contains("wireguard-installer")) && !Children<ComboBox>(settings.Surface).Any(), "obsolete installer and experimental tuning removed");
                Expect(Children<Button>(settings.Surface).Any(b => (b.ToolTip as string ?? "").Contains("anton48/vk-turn-proxy-ios")), "TURN project link preserved");
                var testsHeading = Children<TextBlock>(settings.Surface).Single(t => t.Text == "Тесты VK");
                var testsPanel = LogicalTreeHelper.GetParent(testsHeading) as StackPanel;
                var testsCard = testsPanel == null ? null : LogicalTreeHelper.GetParent(testsPanel) as Border;
                var vkPanel = testsCard == null ? null : LogicalTreeHelper.GetParent(testsCard) as StackPanel;
                Expect(vkPanel != null && vkPanel.Children[vkPanel.Children.Count - 1] == testsCard, "VK tests are last after connection settings");
                Expect(Children<TextBlock>(settings.Surface).Any(t => t.Text.Contains("TUN-профиль sing-box, не transport.json")), "full VPN profile distinguished from transport configuration");
                Expect(!Children<TextBlock>(settings.Surface).Any(t => t.Text.IndexOf("Яндекс", StringComparison.OrdinalIgnoreCase) >= 0), "no Yandex text in settings");
                Expect(Children<TextBlock>(settings.Surface).Any(t => t.Text == "Версия " + ReleaseInfo.Version), "information window identifies final build");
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
                var openTests = Children<Button>(settings.Surface).Single(b => (b.Content as string) == "Открыть тесты VK");
                Expect(!openTests.IsEnabled, "settings preview cannot open live diagnostic window");
                // Exercise the preview guard without opening another in-process window.
                int windowCount = Application.Current.Windows.Count; openTests.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Expect(Application.Current.Windows.Count == windowCount, "preview test action does not create a window");
                var settingsScroll = Children<ScrollViewer>(settings.Surface).Single(s => s.Content is Grid && ((Grid)s.Content).Children.OfType<StackPanel>().Count() == 2);
                settingsScroll.ScrollToEnd(); settings.Surface.UpdateLayout();
                Ui.WritePng(settings.Surface, Path.Combine(args[0], "kz-vpn-vk-tests-bottom.png"), 640, 650);
                Expect(settingsScroll.ScrollableHeight > 0 && settingsScroll.VerticalOffset > 0, "VK settings and bottom tests remain scrollable");
                var legacy = defaults.Copy(); legacy.WireGuard = "C:\\old\\wireguard.exe"; legacy.TurnClient = "C:\\old\\turn.exe"; legacy.VkConfig = "C:\\old\\vk.json";
                var legacyWindow = new SettingsWindow(legacy, true); var preserved = legacyWindow.CandidatePaths();
                Expect(preserved.WireGuard == legacy.WireGuard && preserved.TurnClient == legacy.TurnClient && preserved.VkConfig == legacy.VkConfig, "restored VK fields retain saved values");
                Expect(preserved.Engine == legacy.Engine && preserved.StandardConfig == legacy.StandardConfig, "ordinary editor keeps configured engine and profile");
                var edits = Children<TextBox>(settings.Surface).ToDictionary(t => AutomationProperties.GetName(t));
                edits["Клиент sing-box.exe"].Text = "C:\\edited\\sing-box.exe";
                edits["Профиль обычного VPN"].Text = "C:\\edited\\ordinary.json";
                edits["Клиент TURN"].Text = "C:\\edited\\turn.exe";
                edits["Профиль VK"].Text = "C:\\edited\\vk.json";
                var edited = settings.CandidatePaths();
                Expect(edited.Engine == edits["Клиент sing-box.exe"].Text && edited.StandardConfig == edits["Профиль обычного VPN"].Text && edited.WireGuard == defaults.WireGuard && edited.TurnClient == edits["Клиент TURN"].Text && edited.VkConfig == edits["Профиль VK"].Text, "four edited paths flow to settings; legacy WireGuard path retained");
                string editedFolder = Path.Combine(Path.GetFullPath(args[0]), "edited-checks-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(editedFolder);
                string editedFile = Path.Combine(editedFolder, "settings.xml"); edited.Save(editedFile); var editedReloaded = Settings.Read(editedFile);
                Expect(editedReloaded.Engine == edited.Engine && editedReloaded.StandardConfig == edited.StandardConfig && editedReloaded.WireGuard == edited.WireGuard && editedReloaded.TurnClient == edited.TurnClient && editedReloaded.VkConfig == edited.VkConfig, "all five edited paths persist in isolated settings round trip");
                File.Delete(editedFile); Directory.Delete(editedFolder);
                var small = new MainWindow(defaults, true, null); Ui.WritePng(small.Surface, Path.Combine(args[0], "kz-vpn-small.png"), 380, 470);
                Console.WriteLine("Read-only UI and synthetic checks: " + count + " passed. No tunnel/Claude operations invoked."); return 0;
            }
            catch (Exception e) { Console.WriteLine("FAIL " + e.GetType().Name + ": " + e.Message); return 1; }
        }
    }
}
