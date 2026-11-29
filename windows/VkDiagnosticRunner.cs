using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace KzVpn
{
    internal sealed class VkDiagnosticResult
    {
        internal bool Success;
        internal string Summary, Details;
    }

    // No calls to Helper, Probe, Stop-Process, routes, DNS or system proxy settings.
    // The only live entry is an explicit user click in VkTestWindow.
    internal sealed class VkDiagnosticRunner : IDisposable
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern uint GetFileAttributesW(string path);
        private readonly object gate = new object();
        private EventWaitHandle stop;
        private volatile bool cancelled, running;
        private bool cleanupFailed;
        internal bool IsRunning { get { return running; } }

        internal static string TryFindRoot()
        {
            for (var dir = new DirectoryInfo(Path.GetDirectoryName(Program.Self)); dir != null; dir = dir.Parent)
                if (File.Exists(Path.Combine(dir.FullName, "Transport", "Diagnostic", "Start-Diagnostic.ps1"))) return dir.FullName;
            return null;
        }
        internal static string FindRoot()
        {
            string root = TryFindRoot();
            if (root != null) return root;
            throw new FileNotFoundException("Diagnostic package unavailable.");
        }
        private static string Arg(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || value.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0)
                throw new ArgumentException("Invalid local argument.");
            return "\"" + value + "\"";
        }
        private static void AttributeReport(StringBuilder report, string label, string path)
        {
            uint attributes = GetFileAttributesW(path);
            int error = attributes == UInt32.MaxValue ? Marshal.GetLastWin32Error() : 0;
            report.AppendLine(label + ": " + (error == 0 ? "visible" : "Win32 error " + error));
        }
        internal static string ContextReport(string root)
        {
            var report = new StringBuilder();
            report.AppendLine("KZ VPN / isolated VK diagnostics / v1");
            report.AppendLine("UTC: " + DateTime.UtcNow.ToString("o"));
            report.AppendLine("Account SID: " + WindowsIdentity.GetCurrent().User.Value);
            report.AppendLine("Administrator: " + Program.Admin);
            report.AppendLine("64-bit process: " + Environment.Is64BitProcess);
            report.AppendLine("Session: " + Process.GetCurrentProcess().SessionId);
            string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            report.AppendLine("Known LocalAppData: " + local);
            report.AppendLine("Environment LocalAppData: " + Environment.GetEnvironmentVariable("LOCALAPPDATA"));
            string privateRoot = Path.Combine(local, "KzVpnControl", "VK-Test");
            try
            {
                string locator = Path.Combine(root, "Transport", "Diagnostic", "private-location.json");
                if (File.Exists(locator))
                {
                    if (new FileInfo(locator).Length > 4096) throw new InvalidDataException();
                    var obj = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(locator));
                    string expected = Convert.ToString(obj["owner_sid"]);
                    report.AppendLine("Locator account matches: " + (expected == WindowsIdentity.GetCurrent().User.Value));
                    string path = Convert.ToString(obj["private_root"]);
                    if (path.Length < 3 || !Char.IsLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
                        path.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 || path.IndexOf(':', 2) >= 0) throw new InvalidDataException();
                    privateRoot = Path.GetFullPath(path);
                }
                report.AppendLine("Private directory: " + privateRoot);
                AttributeReport(report, "Directory", privateRoot);
                foreach (string name in new[] { "client-key.json", "transport.json", "sing-box-diagnostic.json" })
                    AttributeReport(report, name, Path.Combine(privateRoot, name));
            }
            catch (Exception e) { report.AppendLine("Context inspection: " + e.GetType().Name); }
            report.AppendLine("No private configuration content is included.");
            return report.ToString();
        }
        private static string StageLabel(string stage)
        {
            switch (stage)
            {
                case "local-preflight": return "Проверка файлов и доступов…";
                case "vk-transport": return "Соединение через VK…";
                case "local-proxy": return "Запуск отдельного тестового прокси…";
                case "encrypted-egress": return "Проверка выхода через Казахстан…";
                default: return null;
            }
        }
        private static string ReasonLabel(string reason)
        {
            switch (reason)
            {
                case "private-directory": return "Приложению недоступна папка профиля VK. Откройте подробности и скопируйте отчёт.";
                case "missing-command": return "Не найдена штатная команда Windows PowerShell. Права на профиль не изменены.";
                case "wrong-account": return "Профиль подготовлен другой учётной записью Windows.";
                case "private-acl": return "Не прошла проверка прав на приватные файлы. Права не изменены.";
                case "port-busy": return "Тестовый порт занят. Существующий процесс не затронут.";
                case "checksum": return "Контрольная сумма компонента отличается от проверенной версии.";
                case "existing-test": return "Найдена отметка другой проверки. Она не удалена автоматически.";
                case "offline-check": return "Клиент не принял один из тестовых конфигов. Подключение не запускалось.";
                case "vk-transport": return "Не удалось установить транспорт VK. Обычный VPN не изменён.";
                case "local-proxy": return "Не удалось запустить отдельный тестовый прокси.";
                case "encrypted-egress": return "Выход через Казахстан не подтверждён. VK ещё нельзя считать рабочим.";
                case "local-preflight": case "local-check": return "Локальная проверка не пройдена. Подключение не запускалось.";
                default: return null;
            }
        }
        internal VkDiagnosticResult Run(bool offline, string engine, Action<string> progress)
        {
            lock (gate) { if (running) throw new InvalidOperationException(); running = true; }
            var report = new StringBuilder();
            var locks = new List<FileStream>();
            KzVkDiagnostic.ProcessHost owner = null;
            bool passed = false, timedOut = false;
            int exit = -1;
            string reason = null, fault = null;
            Mutex operation = null; bool acquired = false;
            try
            {
                operation = new Mutex(false, "Global\\KzVpnControlOperation");
                try { acquired = operation.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) { reason = "Выполняется другая операция VPN. Дождитесь её завершения."; throw new InvalidOperationException(); }
                if (!offline && NetworkGuard.Exists()) { reason = "Полный VK уже включён или сохранена его защита. Проверяйте соединение из основного окна."; throw new InvalidOperationException(); }
                string root = FindRoot(), diagnostic = Path.Combine(root, "Transport", "Diagnostic");
                report.Append(ContextReport(root));
                report.AppendLine("Test: " + (offline ? "offline-files" : "one-explicit-SOCKS-request"));
                foreach (string name in new[] { "Start-Diagnostic.ps1", "Common.ps1", "ProcessHost.cs", "private-location.json" })
                    locks.Add(new FileStream(Path.Combine(diagnostic, name), FileMode.Open, FileAccess.Read, FileShare.Read));
                string eventName = "Local\\KzVkGui-" + Guid.NewGuid().ToString("N");
                var acl = new EventWaitHandleSecurity();
                acl.SetAccessRuleProtection(true, false);
                acl.AddAccessRule(new EventWaitHandleAccessRule(WindowsIdentity.GetCurrent().User, EventWaitHandleRights.FullControl, AccessControlType.Allow));
                bool created;
                lock (gate)
                {
                    stop = new EventWaitHandle(cancelled, EventResetMode.ManualReset, eventName, out created, acl);
                    if (!created) throw new InvalidOperationException();
                }
                string ps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");
                string arguments = "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + Arg(Path.Combine(diagnostic, "Start-Diagnostic.ps1")) +
                    " -Confirm START-ISOLATED-MIXED-TEST -SingBoxPath " + Arg(engine) +
                    (offline ? " -PreflightOnly" : " -ProbeOnce") + " -GuiStopEvent " + Arg(eventName);
                owner = new KzVkDiagnostic.ProcessHost();
                var process = owner.StartReporting(ps, arguments, delegate(string line)
                {
                    // Never display unfiltered PowerShell/helper output: keys and call links stay private.
                    if (line.Length > 160) return;
                    lock (report)
                    {
                        if (line == "KZVK_RESULT:PASS") { passed = true; report.AppendLine(line); }
                        else if (line.StartsWith("KZVK_STAGE:", StringComparison.Ordinal))
                        {
                            string label = StageLabel(line.Substring(11));
                            if (label != null) { report.AppendLine(line); if (progress != null) progress(label); }
                        }
                        else if (line.StartsWith("KZVK_REASON:", StringComparison.Ordinal))
                        {
                            string label = ReasonLabel(line.Substring(12));
                            if (label != null) { reason = label; report.AppendLine(line); }
                        }
                        else if (System.Text.RegularExpressions.Regex.IsMatch(line, @"^KZVK_CONTEXT:child_sid=S-1-[0-9-]+$|^KZVK_COMMAND:[A-Za-z]+(-[A-Za-z]+)+$|^KZVK_ERROR:[A-Za-z]+Exception$|^KZVK_ACL:(VK-Test|transport\.json|sing-box-diagnostic\.json|client-key\.json):(owner|unexpected_allow)=S-1-[0-9-]+$"))
                            report.AppendLine(line);
                    }
                }, Path.Combine(Path.GetDirectoryName(ps), "Modules"));
                DateTime deadline = DateTime.UtcNow.AddSeconds(100);
                DateTime? cancelDeadline = null;
                while (!process.WaitForExit(150))
                {
                    if (cancelled && !cancelDeadline.HasValue) cancelDeadline = DateTime.UtcNow.AddSeconds(25);
                    if (DateTime.UtcNow >= deadline || (cancelDeadline.HasValue && DateTime.UtcNow >= cancelDeadline.Value)) { timedOut = true; break; }
                }
                if (!timedOut) { process.WaitForExit(); exit = process.ExitCode; }
            }
            catch (Exception e) { fault = e.GetType().Name; }
            finally
            {
                // Closing this private job affects only the newly started diagnostic tree.
                try { if (owner != null) owner.Dispose(); }
                catch { cleanupFailed = true; }
                foreach (var file in locks) file.Dispose();
                if (acquired) operation.ReleaseMutex();
                if (operation != null) operation.Dispose();
                lock (gate) { if (stop != null) { stop.Dispose(); stop = null; } running = false; }
            }
            report.AppendLine("Exit: " + exit);
            report.AppendLine("Cancelled: " + cancelled);
            report.AppendLine("Timeout: " + timedOut);
            report.AppendLine("Owned process cleanup confirmed: " + !cleanupFailed);
            if (fault != null) report.AppendLine("Controller exception: " + fault);
            bool success = passed && exit == 0 && !cancelled && !timedOut && fault == null && !cleanupFailed;
            string summary = cleanupFailed ? "Не удалось подтвердить остановку тестовых процессов. Повторный запуск заблокирован." :
                cancelled ? "Проверка отменена. Тестовые процессы остановлены." :
                success ? (offline ? "Файлы и права проверены. Можно проверить подключение VK." : "Тестовый запрос прошёл через Казахстан. Обход белых списков и защита от утечек этим тестом не проверены.") :
                timedOut ? "Проверка превысила время ожидания. Её процессы остановлены." :
                reason ?? "Проверка не выполнена. Посмотрите локальный отчёт; настройки обычного VPN не менялись.";
            return new VkDiagnosticResult { Success = success, Summary = summary, Details = report.ToString() };
        }
        internal void Cancel() { lock (gate) { cancelled = true; if (stop != null) stop.Set(); } }
        public void Dispose()
        {
            if (running) { Cancel(); throw new InvalidOperationException("Wait for the diagnostic worker before disposing."); }
            if (cleanupFailed) throw new InvalidOperationException("Diagnostic cleanup is unconfirmed.");
        }
    }
}
