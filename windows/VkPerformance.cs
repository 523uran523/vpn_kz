using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace KzVpn
{
    // Bounded, explicit downloads via the already-owned proxy; no VPN mutation.
    internal static class VkPerformance
    {
        internal sealed class Sample
        {
            internal int Http;
            internal double Bytes, FirstByte, Total, BytesPerSecond;
            internal bool Complete;
            internal string Describe()
            {
                return "HTTP=" + Http + "; bytes=" + Bytes.ToString("0", CultureInfo.InvariantCulture) +
                    "; first_byte_s=" + FirstByte.ToString("0.000", CultureInfo.InvariantCulture) +
                    "; total_s=" + Total.ToString("0.000", CultureInfo.InvariantCulture) +
                    "; download_Mbps=" + (BytesPerSecond * 8 / 1000000).ToString("0.000", CultureInfo.InvariantCulture) +
                    "; complete=" + Complete;
            }
        }
        internal static Sample Parse(string text, int exit)
        {
            if (text == null || text.Length > 512) throw new InvalidDataException("Invalid measurement.");
            var p = text.Trim().Split('|');
            if (p.Length != 5) throw new InvalidDataException("Invalid measurement.");
            var v = new double[5];
            for (int i = 0; i < p.Length; i++)
                if (!Double.TryParse(p[i], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out v[i]) ||
                    Double.IsInfinity(v[i]) || Double.IsNaN(v[i]) || v[i] < 0)
                    throw new InvalidDataException("Invalid measurement.");
            if (v[0] > 599 || v[0] % 1 != 0 || v[1] > 1048576 || v[1] % 1 != 0 || v[2] > v[3] || v[3] > 60 || v[4] > 1000000000000)
                throw new InvalidDataException("Invalid measurement.");
            return new Sample { Http = (int)v[0], Bytes = v[1], FirstByte = v[2], Total = v[3], BytesPerSecond = v[4],
                Complete = exit == 0 && v[0] == 200 && v[1] == 1048576 && v[3] > 0 };
        }
        internal static VkDiagnosticResult Run(Action assertReady, Func<string> transportStatus)
        {
            var report = new StringBuilder("KZ VK download sample v1\r\nUTC: " + DateTime.UtcNow.ToString("o") + "\r\n");
            report.AppendLine("Two sequential 1 MiB GETs; explicit HTTP proxy; no direct fallback; no upload.");
            report.AppendLine("First byte includes proxy CONNECT, DNS, TLS and server time; it is not ping.");
            report.AppendLine("Before: " + transportStatus());
            double sum = 0, elapsed = 0; int complete = 0;
            string curl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
            FilePathSafety.RequireRegular(curl);
            using (var imageLock = new FileStream(curl, FileMode.Open, FileAccess.Read, FileShare.Read))
                for (int i = 1; i <= 2; i++)
                {
                    assertReady();
                    using (var child = new KzVkDiagnostic.ProcessHost())
                    {
                        var result = child.Probe(curl, "--disable --silent --show-error --fail --http1.1 --noproxy \"\" --proxy http://127.0.0.1:10980 --connect-timeout 8 --max-time 25 --max-filesize 1048576 --proto =https -o NUL -w \"%{http_code}|%{size_download}|%{time_starttransfer}|%{time_total}|%{speed_download}\" \"https://speed.cloudflare.com/__down?bytes=1048576\"", 27000);
                        try
                        {
                            Sample s = Parse(result.Output, result.ExitCode);
                            report.AppendLine("Sample " + i + ": exit=" + result.ExitCode + "; " + s.Describe());
                            if (s.Complete) { complete++; sum += s.Bytes; elapsed += s.Total; }
                        }
                        catch (InvalidDataException) { report.AppendLine("Sample " + i + ": metrics unavailable; exit=" + result.ExitCode); }
                    }
                    assertReady();
                }
            report.AppendLine("After: " + transportStatus());
            report.AppendLine("Short-download performance only: NOT capacity, whitelist proof, chat availability or leak protection.");
            bool success = complete == 2;
            string measured = elapsed > 0 ? (sum * 8 / elapsed / 1000000).ToString("0.00", CultureInfo.GetCultureInfo("ru-RU")) : "—";
            return new VkDiagnosticResult { Success = success,
                Summary = success ? "Короткая загрузка: " + measured + " Мбит/с с учётом установления соединений. Это не максимальная скорость канала." : "Не обе загрузки завершились. Смотрите задержки и коды в отчёте; VPN не переключался.",
                Details = report.ToString() };
        }
    }
}
