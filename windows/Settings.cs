using System;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace KzVpn
{
    internal sealed class Settings
    {
        internal string Engine, StandardConfig, WireGuard, TurnClient, VkConfig;
        // SHA-256 of the ordinary profile this installation adopted after a verified
        // registration. Empty keeps the historic pinned reference profile.
        internal string StandardConfigHash;
        // The owner's long-standing reference profile. It stays accepted so an
        // existing installation keeps working exactly as before.
        internal const string ReferenceProfileHash = "0819916F64F4B1537C9974E788FF34BB9F46C2ED10C7FCED7D093A8C10BF3378";
#if KZVPN_CHECKS
        internal static string TestEngineOverride;
#endif
        internal int VkConnections; // 0: preserve the existing private transport profile.
        internal bool VkUdp;
        // Owner-controlled local watch. When off, no Claude filters are applied by
        // this app and Claude processes never block VPN operations.
        internal bool ClaudeWatch = true;
        internal int VkVariant; // Runtime selection only; never replaces saved paths or tuning.
        internal string VkArguments()
        {
            VkVariants.Name(VkVariant);
            return " -connections 4 -transport tcp";
        }
        private static string ProfileFolder()
        {
            string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (String.IsNullOrWhiteSpace(profile)) profile = Environment.GetEnvironmentVariable("USERPROFILE");
            if (String.IsNullOrWhiteSpace(profile)) throw new IOException("Папка пользователя недоступна.");
            return PathRules.Normalize(profile);
        }
        internal static string StorePath
        {
            get
            {
                string folder = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (String.IsNullOrWhiteSpace(folder)) folder = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                if (String.IsNullOrWhiteSpace(folder)) folder = Path.Combine(ProfileFolder(), "AppData", "Local");
                return Path.Combine(PathRules.Normalize(folder), "KzVpnControl", "settings.xml");
            }
        }
        // Public application runtime is packaged beside KZ-VPN.exe. Profiles, device
        // identity and other private data deliberately remain outside this folder.
        internal static string PackageRoot { get { return PathRules.Normalize(Path.GetDirectoryName(Program.Self)); } }
        internal static string BundledEngine
        {
            get
            {
#if KZVPN_CHECKS
                if (!String.IsNullOrWhiteSpace(TestEngineOverride)) return PathRules.Normalize(TestEngineOverride);
#endif
                return Path.Combine(PackageRoot, "sing-box", "sing-box.exe");
            }
        }
        // The exact profile bytes this installation is allowed to run in VK mode.
        // An empty recorded hash falls back to the reference profile, so existing
        // settings never gain or lose trust by being loaded.
        internal bool TrustsStandardConfig()
        {
            try
            {
                if (!PathRules.Found(StandardConfig)) return false;
                using (var file = File.OpenRead(StandardConfig)) using (var sha = System.Security.Cryptography.SHA256.Create())
                {
                    string hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                    string recorded = (StandardConfigHash ?? "").Trim();
                    return String.Equals(hash, ReferenceProfileHash, StringComparison.OrdinalIgnoreCase) ||
                        recorded.Length == 64 && String.Equals(hash, recorded, StringComparison.OrdinalIgnoreCase);
                }
            }
            catch { return false; }
        }
        internal static string HashFile(string path)
        {
            using (var file = File.OpenRead(path)) using (var sha = System.Security.Cryptography.SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
        }
        internal static Settings Defaults()
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (String.IsNullOrWhiteSpace(programs)) programs = Environment.GetEnvironmentVariable("ProgramFiles");
            return VkDefaults(new Settings { Engine = BundledEngine, StandardConfig = EnrolledOrdinary(),
                WireGuard = String.IsNullOrWhiteSpace(programs) ? "" : Path.Combine(programs, "WireGuard", "wireguard.exe"), TurnClient = "", VkConfig = "" });
        }
        // A device that was registered on this computer has a verified profile in the
        // private folder. It becomes the default only when nothing else was selected.
        private static string EnrolledOrdinary()
        {
            try
            {
                string path = EnrollmentSetup.OrdinaryPath;
                return PathRules.Found(path) ? path : "";
            }
            catch { return ""; }
        }
        private static Settings VkDefaults(Settings value)
        {
            // Keep an existing engine path so a running older installation remains
            // identifiable. New installations use the bundled engine by default.
            // Fill only empty settings. Never discard a user's selected profile.
            // Migrate only the exact former diagnostic binary: it cannot run full-mode DNS.
            try
            {
                if (!String.IsNullOrWhiteSpace(value.TurnClient) && (Path.GetFileName(value.TurnClient).Equals("kz-vk-transport.exe", StringComparison.OrdinalIgnoreCase) || Path.GetFileName(value.TurnClient).Equals("kz-vk-full-transport.exe", StringComparison.OrdinalIgnoreCase)))
                    using (var file = File.OpenRead(value.TurnClient)) using (var sha = System.Security.Cryptography.SHA256.Create())
                    {
                        string hash = BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "");
                        if (hash == "58B420D4206E10246C1075145B0FFE024351BA06E4089ADA11CE760F8D839457" || hash == "49A483F7B816E9587C63A9AB72FDDEB56BA3125878DE82E39A314D7370F8C8FE" || hash == "9F09717C0824968F8DD862EB8A1BA4C5B09E4211BD050862CCCF17CFDEFE47B2" || hash == "AF2127AE41B932D5192B6EB81E1C565B540842F8BF897982451F9BE162F7A021") value.TurnClient = VkRuntime.DefaultHelper;
                    }
            }
            catch { }
            try { if (String.IsNullOrWhiteSpace(value.TurnClient)) value.TurnClient = VkRuntime.DefaultHelper; } catch { }
            // The old VPS-Control tree was deleted. A path that no longer exists cannot
            // be used: PathRules.Validate rejects it and the owner could not even save
            // the dialog. Replace a dead optional path with the bundled component, but
            // only when the replacement really exists — never point at a missing file.
            try
            {
                if (!String.IsNullOrWhiteSpace(value.TurnClient) && !PathRules.Found(value.TurnClient) && PathRules.Found(VkRuntime.DefaultHelper))
                    value.TurnClient = VkRuntime.DefaultHelper;
            }
            catch { }
            try
            {
                if (!String.IsNullOrWhiteSpace(value.VkConfig) && !PathRules.Found(value.VkConfig))
                    value.VkConfig = PathRules.Found(VkRuntime.DefaultProfile) ? VkRuntime.DefaultProfile : "";
            }
            catch { }
            // The full VK profile is written on the first VK start. Until then the
            // setting stays empty and the runtime substitutes the private default;
            // naming a file that does not exist yet would fail path validation.
            try { if (String.IsNullOrWhiteSpace(value.VkConfig) && PathRules.Found(VkRuntime.DefaultProfile)) value.VkConfig = VkRuntime.DefaultProfile; } catch { }
            return value;
        }
        internal Settings Copy() { return (Settings)MemberwiseClone(); }
        internal static Settings Load(out string error)
        {
            error = null;
            try { return File.Exists(StorePath) ? Read(StorePath) : Defaults(); }
            catch { error = "Не удалось прочитать сохранённые пути. Используются стандартные."; return Defaults(); }
        }
        internal static Settings Read(string file)
        {
            using (var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 32768 }))
            {
                XElement root = XElement.Load(reader);
                if (root.Name != "KzVpnSettings") throw new InvalidDataException();
                var defaults = Defaults();
                var result = VkDefaults(new Settings { Engine = Value(root, "Engine", defaults.Engine), StandardConfig = Value(root, "StandardConfig", defaults.StandardConfig),
                    WireGuard = Value(root, "WireGuard", defaults.WireGuard), TurnClient = Value(root, "TurnClient", ""), VkConfig = Value(root, "VkConfig", ""),
                    StandardConfigHash = Text(root, "StandardConfigHash", "") });
                var connections = root.Element("VkConnections"); var udp = root.Element("VkUdp");
                result.VkConnections = connections == null ? 0 : XmlConvert.ToInt32(connections.Value);
                result.VkUdp = udp != null && XmlConvert.ToBoolean(udp.Value);
                // Missing element keeps the historic behaviour: the watch stays on.
                var watch = root.Element("ClaudeWatch");
                result.ClaudeWatch = watch == null || XmlConvert.ToBoolean(watch.Value);
                result.VkArguments(); return result;
            }
        }
        private static string Value(XElement root, string key, string fallback)
        {
            var node = root.Element(key); string value = node == null ? fallback : node.Value;
            return value.Length > 0 ? PathRules.Normalize(value) : value;
        }
        // Plain text values (hashes) are never interpreted as paths.
        private static string Text(XElement root, string key, string fallback)
        {
            var node = root.Element(key); return node == null ? fallback : node.Value.Trim();
        }
        internal void Save(string file)
        {
            VkArguments();
            var root = new XElement("KzVpnSettings", new XAttribute("version", "1"),
                new XElement("Engine", Engine), new XElement("StandardConfig", StandardConfig), new XElement("WireGuard", WireGuard),
                new XElement("TurnClient", TurnClient), new XElement("VkConfig", VkConfig),
                new XElement("StandardConfigHash", StandardConfigHash ?? ""),
                new XElement("VkConnections", VkConnections), new XElement("VkUdp", VkUdp),
                new XElement("ClaudeWatch", ClaudeWatch));
            string directory = Path.GetDirectoryName(file);
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, "settings-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                root.Save(temporary);
                if (File.Exists(file)) File.Replace(temporary, file, null); else File.Move(temporary, file);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
    }
    internal static class VkVariants
    {
        internal const int Count = 2;
        internal static string Name(int index)
        {
            switch (index)
            {
                case 0: case 1: return "VK · TCP ×4";
                default: throw new InvalidDataException("Неизвестный вариант VK.");
            }
        }
        internal static Settings Apply(Settings original, int index)
        {
            if (index < 1 || index >= Count) throw new InvalidDataException("Выберите вариант VK.");
            Settings result = original.Copy(); result.VkVariant = index;
            result.VkConnections = 4; result.VkUdp = false;
            return result;
        }
        internal static string ExpectedHash(Settings value)
        { Name(value.VkVariant); return VkRuntime.FullHelperHash; }
        internal static string HelperPath(Settings value)
        {
            Name(value.VkVariant);
            return String.IsNullOrWhiteSpace(value.TurnClient) ? VkRuntime.DefaultHelper : value.TurnClient;
        }
    }
    internal static class PathRules
    {
        internal static string Normalize(string value)
        {
            value = (value ?? "").Trim();
            if (value.Length == 0) return "";
            if (value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 || value.StartsWith("\\\\") || !Path.IsPathRooted(value))
                throw new ArgumentException("Укажите полный путь к локальному файлу.");
            string full = Path.GetFullPath(value);
            if (full.Length < 3 || full[1] != ':' || full[2] != '\\' || full.IndexOf(':', 2) >= 0)
                throw new ArgumentException("Укажите полный путь к локальному файлу.");
            return full;
        }
        internal static string Quote(string path) { return "\"" + Normalize(path) + "\""; }
        internal static bool Found(string path) { try { return !String.IsNullOrEmpty(Normalize(path)) && File.Exists(path); } catch { return false; } }
        internal static string Validate(Settings settings)
        {
            try
            {
                settings.Engine = Normalize(settings.Engine); settings.StandardConfig = Normalize(settings.StandardConfig);
                settings.WireGuard = Normalize(settings.WireGuard); settings.TurnClient = Normalize(settings.TurnClient);
                settings.VkConfig = Normalize(settings.VkConfig);
            }
            catch (Exception e) { return e.Message; }
            if (!Found(settings.Engine) || !String.Equals(Path.GetFileName(settings.Engine), "sing-box.exe", StringComparison.OrdinalIgnoreCase))
                return "Выберите существующий sing-box.exe.";
            if (!Found(settings.StandardConfig) || !String.Equals(Path.GetExtension(settings.StandardConfig), ".json", StringComparison.OrdinalIgnoreCase))
                return "Выберите существующий JSON обычного режима.";
            foreach (string path in new[] { settings.TurnClient, settings.VkConfig })
                if (path.Length > 0 && !Found(path)) return "Один из выбранных файлов не найден. Исправьте путь или очистите необязательное поле.";
            // The optional default WireGuard path may point to an as-yet uninstalled component.
            return null;
        }
    }
}
