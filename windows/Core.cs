using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KzVpn
{
    internal enum Tunnel { Off, On, Unknown }
    internal sealed class Snapshot
    {
        internal Tunnel State;
        internal int Pid, ClaudeCount;
        internal long StartTicks;
        internal bool ClaudeUnknown;
        internal bool ClaudeWatch = true;
        // A disabled watch means Claude is not our concern, not that it is absent.
        internal bool ClaudeBusy { get { return ClaudeWatch && (ClaudeUnknown || ClaudeCount > 0); } }
    }
    internal static class Probe
    {
        internal static bool EnginePresent()
        {
            foreach (var process in Process.GetProcessesByName("sing-box")) using (process)
            {
                try { if (!process.HasExited) return true; }
                catch { return true; } // An inaccessible live process is not ours to stop.
            }
            return false;
        }
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint access, bool inherit, int id);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageName(IntPtr handle, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
        internal static bool Image(int id, out string path)
        {
            path = null; IntPtr handle = OpenProcess(0x1000, false, id); if (handle == IntPtr.Zero) return false;
            try { var text = new StringBuilder(32768); int size = text.Capacity; if (!QueryFullProcessImageName(handle, 0, text, ref size)) return false; path = text.ToString(); return true; }
            finally { CloseHandle(handle); }
        }
        internal static Snapshot Read(string engine)
        {
            var result = new Snapshot { State = Tunnel.Off, ClaudeWatch = ClaudeProtection.Watching };
            try
            {
                int matched = 0; bool unknown = false;
                foreach (Process process in Process.GetProcessesByName("sing-box")) using (process)
                {
                    if (process.HasExited) continue;
                    string path;
                    if (!Image(process.Id, out path) || !String.Equals(path, engine, StringComparison.OrdinalIgnoreCase)) { unknown = true; continue; }
                    try { result.Pid = process.Id; result.StartTicks = process.StartTime.ToUniversalTime().Ticks; matched++; } catch { unknown = true; }
                }
                result.State = unknown || matched > 1 ? Tunnel.Unknown : matched == 0 ? Tunnel.Off : ActiveTun() != null ? Tunnel.On : Tunnel.Unknown;
            }
            catch { result.State = Tunnel.Unknown; }
            if (result.ClaudeWatch)
            {
                try
                {
                    foreach (Process process in Process.GetProcessesByName("claude")) using (process)
                        try { if (!process.HasExited) result.ClaudeCount++; } catch { result.ClaudeUnknown = true; }
                }
                catch { result.ClaudeUnknown = true; }
            }
            return result;
        }
        internal static NetworkInterface ActiveTun()
        {
            try
            {
                NetworkInterface found = null;
                foreach (var item in NetworkInterface.GetAllNetworkInterfaces())
                    if (item.OperationalStatus == OperationalStatus.Up && item.Description.IndexOf("sing-tun", StringComparison.OrdinalIgnoreCase) >= 0)
                    { if (found != null) return null; found = item; }
                return found;
            }
            catch { return null; }
        }
        internal static bool CanChangeSettings(Snapshot state) { return state.State == Tunnel.Off && !state.ClaudeBusy; }
        internal static int CloseClaude()
        {
            int failed = 0;
            try
            {
                int session = Process.GetCurrentProcess().SessionId;
                foreach (Process process in Process.GetProcessesByName("claude")) using (process)
                {
                    try { if (!process.HasExited) { if (process.SessionId != session) { failed++; continue; } process.Kill(); } } catch { failed++; }
                }
            }
            catch { failed++; }
            return failed;
        }
    }
    // Elevated operations live in the same executable; there are no editable elevated scripts.
    internal static class Helper
    {
        // Pin the user's already working 1.14.1 x64 engine. A changed binary is never elevated.
        internal const string TrustedEngineHash = "B838DE45BD0B2E6DDBED1977E4745622F7DFFAB3B293807FF4C6B1B640FED909";
        internal static bool TrustedEngine(string file)
        {
            try { using (var stream = File.OpenRead(file)) using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") == TrustedEngineHash; }
            catch { return false; }
        }
        [DllImport("shell32.dll", SetLastError = true)] private static extern IntPtr CommandLineToArgvW([MarshalAs(UnmanagedType.LPWStr)] string commandLine, out int count);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
        internal static string Encode(string value) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(value)); }
        private static string Decode(string value) { return PathRules.Normalize(Encoding.UTF8.GetString(Convert.FromBase64String(value))); }
        internal static int Run(string[] args)
        {
            try
            {
                if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) return 10;
                if (args.Length < 3 || (args[0] != "--helper-start" && args[0] != "--helper-stop")) return 11;
                string engine = Decode(args[1]), config = Decode(args[2]);
                if (!PathRules.Found(engine) || !PathRules.Found(config) || !String.Equals(Path.GetFileName(engine), "sing-box.exe", StringComparison.OrdinalIgnoreCase)) return 11;
                using (var mutex = new Mutex(false, "Global\\KzVpnControlOperation"))
                {
                    bool locked; try { locked = mutex.WaitOne(0); } catch (AbandonedMutexException) { locked = true; }
                    if (!locked) return 12;
                    try
                    {
                        if (args[0] == "--helper-start") return args.Length == 3 ? Start(engine, config) : 11;
                        // Five arguments keep the former secure behaviour; the sixth
                        // carries the owner's Claude option, and an unknown value is refused.
                        if (args.Length != 5 && args.Length != 6) return 11;
                        bool watch = true;
                        if (args.Length == 6)
                        {
                            if (args[5] != "watch" && args[5] != "nowatch") return 11;
                            watch = args[5] == "watch";
                        }
                        return Stop(engine, config, Int32.Parse(args[3]), Int64.Parse(args[4]), watch);
                    }
                    finally { mutex.ReleaseMutex(); }
                }
            }
            catch { return 19; }
        }
        private static int Start(string engine, string config)
        {
            // Do not follow a junction/symlink to an engine that could be swapped during elevation.
            for (string part = engine; !String.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return 18;
            // Windows denies writes and replacement of this image until the launch has completed.
            using (var lockedImage = new FileStream(engine, FileMode.Open, FileAccess.Read, FileShare.Read))
                return StartLocked(engine, config);
        }
        private static int StartLocked(string engine, string config)
        {
            if (!TrustedEngine(engine)) return 18;
            if (Probe.EnginePresent()) return 12;
            var checkInfo = new ProcessStartInfo(engine, "check -c " + PathRules.Quote(config)) { WorkingDirectory = Path.GetDirectoryName(config), UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            using (Process check = Process.Start(checkInfo))
            {
                check.OutputDataReceived += delegate { }; check.ErrorDataReceived += delegate { };
                check.BeginOutputReadLine(); check.BeginErrorReadLine();
                if (!check.WaitForExit(30000)) { try { check.Kill(); } catch { } return 14; }
                if (check.ExitCode != 0) return 13;
            }
            if (Probe.EnginePresent()) return 12;
            using (Process started = Process.Start(new ProcessStartInfo(engine, "run -c " + PathRules.Quote(config)) { WorkingDirectory = Path.GetDirectoryName(config), UseShellExecute = false, CreateNoWindow = true }))
                return started == null ? 19 : 0;
        }
        private static int Stop(string engine, string config, int id, long ticks, bool watch)
        {
            // The owner turned the Claude option off: this dialog no longer
            // limits Claude, so its processes cannot keep the tunnel on either.
            if (watch && Process.GetProcessesByName("claude").Length != 0) return 15;
            using (Process process = Process.GetProcessById(id))
            {
                string path;
                if (!Probe.Image(id, out path) || !String.Equals(path, engine, StringComparison.OrdinalIgnoreCase) || process.StartTime.ToUniversalTime().Ticks != ticks) return 16;
                string commandLine;
                using (var details = new ManagementObject("Win32_Process.Handle='" + id + "'")) { details.Get(); commandLine = details["CommandLine"] as string; }
                if (!MatchesConfig(commandLine, config)) return 17;
                if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != ticks) return 16;
                if (watch && Process.GetProcessesByName("claude").Length != 0) return 15;
                process.Kill();
                return 0;
            }
        }
        internal static bool MatchesConfig(string commandLine, string config)
        {
            if (String.IsNullOrWhiteSpace(commandLine)) return false;
            int count; IntPtr memory = CommandLineToArgvW(commandLine, out count); if (memory == IntPtr.Zero) return false;
            try
            {
                var tokens = new List<string>();
                for (int i = 0; i < count; i++) tokens.Add(Marshal.PtrToStringUni(Marshal.ReadIntPtr(memory, i * IntPtr.Size)));
                if (count < 4 || tokens[1] != "run") return false;
                string candidate = null;
                for (int i = 1; i < count; i++)
                {
                    if (tokens[i] == "-C" || tokens[i].StartsWith("--config-directory")) return false;
                    if (tokens[i] == "-c" || tokens[i] == "--config")
                    { if (candidate != null || i + 1 == count) return false; candidate = tokens[++i]; }
                    else if (tokens[i].StartsWith("--config=")) { if (candidate != null) return false; candidate = tokens[i].Substring(9); }
                }
                // A relative legacy command does not prove which directory supplied the profile.
                return candidate != null && Path.IsPathRooted(candidate) && String.Equals(PathRules.Normalize(candidate), config, StringComparison.OrdinalIgnoreCase);
            }
            finally { LocalFree(memory); }
        }
        internal static string Error(int code)
        {
            switch (code)
            {
                case 10: return "Не подтверждены права администратора.";
                case 11: return "Не найдены выбранные файлы. Проверьте пути в настройках.";
                case 12: return "Уже работает другой экземпляр sing-box или выполняется операция.";
                case 13: return "sing-box отклонил конфигурацию. Проверьте JSON и версию клиента.";
                case 14: return "Проверка конфигурации не завершилась вовремя.";
                case 15: return "Claude работает. Отключение VPN заблокировано.";
                case 16: return "Процесс изменился. Отключение отменено.";
                case 17: return "Этот запуск не содержит полного пути к профилю. После завершения Claude остановите его прежней командой и запустите через KZ VPN.";
                case 18: return "Файл sing-box отличается от проверенной версии 1.14.1 x64. Запуск с правами администратора отменён. Выберите исходный клиент в настройках.";
                default: return "Операцию не удалось выполнить. Действующее соединение автоматически не перезапускается.";
            }
        }
    }
}
