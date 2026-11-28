using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web.Script.Serialization;

namespace KzVpn
{
    // Pure profile construction/validation. No files, processes, interfaces or
    // connections are opened here. The caller owns secret storage and lifetime.
    internal static class VkFullProfile
    {
        internal const string TunName = "KZ-VK TUN";
        internal const string TunTag = "vk-tun";
        internal const string WireGuardTag = "vk-wg";
        internal const string BootstrapTag = "vk-bootstrap";
        internal const int BootstrapPort = 19553;
        internal const int HealthPort = 10980;
        internal const string TunIPv4 = "172.30.77.1/30";
        internal const string TunIPv6 = "fdda:77:77::1/126";
        private const string DirectTag = "vk-bootstrap-direct";
        private const string RemoteDnsTag = "vk-dns";
        private const string BootstrapDnsTag = "vk-bootstrap-dns";

        /// <summary>Convert the exact reviewed mixed-only diagnostic profile to
        /// a full-PC profile. Caller must validate the physical NIC/DNS against
        /// live pre-TUN network state, lock/hash-check helper, and start TUN first.
        /// The full helper MUST use -bootstrap-dns 127.0.0.1:19553.</summary>
        internal static string Build(string diagnosticJson, string helperPath, string physicalInterfaceName, string physicalDnsV4)
        {
            string privateKey, publicKey, clientAddress;
            ReadDiagnosticKeys(diagnosticJson, out privateKey, out publicKey, out clientAddress);
            return Serializer().Serialize(Full(privateKey, publicKey, HelperPath(helperPath), InterfaceName(physicalInterfaceName), DnsAddress(physicalDnsV4), clientAddress));
        }

        /// <summary>Reject any extra/missing/altered field, direct fallback,
        /// key change, different interface or diagnostic-only candidate.</summary>
        internal static void Validate(string candidateJson, string diagnosticJson, string helperPath, string physicalInterfaceName, string physicalDnsV4)
        {
            object candidate = Parse(candidateJson);
            object expected = Parse(Build(diagnosticJson, helperPath, physicalInterfaceName, physicalDnsV4));
            if (!String.Equals(Canonical(candidate), Canonical(expected), StringComparison.Ordinal))
                throw new InvalidDataException("Full VK profile differs from the reviewed template.");
        }

        private static Dictionary<string, object> Full(string privateKey, string publicKey, string helper, string nic, string dns, string clientAddress)
        {
            return Obj(
                "log", Obj("disabled", true),
                "dns", Obj(
                    "servers", new object[] {
                        Obj("type", "udp", "tag", BootstrapDnsTag, "server", dns, "server_port", 53, "detour", DirectTag),
                        Obj("type", "https", "tag", RemoteDnsTag, "server", "1.1.1.1", "server_port", 443,
                            "path", "/dns-query", "tls", Obj("enabled", true, "server_name", "cloudflare-dns.com"), "detour", WireGuardTag)
                    },
                    "rules", new object[] { Obj("inbound", new[] { BootstrapTag }, "action", "route", "server", BootstrapDnsTag, "strategy", "ipv4_only") },
                    "final", RemoteDnsTag, "strategy", "ipv4_only"),
                "inbounds", new object[] {
                    Obj("type", "tun", "tag", TunTag, "interface_name", TunName,
                        "address", new[] { TunIPv4, TunIPv6 }, "mtu", 1280,
                        "auto_route", true, "strict_route", true, "dns_mode", "hijack"),
                    Obj("type", "direct", "tag", BootstrapTag, "listen", "127.0.0.1", "listen_port", BootstrapPort),
                    Obj("type", "mixed", "tag", "vk-health", "listen", "127.0.0.1", "listen_port", HealthPort, "set_system_proxy", false)
                },
                "endpoints", new object[] { Endpoint(privateKey, publicKey, WireGuardTag, clientAddress) },
                "outbounds", new object[] { Obj("type", "direct", "tag", DirectTag, "bind_interface", nic) },
                "route", Obj(
                    "rules", new object[] {
                        Obj("inbound", new[] { BootstrapTag }, "action", "hijack-dns"),
                        Obj("ip_version", 6, "action", "reject"),
                        Obj("inbound", new[] { TunTag }, "process_path", new[] { helper }, "action", "route", "outbound", DirectTag),
                        Obj("port", new[] { 53 }, "action", "hijack-dns"),
                        Obj("ip_cidr", ReservedIPv4(), "action", "reject")
                    },
                    "final", WireGuardTag, "find_process", true,
                    "default_domain_resolver", Obj("server", RemoteDnsTag, "strategy", "ipv4_only"))
            );
        }

        /// <summary>Build the exact reviewed mixed-only diagnostic profile for a
        /// freshly enrolled device: the caller supplies the locally generated
        /// private key, the server peer key and the address issued by the server.</summary>
        internal static string BuildDiagnostic(string privateKey, string publicKey, string clientAddress)
        {
            return Serializer().Serialize(Diagnostic(Key(privateKey), Key(publicKey), ClientAddress(clientAddress)));
        }

        private static Dictionary<string, object> Endpoint(string privateKey, string publicKey, string tag, string clientAddress)
        {
            // Userspace WireGuard sends encrypted packets only to the loopback
            // bridge; the relay address is never a direct outbound in this file.
            return Obj("type", "wireguard", "tag", tag, "system", false, "mtu", 1280,
                "address", new[] { clientAddress }, "private_key", privateKey, "listen_port", 19091,
                "peers", new object[] { Obj("address", "127.0.0.1", "port", 19090, "public_key", publicKey,
                    "allowed_ips", new[] { "0.0.0.0/0" }, "persistent_keepalive_interval", 25) });
        }

        private static Dictionary<string, object> Diagnostic(string privateKey, string publicKey, string clientAddress)
        {
            return Obj("log", Obj("disabled", true),
                "inbounds", new object[] { Obj("type", "mixed", "tag", "diagnostic-mixed", "listen", "127.0.0.1", "listen_port", 10980, "set_system_proxy", false) },
                "endpoints", new object[] { Endpoint(privateKey, publicKey, "diagnostic-wg", clientAddress) },
                "route", Obj("rules", new object[] {
                    Obj("ip_version", 6, "action", "reject"),
                    Obj("domain_regex", new[] { ".+" }, "action", "reject"),
                    Obj("ip_cidr", ReservedIPv4(), "action", "reject")
                }, "final", "diagnostic-wg"));
        }

        private static string[] ReservedIPv4()
        {
            return new[] { "0.0.0.0/8", "10.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "172.16.0.0/12", "192.168.0.0/16", "198.18.0.0/15", "224.0.0.0/4", "240.0.0.0/4" };
        }

        private static void ReadDiagnosticKeys(string json, out string privateKey, out string publicKey, out string clientAddress)
        {
            privateKey = null; publicKey = null; clientAddress = null;
            try
            {
                object value = Parse(json);
                var root = (Dictionary<string, object>)value;
                var endpoints = (object[])root["endpoints"];
                var endpoint = (Dictionary<string, object>)endpoints[0];
                var peers = (object[])endpoint["peers"];
                var peer = (Dictionary<string, object>)peers[0];
                privateKey = Key(endpoint["private_key"]);
                publicKey = Key(peer["public_key"]);
                clientAddress = ClientAddress(((object[])endpoint["address"])[0] as string);
                if (!String.Equals(Canonical(value), Canonical(Diagnostic(privateKey, publicKey, clientAddress)), StringComparison.Ordinal))
                    throw new InvalidDataException();
            }
            catch { privateKey = null; publicKey = null; clientAddress = null; throw new InvalidDataException("Expected the exact reviewed mixed-only diagnostic profile; values suppressed."); }
        }
        internal static string ClientAddress(string value)
        {
            // The server pool is 10.77.77.0/24 with the backend on .1 and clients
            // allocated upwards, skipping taken addresses. Accept the whole host
            // range so a real .8 or .12 answer is not rejected as foreign.
            if (value != null && value.EndsWith("/32", StringComparison.Ordinal))
            {
                string[] parts = value.Substring(0, value.Length - 3).Split('.');
                int last;
                if (parts.Length == 4 && parts[0] == "10" && parts[1] == "77" && parts[2] == "77"
                    && Int32.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out last)
                    && last >= 2 && last <= 254)
                    return value;
            }
            throw new InvalidDataException("Unknown client address; obtain an individual profile from the server owner.");
        }

        private static string Key(object value)
        {
            string key = value as string;
            if (key == null || key.Length != 44) throw new InvalidDataException();
            byte[] bytes = Convert.FromBase64String(key);
            bool nonzero = false;
            foreach (byte b in bytes) nonzero |= b != 0;
            if (bytes.Length != 32 || !nonzero || Convert.ToBase64String(bytes) != key) throw new InvalidDataException();
            return key;
        }

        private static string HelperPath(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value.Length > 240 || value.Length < 3 || !Char.IsLetter(value[0]) || value[1] != ':' || value[2] != '\\' ||
                value.IndexOf(':', 2) >= 0 || value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0)
                throw new InvalidDataException("Expected an absolute local full-helper path.");
            string full = Path.GetFullPath(value);
            if (!String.Equals(Path.GetFileName(full), "kz-vk-full-transport.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The full-mode helper must be selected.");
            return full;
        }

        private static string InterfaceName(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value != value.Trim() || value.Length > 200 ||
                value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 || String.Equals(value, TunName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Expected a validated physical interface name.");
            return value;
        }

        private static string DnsAddress(string value)
        {
            IPAddress ip;
            if (value == null || !IPAddress.TryParse(value, out ip) || ip.AddressFamily != AddressFamily.InterNetwork || ip.ToString() != value)
                throw new InvalidDataException("Expected the physical network's numeric IPv4 DNS.");
            byte[] b = ip.GetAddressBytes();
            if (b[0] == 0 || b[0] == 127 || b[0] >= 224 || (b[0] == 169 && b[1] == 254) ||
                (b[0] == 172 && b[1] == 30 && b[2] == 77 && b[3] < 4) ||
                (b[0] == 10 && b[1] == 77 && b[2] == 77))
                throw new InvalidDataException("Bootstrap DNS cannot be loopback, multicast or the VK tunnel.");
            return value;
        }

        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 65536, RecursionLimit = 32 }; }
        private static object Parse(string json)
        {
            if (String.IsNullOrWhiteSpace(json) || json.Length > 65536) throw new InvalidDataException("Invalid profile size.");
            try { return Serializer().DeserializeObject(json); }
            catch { throw new InvalidDataException("Invalid profile JSON; contents suppressed."); }
        }
        private static Dictionary<string, object> Obj(params object[] pairs)
        {
            var result = new Dictionary<string, object>(StringComparer.Ordinal);
            for (int n = 0; n < pairs.Length; n += 2) result.Add((string)pairs[n], pairs[n + 1]);
            return result;
        }
        private static string Canonical(object value)
        {
            if (value == null) return "null";
            var map = value as IDictionary<string, object>;
            if (map != null)
            {
                var keys = new List<string>(map.Keys); keys.Sort(StringComparer.Ordinal);
                var result = new StringBuilder("{");
                foreach (string key in keys) { if (result.Length > 1) result.Append(','); result.Append(Serializer().Serialize(key)).Append(':').Append(Canonical(map[key])); }
                return result.Append('}').ToString();
            }
            if (!(value is string) && value is IEnumerable)
            {
                var result = new StringBuilder("[");
                foreach (object item in (IEnumerable)value) { if (result.Length > 1) result.Append(','); result.Append(Canonical(item)); }
                return result.Append(']').ToString();
            }
            return Serializer().Serialize(value);
        }
    }
}
