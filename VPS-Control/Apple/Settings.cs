using System;
using System.IO;
using System.Xml;
using System.Xml.Linq;

namespace KzVpn
{
    internal sealed class Settings
    {
        internal string Engine, StandardConfig, WireGuard, TurnClient, VkConfig;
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
        internal static Settings Defaults()
        {
            string root = Path.Combine(ProfileFolder(), "VPS", "Windows");
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (String.IsNullOrWhiteSpace(programs)) programs = Environment.GetEnvironmentVariable("ProgramFiles");
            return VkDefaults(new Settings { Engine = Path.Combine(root, "sing-box", "sing-box.exe"), StandardConfig = Path.Combine(root, "kz-vps-client.json"),
                WireGuard = String.IsNullOrWhiteSpace(programs) ? "" : Path.Combine(programs, "WireGuard", "wireguard.exe"), TurnClient = "", VkConfig = "" });
        }
        private static Settings VkDefaults(Settings value)
        {
            // Fill only empty settings. Never discard a user's selected file.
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
            try { if (String.IsNullOrWhiteSpace(value.VkConfig)) value.VkConfig = VkRuntime.DefaultProfile; } catch { }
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
                    WireGuard = Value(root, "WireGuard", defaults.WireGuard), TurnClient = Value(root, "TurnClient", ""), VkConfig = Value(root, "VkConfig", "") });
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
        internal void Save(string file)
        {
            VkArguments();
            var root = new XElement("KzVpnSettings", new XAttribute("version", "1"),
                new XElement("Engine", Engine), new XElement("StandardConfig", StandardConfig), new XElement("WireGuard", WireGuard),
                new XElement("TurnClient", TurnClient), new XElement("VkConfig", VkConfig),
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
