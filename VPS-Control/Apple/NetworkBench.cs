using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Web.Script.Serialization;

namespace KzVpn
{
    // Direct channel measurement, mirroring the Android BenchClient: the same
    // server, ports, sample counts and result wording. Numbers describe the
    // physical link, not traffic inside the tunnel.
    internal static class NetworkBench
    {
        internal delegate void Progress(string stage);

        internal sealed class Result
        {
            internal long DnsMs = -1, Tcp443Ms = -1, TlsMs = -1, UdpVkMs = -1;
            internal long RttMs = -1, JitterMs = -1, DownBps = -1, UpBps = -1;
            internal long DownBytes, UpBytes;
            internal int PingOk, PingTotal;
            internal string Error = "";
            internal bool Complete { get { return Error.Length == 0; } }
        }

        internal const int Pings = 6, DownBytes = 1024 * 1024, UpBytes = 256 * 1024;
        internal const string Server = "212.19.134.251";
        internal const int KzPort = 443, VkPort = 56001;
        private const int ConnectTimeout = 12000, ReadTimeout = 30000, PingTimeout = 12000, UdpTimeout = 1500;

        internal static Result Run(Progress progress)
        {
            var result = new Result();
            var clock = new Stopwatch();
            try
            {
                Stage(progress, "DNS…");
                clock.Restart();
                IPAddress[] addresses = Dns.GetHostAddresses(EnrollClient.Host);
                result.DnsMs = clock.ElapsedMilliseconds;
                if (addresses == null || addresses.Length == 0) throw new Failure("dns_failed");

                Stage(progress, "KZ · TCP 443…");
                using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
                {
                    socket.SendTimeout = ConnectTimeout; socket.ReceiveTimeout = ConnectTimeout;
                    clock.Restart();
                    socket.Connect(Server, KzPort);
                    result.Tcp443Ms = clock.ElapsedMilliseconds;
                }

                Stage(progress, "KZ · TLS…");
                result.TlsMs = TlsHandshake();

                Stage(progress, "VK · UDP 56001…");
                result.UdpVkMs = UdpProbe();

                Stage(progress, "Задержка…");
                MeasureLatency(result, progress);

                Stage(progress, "Скачивание…");
                clock.Restart();
                var down = Open("/api/bench/down?bytes=" + DownBytes.ToString(CultureInfo.InvariantCulture), "GET");
                down.Timeout = ConnectTimeout; down.ReadWriteTimeout = ReadTimeout;
                using (var response = (HttpWebResponse)down.GetResponse())
                {
                    if ((int)response.StatusCode != 200) throw new Failure("down_" + (int)response.StatusCode);
                    long total = 0;
                    var buffer = new byte[16384];
                    using (Stream input = response.GetResponseStream())
                    {
                        int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0) total += read;
                    }
                    long ms = Math.Max(clock.ElapsedMilliseconds, 1);
                    result.DownBytes = total; result.DownBps = total * 1000 / ms;
                }

                Stage(progress, "Отправка…");
                clock.Restart();
                var up = Open("/api/bench/up", "POST");
                up.Timeout = ConnectTimeout; up.ReadWriteTimeout = ReadTimeout;
                up.ContentType = "application/octet-stream"; up.SendChunked = false; up.ContentLength = UpBytes;
                var chunk = new byte[16384];
                using (Stream output = up.GetRequestStream())
                {
                    int left = UpBytes;
                    while (left > 0) { int size = Math.Min(left, chunk.Length); output.Write(chunk, 0, size); left -= size; }
                }
                using (var response = (HttpWebResponse)up.GetResponse())
                {
                    int code = (int)response.StatusCode;
                    string body = code == 200 ? ReadBody(response) : "";
                    if (code != 200) throw new Failure("up_" + code);
                    result.UpBytes = Received(body);
                    long ms = Math.Max(clock.ElapsedMilliseconds, 1);
                    result.UpBps = result.UpBytes * 1000 / ms;
                }
            }
            catch (Failure failure) { result.Error = failure.Code; }
            catch (WebException web) { result.Error = Code(web); }
            catch (SocketException) { result.Error = "network_error"; }
            catch { result.Error = "network_error"; }
            return result;
        }

        private static void Stage(Progress progress, string text)
        { if (progress != null) { try { progress(text); } catch { } } }

        private static long Received(string body)
        {
            try
            {
                var parsed = new JavaScriptSerializer { MaxJsonLength = 8192 }.Deserialize<Dictionary<string, object>>(body);
                if (parsed != null && parsed.ContainsKey("received"))
                    return Convert.ToInt64(parsed["received"], CultureInfo.InvariantCulture);
            }
            catch { }
            return UpBytes;
        }

        // A connectivity probe, not a trust decision: like the Android client it
        // only measures the handshake against SNI www.microsoft.com.
        private static long TlsHandshake()
        {
            var clock = Stopwatch.StartNew();
            using (var socket = new TcpClient())
            {
                socket.SendTimeout = ConnectTimeout; socket.ReceiveTimeout = ConnectTimeout;
                socket.Connect(Server, KzPort);
                using (var tls = new SslStream(socket.GetStream(), false, delegate { return true; }))
                {
                    try { tls.AuthenticateAsClient("www.microsoft.com", null, (System.Security.Authentication.SslProtocols)3072, false); }
                    catch { tls.AuthenticateAsClient("www.microsoft.com"); }
                }
            }
            return clock.ElapsedMilliseconds;
        }

        // The WireGuard relay is not obliged to answer a foreign packet: -1 means
        // "no reply" and is a normal outcome.
        private static long UdpProbe()
        {
            try
            {
                using (var socket = new UdpClient())
                {
                    socket.Client.ReceiveTimeout = UdpTimeout; socket.Client.SendTimeout = UdpTimeout;
                    var probe = new byte[32];
                    var target = new IPEndPoint(Dns.GetHostAddresses(Server)[0], VkPort);
                    var clock = Stopwatch.StartNew();
                    socket.Send(probe, probe.Length, target);
                    var remote = new IPEndPoint(IPAddress.Any, 0);
                    socket.Receive(ref remote);
                    return clock.ElapsedMilliseconds;
                }
            }
            catch { return -1; }
        }

        private static void MeasureLatency(Result result, Progress progress)
        {
            var samples = new List<long>();
            result.PingTotal = Pings;
            for (int i = 0; i < Pings; i++)
            {
                var request = Open("/api/bench/ping", "GET");
                request.Timeout = PingTimeout; request.ReadWriteTimeout = PingTimeout;
                request.KeepAlive = true;
                var clock = Stopwatch.StartNew();
                int code;
                try
                {
                    using (var response = (HttpWebResponse)request.GetResponse())
                    { code = (int)response.StatusCode; Drain(response); }
                }
                catch (WebException web)
                {
                    var response = web.Response as HttpWebResponse;
                    if (response == null) break;
                    using (response) { code = (int)response.StatusCode; Drain(response); }
                }
                if (code != 200) break;
                samples.Add(clock.ElapsedMilliseconds); result.PingOk++;
            }
            if (samples.Count == 0) throw new Failure("ping_failed");
            result.RttMs = Median(samples); result.JitterMs = Jitter(samples);
        }

        private static void Drain(HttpWebResponse response)
        {
            try
            {
                using (Stream input = response.GetResponseStream())
                { var buffer = new byte[512]; while (input.Read(buffer, 0, buffer.Length) > 0) { } }
            }
            catch { }
        }

        private static HttpWebRequest Open(string path, string method)
        {
            var request = (HttpWebRequest)WebRequest.Create(EnrollClient.Base + path);
            request.Method = method; request.UserAgent = "KZ-VPN-Windows"; request.AllowAutoRedirect = false;
            return request;
        }

        private static string ReadBody(HttpWebResponse response)
        {
            using (Stream input = response.GetResponseStream())
            using (var memory = new MemoryStream())
            {
                var buffer = new byte[8192]; int read;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    memory.Write(buffer, 0, read);
                    if (memory.Length > 8192) break;
                }
                return Encoding.UTF8.GetString(memory.ToArray());
            }
        }

        private static string Code(WebException web)
        {
            var response = web.Response as HttpWebResponse;
            if (response == null) return "network_error";
            using (response)
            {
                try
                {
                    var parsed = new JavaScriptSerializer { MaxJsonLength = 8192 }.Deserialize<Dictionary<string, object>>(ReadBody(response));
                    if (parsed != null && parsed.ContainsKey("error") && parsed["error"] != null)
                    {
                        string code = Convert.ToString(parsed["error"], CultureInfo.InvariantCulture);
                        if (code.Length > 0 && code.Length <= 64) return code;
                    }
                }
                catch { }
            }
            return "network_error";
        }

        internal static long Median(List<long> values)
        {
            var copy = new List<long>(values); copy.Sort();
            return copy[copy.Count / 2];
        }

        internal static long Jitter(List<long> values)
        {
            if (values.Count < 2) return 0;
            long sum = 0; int count = 0;
            for (int i = 1; i < values.Count; i++) { sum += Math.Abs(values[i] - values[i - 1]); count++; }
            return count == 0 ? 0 : sum / count;
        }

        internal static string Latency(long value)
        { return value < 0 ? "—" : value.ToString(CultureInfo.GetCultureInfo("ru-RU")) + " мс"; }

        internal static string Speed(long bps)
        {
            if (bps < 0) return "—";
            var culture = CultureInfo.GetCultureInfo("ru-RU");
            return bps * 8 < 1000000
                ? (bps * 8.0 / 1000.0).ToString("0", culture) + " Кбит/с"
                : (bps * 8.0 / 1000000.0).ToString("0.0", culture) + " Мбит/с";
        }

        internal static string Volume(long bytes)
        {
            var culture = CultureInfo.GetCultureInfo("ru-RU");
            if (bytes < 1024) return bytes.ToString(CultureInfo.GetCultureInfo("ru-RU")) + " Б";
            return bytes < 1024 * 1024
                ? (bytes / 1024.0).ToString("0", culture) + " КБ"
                : (bytes / 1048576.0).ToString("0.0", culture) + " МБ";
        }

        internal static string Message(string code)
        {
            switch (code)
            {
                case "": return "";
                case "dns_failed": return "Не удалось определить адрес сервера.";
                case "ping_failed": return "Сервер не ответил на проверочные запросы.";
                case "network_error": return "Нет связи с сервером проверки.";
                default: return "Проверка не завершена: " + code;
            }
        }

        // Parameter/value rows shown by the bench window, in the Android order.
        internal static string[][] Rows(Result value)
        {
            return new[]
            {
                new[] { "DNS", Latency(value.DnsMs) },
                new[] { "TCP 443 (KZ)", Latency(value.Tcp443Ms) },
                new[] { "TLS 443 (KZ)", Latency(value.TlsMs) },
                new[] { "UDP 56001 (VK)", value.UdpVkMs < 0 ? "нет отклика" : Latency(value.UdpVkMs) },
                new[] { "Задержка", Latency(value.RttMs) + " · джиттер " + Latency(value.JitterMs) },
                new[] { "Скачивание", Speed(value.DownBps) + " (" + Volume(value.DownBytes) + ")" },
                new[] { "Отправка", Speed(value.UpBps) + " (" + Volume(value.UpBytes) + ")" }
            };
        }

        internal sealed class Failure : Exception
        {
            internal readonly string Code;
            internal Failure(string code) : base(code) { Code = code; }
        }
    }
}
