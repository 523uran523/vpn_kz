using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Web.Script.Serialization;

namespace KzVpn
{
    // Turns one kzvk-enroll answer into the local configurations this Windows client
    // needs: the ordinary sing-box profile, the reviewed diagnostic WireGuard profile
    // and the VK transport configuration. Everything is validated offline; nothing in
    // this class starts a tunnel, touches a route or contacts the network.
    //
    // The registration key is single use, so the raw answer is journaled first. A crash
    // before, during or after the transformation is recoverable from that journal; a
    // crash before the answer is journaled is not, and would require a new key.
    internal static class EnrollmentSetup
    {
        internal const string ServerHost = "212.19.134.251";
        internal const int RelayPort = 56001;
        internal const string DiagnosticName = "sing-box-diagnostic.json";
        internal const string TransportName = "transport.json";
        internal const string OrdinaryName = "kz-profile-windows.json";
        internal const string PendingName = "enrollment-pending.json";
        internal const string OrdinaryInterface = "KZ-VPN";
        private const int Limit = 65536;
        private static readonly string[] TunAddress = { "172.19.0.1/30", "fdfe:dcba:9876::1/126" };
        private static readonly string[] TunDns = { "172.19.0.2", "fdfe:dcba:9876::2" };

        internal sealed class Failure : Exception
        {
            internal readonly string Code;
            internal Failure(string code) : base(code) { Code = code; }
        }
        internal sealed class Prepared
        {
            internal string OrdinaryPath, DiagnosticPath, TransportPath, Address, Fingerprint;
        }
        internal sealed class Pending
        {
            internal int Version;
            internal string Address, KzProfile, VkProfile;
            internal Prepared Files;
        }

#if KZVPN_CHECKS
        private static string testRoot;
        internal static string TestRootOverride
        {
            set { testRoot = value; }
        }
#endif
        internal static string Root
        {
            get
            {
#if KZVPN_CHECKS
                if (!String.IsNullOrWhiteSpace(testRoot)) { Directory.CreateDirectory(testRoot); return PathRules.Normalize(testRoot); }
#endif
                return VkRuntime.PrivateRoot();
            }
        }
        internal static string OrdinaryPath { get { return Path.Combine(Root, OrdinaryName); } }
        internal static string DiagnosticPath { get { return Path.Combine(Root, DiagnosticName); } }
        internal static string TransportPath { get { return Path.Combine(Root, TransportName); } }
        internal static string PendingPath { get { return Path.Combine(Root, PendingName); } }
        internal static bool HasPrepared
        {
            get
            {
                try { return PathRules.Found(OrdinaryPath) && PathRules.Found(DiagnosticPath) && PathRules.Found(TransportPath); }
                catch { return false; }
            }
        }

        // ── Validation and transformation (pure) ─────────────────────────────────

        internal static Prepared Build(string kzJson, string vkJson, string address)
        {
            var prepared = new Prepared();
            string ordinary = BuildOrdinary(kzJson);
            var vk = ReadVk(vkJson);
            string issued = Convert.ToString(vk["address"], CultureInfo.InvariantCulture);
            if (!String.IsNullOrEmpty(address) && !String.Equals(address.Trim(), issued, StringComparison.Ordinal))
                throw new Failure("invalid_answer");
            string privateKey;
            try { privateKey = DeviceIdentity.PrivateKeyBase64; }
            catch (Exception error) { throw new Failure(error is InvalidDataException ? "device_key_file" : "device_key_local"); }
            string peer = Convert.ToString(vk["peer_public_key"], CultureInfo.InvariantCulture);
            string callUrl = Convert.ToString(vk["vk_call_url"], CultureInfo.InvariantCulture);
            prepared.Address = issued;
            prepared.Fingerprint = Fingerprint(ordinary, peer, issued, callUrl);
            // The diagnostic profile is produced by the reviewed template and read back
            // through the same strict parser the runtime uses before a tunnel starts.
            VkFullProfile.BuildDiagnostic(privateKey, peer, issued);
            return prepared;
        }

        internal static string BuildOrdinary(string kzJson)
        {
            var root = Parse(kzJson);
            RequireKeys(root, "log", "dns", "inbounds", "outbounds", "route");
            var inbounds = Items(root["inbounds"]);
            if (inbounds.Count != 1) throw new Failure("invalid_kz_profile");
            var tun = Map(inbounds[0]);
            RequireKeys(tun, "type", "tag", "address", "mtu", "dns_mode", "dns_address");
            if (Str(tun, "type") != "tun" || Str(tun, "tag") != "tun-in") throw new Failure("invalid_kz_profile");
            var addresses = Items(tun["address"]);
            if (addresses.Count != TunAddress.Length) throw new Failure("invalid_kz_profile");
            for (int i = 0; i < TunAddress.Length; i++)
                if (!String.Equals(addresses[i] as string, TunAddress[i], StringComparison.Ordinal)) throw new Failure("invalid_kz_profile");
            var dnsAddresses = Items(tun["dns_address"]);
            if (dnsAddresses.Count != TunDns.Length) throw new Failure("invalid_kz_profile");
            for (int i = 0; i < TunDns.Length; i++)
                if (!String.Equals(dnsAddresses[i] as string, TunDns[i], StringComparison.Ordinal)) throw new Failure("invalid_kz_profile");
            int mtu = Number(tun["mtu"]);
            if (mtu < 1000 || mtu > 1500) throw new Failure("invalid_kz_profile");
            if (Str(tun, "dns_mode") != "hijack") throw new Failure("invalid_kz_profile");

            var outbounds = Items(root["outbounds"]);
            if (outbounds.Count != 2) throw new Failure("invalid_kz_profile");
            var proxy = Map(outbounds[0]); var direct = Map(outbounds[1]);
            RequireKeys(proxy, "type", "tag", "server", "server_port", "uuid", "flow", "tls");
            RequireKeys(direct, "type", "tag");
            if (Str(proxy, "type") != "vless" || Str(proxy, "tag") != "proxy") throw new Failure("invalid_kz_profile");
            if (Str(proxy, "server") != ServerHost || Number(proxy["server_port"]) != 443) throw new Failure("invalid_kz_profile");
            if (Str(proxy, "flow") != "xtls-rprx-vision") throw new Failure("invalid_kz_profile");
            if (!ValidUuid(Str(proxy, "uuid"))) throw new Failure("invalid_kz_profile");
            if (Str(direct, "type") != "direct" || Str(direct, "tag") != "direct") throw new Failure("invalid_kz_profile");
            var tls = Map(proxy["tls"]);
            RequireKeys(tls, "enabled", "server_name", "utls", "reality");
            if (!Flag(tls, "enabled")) throw new Failure("invalid_kz_profile");
            if (String.IsNullOrEmpty(Str(tls, "server_name"))) throw new Failure("invalid_kz_profile");
            var utls = Map(tls["utls"]);
            RequireKeys(utls, "enabled", "fingerprint");
            if (!Flag(utls, "enabled") || Str(utls, "fingerprint") != "chrome") throw new Failure("invalid_kz_profile");
            var reality = Map(tls["reality"]);
            RequireKeys(reality, "enabled", "public_key", "short_id");
            if (!Flag(reality, "enabled")) throw new Failure("invalid_kz_profile");
            if (!UrlSafeKey(Str(reality, "public_key"))) throw new Failure("invalid_kz_profile");
            if (!HexId(Str(reality, "short_id"))) throw new Failure("invalid_kz_profile");
            var route = Map(root["route"]);
            if (Str(route, "final") != "proxy") throw new Failure("invalid_kz_profile");
            if (Items(route["rules"]).Count == 0) throw new Failure("invalid_kz_profile");

            // Windows creates the tunnel itself, so the ordinary profile needs the
            // routing switches the Android VpnService supplied at runtime.
            tun.Remove("dns_mode");
            tun["auto_route"] = true;
            tun["strict_route"] = true;
            tun["interface_name"] = OrdinaryInterface;
            return Serializer().Serialize(root);
        }

        internal static string BuildTransport(string vkJson)
        {
            var vk = ReadVk(vkJson);
            var transport = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "version", 1 }, { "listen", "127.0.0.1:19090" }, { "client", "127.0.0.1:19091" },
                { "server", ServerHost + ":" + RelayPort.ToString(CultureInfo.InvariantCulture) },
                { "vk_call_url", Convert.ToString(vk["vk_call_url"], CultureInfo.InvariantCulture) },
                { "num_conns", 1 }, { "credential_mode", "anonymous-link" }, { "allow_anonymous_link", true }
            };
            return Serializer().Serialize(transport);
        }

        internal static string BuildDiagnostic(string vkJson)
        {
            var vk = ReadVk(vkJson);
            string privateKey;
            try { privateKey = DeviceIdentity.PrivateKeyBase64; }
            catch (Exception error) { throw new Failure(error is InvalidDataException ? "device_key_file" : "device_key_local"); }
            return VkFullProfile.BuildDiagnostic(privateKey, Convert.ToString(vk["peer_public_key"], CultureInfo.InvariantCulture),
                Convert.ToString(vk["address"], CultureInfo.InvariantCulture));
        }

        private static Dictionary<string, object> ReadVk(string vkJson)
        {
            var vk = Parse(vkJson);
            RequireKeys(vk, "version", "server", "vk_call_url", "peer_public_key", "address", "dns", "mtu");
            if (Number(vk["version"]) != 1) throw new Failure("invalid_vk_profile");
            if (Str(vk, "server") != ServerHost + ":" + RelayPort.ToString(CultureInfo.InvariantCulture)) throw new Failure("invalid_vk_profile");
            string callUrl = Str(vk, "vk_call_url");
            if (!EnrollClient.ValidCallUrl(callUrl) || EnrollClient.NormalizeCallUrl(callUrl) != callUrl) throw new Failure("invalid_vk_profile");
            if (!WireGuardKey(Str(vk, "peer_public_key"))) throw new Failure("invalid_vk_profile");
            string address = Str(vk, "address");
            if (!IssuedAddress(address)) throw new Failure("invalid_vk_profile");
            var dns = Items(vk["dns"]);
            if (dns.Count < 1 || dns.Count > 2) throw new Failure("invalid_vk_profile");
            foreach (object item in dns)
            {
                string text = item as string;
                System.Net.IPAddress ip;
                if (text == null || !System.Net.IPAddress.TryParse(text, out ip) || ip.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || ip.ToString() != text)
                    throw new Failure("invalid_vk_profile");
            }
            if (Number(vk["mtu"]) != 1280) throw new Failure("invalid_vk_profile");
            return vk;
        }

        // The service allocates from 10.77.77.4 up to 10.77.77.254 and skips taken
        // addresses, so a device can legitimately receive .8, .12 and so on. The
        // client accepts the whole host range of the pool (the backend keeps .1)
        // instead of a hard-coded four-address window that rejected real answers.
        internal static bool IssuedAddress(string value)
        {
            if (value == null || !value.EndsWith("/32", StringComparison.Ordinal)) return false;
            string[] parts = value.Substring(0, value.Length - 3).Split('.');
            if (parts.Length != 4 || parts[0] != "10" || parts[1] != "77" || parts[2] != "77") return false;
            int last;
            if (!Int32.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out last)) return false;
            return last >= 2 && last <= 254;
        }
        private static bool ValidUuid(string value)
        {
            if (value == null || value.Length != 36) return false;
            for (int i = 0; i < value.Length; i++)
            {
                if (i == 8 || i == 13 || i == 18 || i == 23) { if (value[i] != '-') return false; continue; }
                char symbol = value[i];
                if (!(symbol >= '0' && symbol <= '9' || symbol >= 'a' && symbol <= 'f' || symbol >= 'A' && symbol <= 'F')) return false;
            }
            return true;
        }
        private static bool WireGuardKey(string value)
        {
            if (value == null || value.Length != 44) return false;
            try
            {
                byte[] raw = Convert.FromBase64String(value);
                if (raw.Length != 32 || Convert.ToBase64String(raw) != value) return false;
                foreach (byte b in raw) if (b != 0) return true;
                return false;
            }
            catch { return false; }
        }
        private static bool UrlSafeKey(string value)
        {
            if (value == null || value.Length != 43) return false;
            foreach (char symbol in value)
                if (!(symbol >= 'A' && symbol <= 'Z' || symbol >= 'a' && symbol <= 'z' || symbol >= '0' && symbol <= '9' || symbol == '-' || symbol == '_')) return false;
            return true;
        }
        private static bool HexId(string value)
        {
            if (value == null || value.Length < 1 || value.Length > 16) return false;
            foreach (char symbol in value)
                if (!(symbol >= '0' && symbol <= '9' || symbol >= 'a' && symbol <= 'f' || symbol >= 'A' && symbol <= 'F')) return false;
            return true;
        }
        private static void RequireKeys(Dictionary<string, object> map, params string[] expected)
        {
            if (map.Count != expected.Length) throw new Failure("invalid_answer");
            foreach (string key in expected) if (!map.ContainsKey(key)) throw new Failure("invalid_answer");
        }
        private static Dictionary<string, object> Map(object value)
        {
            var map = value as Dictionary<string, object>;
            if (map == null) throw new Failure("invalid_answer");
            return map;
        }
        private static List<object> Items(object value)
        {
            var list = value as System.Collections.ArrayList;
            if (list == null) throw new Failure("invalid_answer");
            var result = new List<object>(list.Count);
            foreach (object item in list) result.Add(item);
            return result;
        }
        private static string Str(Dictionary<string, object> map, string key)
        {
            string value = map[key] as string;
            if (value == null) throw new Failure("invalid_answer");
            return value;
        }
        private static bool Flag(Dictionary<string, object> map, string key)
        {
            object value = map[key];
            if (!(value is bool)) throw new Failure("invalid_answer");
            return (bool)value;
        }
        private static int Number(object value)
        {
            if (value is int) return (int)value;
            if (value is long) return checked((int)(long)value);
            if (value is decimal) return checked((int)(decimal)value);
            throw new Failure("invalid_answer");
        }
        private static Dictionary<string, object> Parse(string json)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > Limit) throw new Failure("invalid_answer");
            try
            {
                var parsed = new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 16 }.Deserialize<Dictionary<string, object>>(json);
                if (parsed == null) throw new Failure("invalid_answer");
                return parsed;
            }
            catch (Failure) { throw; }
            catch { throw new Failure("invalid_answer"); }
        }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = Limit, RecursionLimit = 32 }; }
        private static string Fingerprint(string ordinary, string peer, string address, string callUrl)
        {
            using (var sha = System.Security.Cryptography.SHA256.Create())
            {
                byte[] bytes = sha.ComputeHash(Encoding.UTF8.GetBytes(ordinary + "\n" + peer + "\n" + address + "\n" + callUrl));
                return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
            }
        }

        // ── Journal and staging ──────────────────────────────────────────────────

        // Journals the raw answer before any validation or transformation. The key is
        // single use, so even an answer this build rejects must stay inspectable: a
        // server field added tomorrow would otherwise burn the key with nothing kept.
        internal static void Journal(string kzJson, string vkJson, string address)
        {
            if (kzJson == null || kzJson.Length > Limit || vkJson == null || vkJson.Length > Limit)
                throw new Failure("journal_failed");
            var pending = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                { "version", 1 }, { "created_utc", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture) },
                { "address", address ?? "" }, { "kz_profile", kzJson }, { "vk_profile", vkJson }
            };
            WriteAtomic(PendingPath, Serializer().Serialize(pending));
        }

        // Writes the three runtime configurations. Any failure leaves the previous
        // files untouched, because each one is replaced atomically.
        internal static Prepared Stage(string kzJson, string vkJson, string address)
        {
            var prepared = Build(kzJson, vkJson, address);
            string ordinary = BuildOrdinary(kzJson);
            string diagnostic = BuildDiagnostic(vkJson);
            string transport = BuildTransport(vkJson);
            WriteAtomic(prepared.OrdinaryPath = OrdinaryPath, ordinary);
            WriteAtomic(prepared.DiagnosticPath = DiagnosticPath, diagnostic);
            WriteAtomic(prepared.TransportPath = TransportPath, transport);
            return prepared;
        }

        internal static Prepared Prepare(string kzJson, string vkJson, string address)
        {
            Journal(kzJson, vkJson, address);
            var prepared = Stage(kzJson, vkJson, address);
            Verify(prepared);
            return prepared;
        }

        internal static void Verify(Prepared prepared)
        {
            if (prepared == null) throw new Failure("prepare_failed");
            foreach (string path in new[] { prepared.OrdinaryPath, prepared.DiagnosticPath, prepared.TransportPath })
            {
                VkRuntime.RequirePrivate(path);
                if (new FileInfo(path).Length == 0) throw new Failure("prepare_failed");
            }
            // The ordinary profile must have the Windows routing switches.
            var ordinary = Parse(File.ReadAllText(prepared.OrdinaryPath));
            var tun = Map(Items(ordinary["inbounds"])[0]);
            if (Str(tun, "interface_name") != OrdinaryInterface || !Flag(tun, "auto_route") || !Flag(tun, "strict_route")) throw new Failure("prepare_failed");
            // The transport file must be accepted by the helper's own schema rules.
            var transport = Parse(File.ReadAllText(prepared.TransportPath));
            RequireKeys(transport, "version", "listen", "client", "server", "vk_call_url", "num_conns", "credential_mode", "allow_anonymous_link");
            if (Number(transport["version"]) != 1 || Str(transport, "listen") != "127.0.0.1:19090" || Str(transport, "client") != "127.0.0.1:19091") throw new Failure("prepare_failed");
            if (Str(transport, "server") != ServerHost + ":" + RelayPort.ToString(CultureInfo.InvariantCulture)) throw new Failure("prepare_failed");
            if (Str(transport, "credential_mode") != "anonymous-link" || !Flag(transport, "allow_anonymous_link")) throw new Failure("prepare_failed");
            if (Number(transport["num_conns"]) < 1 || Number(transport["num_conns"]) > 10) throw new Failure("prepare_failed");
        }

        // Reads the journal and re-stages from the raw answer. Used on the next start
        // after an interruption; it never needs the server again.
        internal static Pending ReadPending()
        {
            if (!PathRules.Found(PendingPath)) return null;
            var pending = new Pending();
            try
            {
                VkRuntime.RequirePrivate(PendingPath);
                var root = Parse(File.ReadAllText(PendingPath));
                RequireKeys(root, "version", "created_utc", "address", "kz_profile", "vk_profile");
                pending.Version = Number(root["version"]);
                if (pending.Version != 1) return null;
                pending.Address = Str(root, "address");
                pending.KzProfile = Str(root, "kz_profile");
                pending.VkProfile = Str(root, "vk_profile");
                pending.Files = Stage(pending.KzProfile, pending.VkProfile, pending.Address);
                Verify(pending.Files);
                return pending;
            }
            catch { return null; }
        }
        internal static void ClearPending()
        {
            try { if (PathRules.Found(PendingPath)) File.Delete(PendingPath); } catch { }
        }

        // Applies the prepared files to a copy of the settings. The caller saves it.
        internal static Settings Candidate(Settings current, Prepared prepared)
        {
            if (current == null || prepared == null) throw new Failure("prepare_failed");
            var next = current.Copy();
            // Never point the application at a different engine while a sing-box of the
            // old installation is still running: it would look like an unknown tunnel.
            if (Probe.EnginePresent() && !String.Equals(PathRules.Normalize(next.Engine), PathRules.Normalize(Settings.BundledEngine), StringComparison.OrdinalIgnoreCase))
            {
                if (!PathRules.Found(next.Engine)) throw new Failure("engine_running");
            }
            else if (!Helper.TrustedEngine(next.Engine))
            {
                if (!Helper.TrustedEngine(Settings.BundledEngine)) throw new Failure("engine_missing");
                next.Engine = Settings.BundledEngine;
            }
            next.StandardConfig = prepared.OrdinaryPath;
            next.StandardConfigHash = Settings.HashFile(prepared.OrdinaryPath);
            next.TurnClient = VkRuntime.DefaultHelper;
            if (!PathRules.Found(next.TurnClient)) throw new Failure("helper_missing");
            // The full VK profile does not exist until VK starts for the first time.
            // An empty value makes the runtime use the same private default path, and
            // keeps the settings validator honest about existing files only.
            next.VkConfig = PathRules.Found(VkRuntime.DefaultProfile) ? VkRuntime.DefaultProfile : "";
            next.VkConnections = 4; next.VkUdp = false;
            return next;
        }

        private static void WriteAtomic(string path, string content)
        {
            string folder = Path.GetDirectoryName(path);
            Directory.CreateDirectory(folder);
            VkRuntime.RequirePrivate(folder);
            string temporary = Path.Combine(folder, Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                {
                    writer.Write(content);
                    writer.Flush();
                    stream.Flush(true);
                }
                VkRuntime.RequirePrivate(temporary);
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
            }
            finally { try { if (File.Exists(temporary)) File.Delete(temporary); } catch { } }
        }
    }
}
