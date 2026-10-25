using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace KzVpn
{
    // Windows twin of the Android LogStore: one text file per day, capped, older
    // files removed once a day. Only stage names and error codes are written —
    // keys, profiles and call links never reach the log. Failures stay silent so
    // a locked folder can never break a network check.
    internal static class LogStore
    {
        private const string Prefix = "kzvpn-";
        private const long MaxBytes = 512 * 1024, DayTicks = TimeSpan.TicksPerDay;
        private static readonly object gate = new object();
        private static long lastCleanup, written;
        private static string currentDay, currentPath;

        internal static string Folder { get { return System.IO.Path.Combine(DeviceIdentity.Folder, "logs"); } }
        internal static string FilePath(string day) { return System.IO.Path.Combine(Folder, Prefix + day + ".log"); }
        private static string Day() { return DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture); }

        internal static void Event(string text)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + "  " + (text ?? "") + Environment.NewLine;
            lock (gate)
            {
                try
                {
                    string today = Day();
                    if (today != currentDay) { currentDay = today; currentPath = null; lastCleanup = 0; written = 0; }
                    Cleanup(today);
                    if (written > MaxBytes) return;
                    written += line.Length;
                    if (currentPath == null)
                    {
                        Directory.CreateDirectory(Folder);
                        currentPath = FilePath(today);
                    }
                    File.AppendAllText(currentPath, line, new UTF8Encoding(false));
                }
                catch { currentPath = null; }
            }
        }

        private static void Cleanup(string today)
        {
            long now = DateTime.UtcNow.Ticks;
            if (lastCleanup > 0 && now - lastCleanup < DayTicks) return;
            lastCleanup = now;
            try
            {
                foreach (string file in Directory.GetFiles(Folder, Prefix + "*.log"))
                {
                    string name = System.IO.Path.GetFileName(file);
                    if (!name.StartsWith(Prefix, StringComparison.Ordinal) || name.StartsWith(Prefix + today, StringComparison.Ordinal)) continue;
                    try { File.Delete(file); } catch { }
                }
            }
            catch { }
        }

        internal static string[] Recent(int limit)
        {
            lock (gate)
            {
                try
                {
                    string[] files = Directory.GetFiles(Folder, Prefix + "*.log");
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    var lines = new System.Collections.Generic.List<string>();
                    for (int i = files.Length - 1; i >= 0 && lines.Count < limit; i--)
                        foreach (string line in File.ReadAllLines(files[i], Encoding.UTF8))
                        {
                            if (line.Trim().Length == 0) continue;
                            lines.Insert(0, line);
                            if (lines.Count >= limit) break;
                        }
                    return lines.ToArray();
                }
                catch { return new string[0]; }
            }
        }
    }
}
