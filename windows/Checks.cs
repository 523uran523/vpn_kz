using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Web.Script.Serialization;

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
        // A scratch folder with exactly the ACL rules the application demands for
        // private profiles. No real KzVpnControl data is read or written here.
        private static string SecureFolder(string path)
        {
            Directory.CreateDirectory(path);
            var owner = System.Security.Principal.WindowsIdentity.GetCurrent().User;
            var security = new System.Security.AccessControl.DirectorySecurity();
            security.SetOwner(owner);
            security.SetAccessRuleProtection(true, false);
            foreach (string sid in new[] { owner.Value, "S-1-5-18", "S-1-5-32-544" })
                security.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(
                    new System.Security.Principal.SecurityIdentifier(sid),
                    System.Security.AccessControl.FileSystemRights.FullControl,
                    System.Security.AccessControl.InheritanceFlags.ContainerInherit | System.Security.AccessControl.InheritanceFlags.ObjectInherit,
                    System.Security.AccessControl.PropagationFlags.None,
                    System.Security.AccessControl.AccessControlType.Allow));
            Directory.SetAccessControl(path, security);
            return path;
        }
        private static string FindTrustedEngine(string windowsRoot)
        {
            string packaged = Path.Combine(windowsRoot, "sing-box", "sing-box.exe");
            if (Helper.TrustedEngine(packaged)) return packaged;
            string releases = Path.Combine(windowsRoot, "releases");
            if (Directory.Exists(releases))
                foreach (string path in Directory.GetFiles(releases, "sing-box.exe", SearchOption.AllDirectories))
                    if (Helper.TrustedEngine(path)) return path;
            return null;
        }
        private static Dictionary<string, object> ParseJson(string value)
        {
            return new JavaScriptSerializer { MaxJsonLength = 65536 }.Deserialize<Dictionary<string, object>>(value);
        }
        private static string KzProfileJson()
        {
            var tun = new Dictionary<string, object> {
                { "type", "tun" }, { "tag", "tun-in" },
                { "address", new object[] { "172.19.0.1/30", "fdfe:dcba:9876::1/126" } },
                { "mtu", 1400 }, { "dns_mode", "hijack" },
                { "dns_address", new object[] { "172.19.0.2", "fdfe:dcba:9876::2" } } };
            var tls = new Dictionary<string, object> {
                { "enabled", true }, { "server_name", "kzvk.example.test" },
                { "utls", new Dictionary<string, object> { { "enabled", true }, { "fingerprint", "chrome" } } },
                { "reality", new Dictionary<string, object> { { "enabled", true }, { "public_key", new string('A', 43) }, { "short_id", "0123abcd" } } } };
            var proxy = new Dictionary<string, object> {
                { "type", "vless" }, { "tag", "proxy" }, { "server", "212.19.134.251" }, { "server_port", 443 },
                { "uuid", "11111111-2222-3333-4444-555555555555" }, { "flow", "xtls-rprx-vision" }, { "tls", tls } };
            var root = new Dictionary<string, object> {
                { "log", new Dictionary<string, object> { { "level", "warn" } } },
                { "dns", new Dictionary<string, object> { { "servers", new object[0] } } },
                { "inbounds", new object[] { tun } },
                { "outbounds", new object[] { proxy, new Dictionary<string, object> { { "type", "direct" }, { "tag", "direct" } } } },
                { "route", new Dictionary<string, object> {
                    { "rules", new object[] { new Dictionary<string, object> { { "protocol", "dns" }, { "outbound", "direct" } } } },
                    { "final", "proxy" } } } };
            return new JavaScriptSerializer().Serialize(root);
        }
        private static string VkProfileJson(string address)
        {
            var peer = new byte[32];
            for (int i = 0; i < peer.Length; i++) peer[i] = (byte)(i + 1);
            var vk = new Dictionary<string, object> {
                { "version", 1 }, { "server", "212.19.134.251:56001" },
                { "vk_call_url", "https://vk.ru/call/join/abcdefghijkl" },
                { "peer_public_key", Convert.ToBase64String(peer) },
                { "address", address }, { "dns", new object[] { "1.1.1.1", "1.0.0.1" } }, { "mtu", 1280 } };
            return new JavaScriptSerializer().Serialize(vk);
        }
        private static void RejectedWith(string name, string code, Action action)
        {
            string actual = null;
            try { action(); } catch (EnrollmentSetup.Failure error) { actual = error.Code; }
            Expect(actual == code, name);
        }
        private static bool EffectivelyVisible(DependencyObject node)
        {
            for (DependencyObject current = node; current != null; current = VisualTreeHelper.GetParent(current))
            {
                var element = current as UIElement;
                if (element != null && element.Visibility != Visibility.Visible) return false;
            }
            return true;
        }
        private static double Luminance(Brush brush)
        {
            var solid = brush as SolidColorBrush;
            if (solid == null) throw new Exception("a solid brush is required for contrast checks");
            var color = solid.Color;
            Func<byte, double> channel = value =>
            {
                double scaled = value / 255.0;
                return scaled <= 0.03928 ? scaled / 12.92 : Math.Pow((scaled + 0.055) / 1.055, 2.4);
            };
            return 0.2126 * channel(color.R) + 0.7152 * channel(color.G) + 0.0722 * channel(color.B);
        }
        private static double Contrast(Brush foreground, Brush background)
        {
            double first = Luminance(foreground), second = Luminance(background);
            return (Math.Max(first, second) + 0.05) / (Math.Min(first, second) + 0.05);
        }
        [STAThread] private static int Main(string[] args)
        {
            try
            {
                // All scratch data goes to %TEMP%: the checks must never write into the
                // owner's KzVpnControl folder or leave test profiles beside the previews.
                string scratchRoot = Path.Combine(Path.GetTempPath(), "KzVpnControl-checks-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(scratchRoot);
                string identityFolder = Path.Combine(scratchRoot, "identity");
                Directory.CreateDirectory(identityFolder);
                DeviceIdentity.TestFolderOverride = identityFolder;
                // Registration staging writes private profiles; keep it in a scratch
                // folder with the same ACL rules, never in the owner's KzVpnControl.
                string scratch = SecureFolder(Path.Combine(Path.GetTempPath(), "KzVpnControl-checks-" + Guid.NewGuid().ToString("N")));
                EnrollmentSetup.TestRootOverride = scratch;
                VkRuntime.TestProfileOverride = Path.Combine(scratch, "sing-box-vk-full-v1.json");
                File.WriteAllText(VkRuntime.TestProfileOverride, "{}");
                string helper = Path.GetFullPath(Path.Combine(args[0], "..", "..", "transport", "bin", "kz-vk-full-transport.exe"));
                if (File.Exists(helper)) VkRuntime.TestHelperOverride = helper;
                string engine = FindTrustedEngine(Path.GetFullPath(Path.Combine(args[0], "..")));
                if (engine != null) Settings.TestEngineOverride = engine;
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
                if (engine != null) Expect(Helper.TrustedEngine(defaults.Engine), "working engine matches embedded hash");
                else Console.WriteLine("SKIP working engine hash: no trusted sing-box exists in this checkout; Candidate refusal is checked instead.");
                Expect(!Helper.TrustedEngine(typeof(Checks).Assembly.Location), "changed executable rejected");
                string folder = Path.Combine(scratchRoot, "settings-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, "settings.xml"); var sample = defaults.Copy(); sample.Save(file); var loaded = Settings.Read(file); Expect(loaded.Engine == sample.Engine && loaded.StandardConfig == sample.StandardConfig, "settings round trip");
                string privateProfile = Path.Combine(scratch, "vk-private.json"); File.WriteAllText(privateProfile, "{}");
                sample.VkConfig = privateProfile; sample.Save(file); loaded = Settings.Read(file); Expect(loaded.VkConfig == sample.VkConfig, "atomic settings replacement");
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

                // The deleted VPS-Control tree left a dead helper path in the saved
                // settings. It cannot be used and would block saving the dialog, so a
                // dead optional path is replaced by the bundled component.
                var deadPaths = System.Xml.Linq.XElement.Load(file);
                deadPaths.Element("TurnClient").Value = "C:\\Users\\523ur\\Documents\\MyProjects\\VPN\\VPS-Control\\Transport\\bin\\kz-vk-full-transport.exe";
                deadPaths.Element("VkConfig").Value = "C:\\deleted\\sing-box-vk-full-v1.json";
                deadPaths.Save(file);
                loaded = Settings.Read(file);
                Expect(loaded.TurnClient == VkRuntime.DefaultHelper, "dead helper path falls back to the bundled helper");
                Expect(PathRules.Found(loaded.TurnClient), "fallback helper really exists");
                Expect(loaded.VkConfig == VkRuntime.DefaultProfile, "dead VK profile path falls back to the private default");
                // Validation may still report the ordinary profile before the
                // enrollment section creates it; the optional paths must not.
                string migratedError = PathRules.Validate(loaded);
                Expect(migratedError == null || !migratedError.Contains("Один из выбранных файлов"), "migrated optional paths pass path validation");
                // A path that still exists is never replaced.
                var livePaths = System.Xml.Linq.XElement.Load(file);
                livePaths.Element("TurnClient").Value = VkRuntime.DefaultHelper;
                livePaths.Element("VkConfig").Value = VkRuntime.DefaultProfile;
                livePaths.Save(file);
                loaded = Settings.Read(file);
                Expect(loaded.TurnClient == VkRuntime.DefaultHelper && loaded.VkConfig == VkRuntime.DefaultProfile, "existing paths are preserved");

                // ── EnrollmentSetup (synthetic server answer) ──────────────────
                // These fixtures reproduce the documented answer shape; they are not a
                // live registration and no request, tunnel or route is created.
                string kz = KzProfileJson(), vk = VkProfileJson("10.77.77.4/32");
                string ordinaryJson = EnrollmentSetup.BuildOrdinary(kz);
                var ordinary = ParseJson(ordinaryJson);
                var windowsTun = (Dictionary<string, object>)((System.Collections.IList)ordinary["inbounds"])[0];
                Expect(Convert.ToBoolean(windowsTun["auto_route"]) && Convert.ToBoolean(windowsTun["strict_route"]), "enrolled ordinary profile enables Windows routing");
                Expect(Convert.ToString(windowsTun["interface_name"]) == EnrollmentSetup.OrdinaryInterface, "enrolled ordinary profile names the interface");
                Expect(!windowsTun.ContainsKey("dns_mode"), "runtime-only dns_mode is removed for Windows");
                Expect(EnrollmentSetup.BuildOrdinary(kz) == ordinaryJson, "ordinary profile transformation is deterministic");
                RejectedWith("changed server is rejected", "invalid_kz_profile", delegate { EnrollmentSetup.BuildOrdinary(kz.Replace("\"212.19.134.251\"", "\"212.19.134.250\"")); });
                RejectedWith("extra top-level key is rejected", "invalid_answer", delegate { EnrollmentSetup.BuildOrdinary(kz.Replace("\"route\":", "\"extra\":1,\"route\":")); });
                RejectedWith("truncated JSON is rejected", "invalid_answer", delegate { EnrollmentSetup.BuildOrdinary(kz.Substring(0, kz.Length / 2)); });

                string transportJson = EnrollmentSetup.BuildTransport(vk);
                var transport = ParseJson(transportJson);
                Expect(Convert.ToInt32(transport["version"]) == 1, "transport version 1");
                Expect((string)transport["listen"] == "127.0.0.1:19090" && (string)transport["client"] == "127.0.0.1:19091", "transport loopback pair");
                Expect((string)transport["server"] == "212.19.134.251:56001", "transport relay address");
                Expect(Convert.ToInt32(transport["num_conns"]) == 1 && (string)transport["credential_mode"] == "anonymous-link" && (bool)transport["allow_anonymous_link"], "transport anonymous link mode");
                Expect(!transportJson.Contains(DeviceIdentity.PrivateKeyBase64), "transport configuration contains no device private key");

                string diagnosticJson = EnrollmentSetup.BuildDiagnostic(vk);
                string builtFullJson = VkFullProfile.Build(diagnosticJson, Path.Combine(scratch, "kz-vk-full-transport.exe"), "Ethernet", "192.168.1.1");
                var builtFull = ParseJson(builtFullJson);
                var fullTun = (Dictionary<string, object>)((System.Collections.IList)builtFull["inbounds"])[0];
                Expect(!fullTun.ContainsKey("dns_mode"), "full VK profile omits unsupported dns_mode for sing-box 1.14.1");
                Expect(true, "diagnostic profile is accepted by the reviewed full-profile builder");

                // A re-registration can issue another address, so the generated full
                // profile on disk no longer matches the new diagnostic baseline. The
                // builder must report exactly InvalidDataException for that, which is
                // what lets Prepare regenerate the file instead of failing VK forever.
                string movedDiagnostic = EnrollmentSetup.BuildDiagnostic(VkProfileJson("10.77.77.8/32"));
                string movedHelper = Path.Combine(scratch, "kz-vk-full-transport.exe");
                string movedFull = VkFullProfile.Build(movedDiagnostic, movedHelper, "Ethernet", "192.168.1.1");
                bool staleBaselineRejected = false;
                try { VkFullProfile.Validate(movedFull, diagnosticJson, movedHelper, "Ethernet", "192.168.1.1"); }
                catch (InvalidDataException) { staleBaselineRejected = true; }
                Expect(staleBaselineRejected, "a full profile built for a new address is reported as InvalidDataException against the old baseline");
                Expect(VkFullProfile.Build(movedDiagnostic, movedHelper, "Ethernet", "192.168.1.1") == movedFull, "the issued address flows into the generated full profile");

                Expect(EnrollmentSetup.IssuedAddress("10.77.77.2/32") && EnrollmentSetup.IssuedAddress("10.77.77.5/32"), "issued addresses inside the reviewed range");
                // The server pool runs up to .254 and skips taken addresses, so a real
                // answer may be .8 or .12. Rejecting those broke live registration.
                Expect(EnrollmentSetup.IssuedAddress("10.77.77.8/32") && EnrollmentSetup.IssuedAddress("10.77.77.254/32"), "addresses above the old four-address window are accepted");
                Expect(!EnrollmentSetup.IssuedAddress("10.77.77.1/32") && !EnrollmentSetup.IssuedAddress("10.77.77.255/32") && !EnrollmentSetup.IssuedAddress("10.77.77.4/31"), "backend, broadcast and non-/32 addresses are rejected");
                Expect(!EnrollmentSetup.IssuedAddress("10.77.78.4/32") && !EnrollmentSetup.IssuedAddress("192.168.1.4/32"), "foreign subnets are rejected");
                // The VK profile builder must accept exactly what the enrollment accepts,
                // otherwise a valid .8 answer fails later when the profile is assembled.
                Expect(VkFullProfile.ClientAddress("10.77.77.8/32") == "10.77.77.8/32" && VkFullProfile.ClientAddress("10.77.77.254/32") == "10.77.77.254/32", "VK profile builder accepts the whole server pool");
                bool foreignAddressRejected = false;
                try { VkFullProfile.ClientAddress("10.77.77.1/32"); } catch (InvalidDataException) { foreignAddressRejected = true; }
                Expect(foreignAddressRejected, "VK profile builder rejects the backend address");
                RejectedWith("mismatched answer address is rejected", "invalid_answer", delegate { EnrollmentSetup.Build(kz, vk, "10.77.77.5/32"); });
                RejectedWith("unknown VK address is rejected", "invalid_vk_profile", delegate { EnrollmentSetup.Build(kz, VkProfileJson("10.77.77.1/32"), ""); });

                EnrollmentSetup.ClearPending();
                Expect(!PathRules.Found(EnrollmentSetup.PendingPath), "no stale journal before the test");
                EnrollmentSetup.Journal(kz, vk, "10.77.77.4/32");
                Expect(PathRules.Found(EnrollmentSetup.PendingPath), "journal is written before staging");
                string journal = File.ReadAllText(EnrollmentSetup.PendingPath);
                Expect(!journal.Contains(DeviceIdentity.PrivateKeyBase64), "journal never stores the device private key");
                Expect(!journal.Contains("KZVK-"), "journal never stores a registration key");
                var pending = ParseJson(journal);
                Expect((string)pending["kz_profile"] == kz && (string)pending["vk_profile"] == vk, "journal keeps the raw server answer");
                EnrollmentSetup.Pending recovered = EnrollmentSetup.ReadPending();
                Expect(recovered != null && recovered.Address == "10.77.77.4/32", "pending answer is re-staged without the server");
                Expect(PathRules.Found(EnrollmentSetup.OrdinaryPath) && PathRules.Found(EnrollmentSetup.DiagnosticPath) && PathRules.Found(EnrollmentSetup.TransportPath), "recovery writes all three files");
                EnrollmentSetup.ClearPending();
                Expect(!PathRules.Found(EnrollmentSetup.PendingPath), "applied journal is cleared");

                // The single-use key must never be lost to a rejected answer: the raw
                // text is journaled before any validation, so it stays inspectable.
                EnrollmentSetup.Journal("{\"unexpected\":1}", vk, "");
                string rawJournal = File.ReadAllText(EnrollmentSetup.PendingPath);
                Expect(rawJournal.Contains("\"unexpected\\\":1"), "a rejected answer is still journaled verbatim");
                Expect(EnrollmentSetup.ReadPending() == null, "an unusable journal is not applied");
                EnrollmentSetup.ClearPending();
                Expect(!PathRules.Found(EnrollmentSetup.PendingPath), "rejected journal can be discarded");

                EnrollmentSetup.Prepared prepared = EnrollmentSetup.Prepare(kz, vk, "10.77.77.4/32");
                Expect(prepared.Address == "10.77.77.4/32" && prepared.Fingerprint.Length == 64, "prepare reports the issued address and a SHA-256 fingerprint");
                Expect(Path.GetFileName(prepared.OrdinaryPath) == EnrollmentSetup.OrdinaryName && Path.GetFileName(prepared.TransportPath) == EnrollmentSetup.TransportName, "prepared files use the documented names");
                if (engine != null)
                {
                    Settings candidate = EnrollmentSetup.Candidate(defaults, prepared);
                    Expect(candidate.StandardConfig == prepared.OrdinaryPath, "candidate adopts the enrolled ordinary profile");
                    Expect(candidate.StandardConfigHash == Settings.HashFile(prepared.OrdinaryPath), "candidate records the enrolled profile hash");
                    Expect(candidate.TurnClient == VkRuntime.DefaultHelper && candidate.VkConfig == VkRuntime.DefaultProfile, "candidate adopts the bundled helper and private VK profile");
                    Expect(candidate.VkConnections == 4 && !candidate.VkUdp, "candidate keeps the TCP4 transport");
                    Expect(defaults.StandardConfig != prepared.OrdinaryPath, "candidate does not mutate the current settings");
                    Expect(PathRules.Validate(candidate) == null, "candidate passes the settings validator");
                    Settings trusted = candidate.Copy();
                    Expect(trusted.TrustsStandardConfig(), "recorded profile hash is trusted");
                    File.AppendAllText(prepared.OrdinaryPath, " ");
                    Expect(!trusted.TrustsStandardConfig(), "a modified ordinary profile is rejected");
                    EnrollmentSetup.Stage(kz, vk, "10.77.77.4/32");
                    Expect(trusted.TrustsStandardConfig(), "re-staged ordinary profile is trusted again");
                }
                else
                {
                    bool refused = false;
                    try { EnrollmentSetup.Candidate(defaults, prepared); }
                    catch (EnrollmentSetup.Failure error) { refused = error.Code == "engine_missing"; }
                    Expect(refused, "without a trusted engine the candidate is refused, not half-applied");
                }

                // Candidate leaves VkConfig empty when the full VK profile has not been
                // created yet (first start), so the settings validator does not complain
                // about a missing file. The runtime falls back to the same default path.
                string noProfile = Path.Combine(scratch, "no-such-profile.json");
                VkRuntime.TestProfileOverride = noProfile;
                var candidateEmpty = EnrollmentSetup.Candidate(defaults.Copy(), prepared);
                Expect(candidateEmpty.VkConfig == "", "candidate keeps VkConfig empty when full profile missing");
                VkRuntime.TestProfileOverride = Path.Combine(scratch, "sing-box-vk-full-v1.json");
                File.WriteAllText(VkRuntime.TestProfileOverride, "{}");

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
                Expect(EnrollClient.ValidCallUrl(EnrollClient.NormalizeCallUrl("abc123456789")), "bare call id is accepted and normalized");
                Expect(EnrollClient.ValidCallUrl(EnrollClient.NormalizeCallUrl("Mygtm_QO0qVCatJQlXMqgMbldJYKz_Fnt8a8")), "long call id accepted");
                Expect(!EnrollClient.ValidCallUrl(EnrollClient.NormalizeCallUrl("abc")), "too short bare id rejected");
                Expect(EnrollClient.Message("unknown_key") == "Ключ не найден. Проверьте ввод.", "message unknown_key");
                Expect(EnrollClient.Message("network_error") == "Нет связи с сервером регистрации.", "message network_error");
                Expect(EnrollClient.Message("invalid_request") == "Проверьте ключ и ссылку на звонок.", "message invalid_request");
                Expect(EnrollClient.Message("answer_lost").Contains("Сервер принял ключ"), "message answer_lost");
                Expect(EnrollClient.Message("key_already_used").Contains("Получите новый"), "message key_already_used");
                Expect(EnrollClient.Message("unexpected_kz_inbound") == "Конфигурация сервера неожиданно изменилась.", "message unexpected_kz_inbound");
                Expect(EnrollClient.Message("invalid_kz_profile").Contains("Профили не изменены"), "message invalid_kz_profile");
                Expect(EnrollClient.Message("invalid_vk_profile").Contains("Профили не изменены"), "message invalid_vk_profile");
                Expect(EnrollClient.Message("prepare_failed").Contains("Прежняя настройка не изменена"), "message prepare_failed");
                Expect(EnrollClient.Message("journal_failed").Contains("Ключ уже использован"), "message journal_failed");
                Expect(EnrollClient.Message("private_folder").Contains("Ключ использован"), "message private_folder");
                Expect(EnrollClient.Message("engine_running").Contains("Остановите VPN"), "message engine_running");
                Expect(EnrollClient.Message("engine_missing").Contains("sing-box"), "message engine_missing");
                Expect(EnrollClient.Message("helper_missing").Contains("VK-транспорт"), "message helper_missing");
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

                // When ClaudeWatch is off in settings, no Claude button or status remains visible on the main screen.
                var noWatchSettings = defaults.Copy(); noWatchSettings.ClaudeWatch = false;
                var mainNoWatch = new MainWindow(noWatchSettings, true, null);
                var hiddenClaudeButtons = Children<Button>(mainNoWatch.Surface).Where(b => (b.ToolTip as string ?? "").Contains("Claude")).ToList();
                Expect(hiddenClaudeButtons.All(b => b.Visibility == Visibility.Collapsed), "Claude button is collapsed when ClaudeWatch is off");
                Expect(!Children<TextBlock>(mainNoWatch.Surface).Any(t => t.Text.IndexOf("Claude", StringComparison.OrdinalIgnoreCase) >= 0), "no Claude text shown on main screen when ClaudeWatch is off");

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
                // Registration text must be readable in the shipped theme: a field the
                // owner cannot see is a broken registration, not a cosmetic defect.
                var keyField = connFields[0]; var callField = connFields[1];
                foreach (var field in new[] { keyField, callField })
                {
                    Expect(field.Height >= 42, "registration field is at least 42 px high");
                    Expect(field.FontSize >= 13, "registration field font is readable");
                    Expect(field.Padding.Top == 0 && field.Padding.Bottom == 0, "registration field has no vertical padding");
                    Expect(field.VerticalContentAlignment == VerticalAlignment.Center, "registration field is vertically centred");
                    Expect(field.CaretBrush != null, "registration field caret is visible");
                    Expect(Contrast(field.Foreground, field.Background) >= 7, "registration field contrast is at least 7:1");
                    Expect(EffectivelyVisible(field), "registration field is visible without opening manual paths");
                }
                Expect(!EffectivelyVisible(connFields[2]), "manual paths stay collapsed until requested");
                var line = new TextBlock { Text = "KZVK-ABCD-EFGH-JKLM", FontSize = keyField.FontSize, FontFamily = keyField.FontFamily };
                line.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                Expect(line.DesiredSize.Height + keyField.Padding.Top + keyField.Padding.Bottom + 2 < keyField.Height, "registration line fits inside the field");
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
                Expect(connButtons.Any(b => (b.Content as string) == "Дополнительные пути (вручную)"), "manual path section is reachable");
                Expect(connButtons.Where(b => (b.Content as string) == "Вставить").All(b => !b.IsEnabled), "preview paste buttons are inert");
                conn.Surface.Measure(new Size(480, 856)); conn.Surface.Arrange(new Rect(0, 0, 480, 856)); conn.Surface.UpdateLayout();
                var connScroll = Children<ScrollViewer>(conn.Surface).First(s => s.Content is StackPanel);
                Expect(connScroll.ScrollableHeight <= 0, "registration form fits without scrolling");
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
                Expect(ConnectionWindow.FormatKey("kzvk 2345 6789 abcd") == "KZVK-2345-6789-ABCD", "FormatKey accepts spaces");
                Expect(!EnrollClient.ValidKey(ConnectionWindow.FormatKey("KZVK-2345-6789-ABCDX")), "FormatKey preserves extra input for rejection");
                Expect(!EnrollClient.ValidKey(ConnectionWindow.FormatKey("KZVK-2345-6789-ABC!D")), "FormatKey preserves invalid input for rejection");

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
                // A dead optional path is replaced on load, so the round-trip case uses
                // files that exist — exactly what the dialog's validator accepts.
                string editedTurn = Path.Combine(scratch, "edited-turn.exe"); File.WriteAllText(editedTurn, "stub");
                string editedVk = Path.Combine(scratch, "edited-vk.json"); File.WriteAllText(editedVk, "{}");
                edits["Клиент TURN"].Text = editedTurn;
                edits["Профиль VK"].Text = editedVk;
                var edited = conn.CandidatePaths();
                Expect(edited.Engine == edits["Клиент sing-box.exe"].Text && edited.StandardConfig == edits["Профиль обычного VPN"].Text && edited.WireGuard == defaults.WireGuard && edited.TurnClient == edits["Клиент TURN"].Text && edited.VkConfig == edits["Профиль VK"].Text, "four edited paths flow to settings; legacy WireGuard path retained");
                string editedFolder = Path.Combine(scratchRoot, "edited-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(editedFolder);
                string editedFile = Path.Combine(editedFolder, "settings.xml"); edited.Save(editedFile); var editedReloaded = Settings.Read(editedFile);
                Expect(editedReloaded.Engine == edited.Engine && editedReloaded.StandardConfig == edited.StandardConfig && editedReloaded.WireGuard == edited.WireGuard && editedReloaded.TurnClient == edited.TurnClient && editedReloaded.VkConfig == edited.VkConfig, "edited paths round trip without changing the selected engine");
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
                // Scratch profiles are test data, not owner data: remove them on success.
                try { Directory.Delete(scratchRoot, true); } catch { }
                try { Directory.Delete(scratch, true); } catch { }
                Console.WriteLine("Read-only UI and synthetic checks: " + count + " passed. No tunnel/Claude operations invoked."); return 0;
            }
            catch (Exception e) { Console.WriteLine("FAIL " + e.GetType().Name + ": " + e.Message); return 1; }
        }
    }
}
