using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Threading;
using System.Web.Script.Serialization;

namespace KzVpn
{
    internal enum VkPhase { Off, Preparing, On, Stopping, FaultBlocked }

    // Full-PC mode is deliberately separate from the short diagnostic controller.
    // No server mutation, automatic startup, process-name killing or direct fallback.
    internal static class VkRuntime
    {
        internal const string FullHelperHash = "7F39B515075209575F35F802280DE0BF8A1FCF4E7C48FA89467763AB42983524";
        private static readonly object gate = new object();
        private static VkPhase phase;
        private static string message = "";
        private static bool busy, initialized;
        private static KzVkDiagnostic.ProcessHost owner;
        private static Process engineChild, transportChild;
        private static readonly List<FileStream> locks = new List<FileStream>();
        private static Settings activeSettings;
        private static DateTime sessionStarted;
        private static string lastSessionReport = "";
        private static Timer monitor;
        private static int monitorActive;
        private static long generation;
        private static bool guardInstalled;
        private static bool cleanupUncertain;
        private static bool hasError;
        private static Snapshot startedOrdinary;
        private static Settings startedOrdinarySettings;

        internal static VkPhase Phase { get { lock (gate) return phase; } }
        internal static bool Busy { get { lock (gate) return busy; } }
        internal static bool Engaged { get { lock (gate) return phase != VkPhase.Off; } }
        internal static bool HasError { get { lock (gate) return hasError || phase == VkPhase.FaultBlocked; } }
        internal static string Message { get { lock (gate) return message; } }
        internal static NetworkInterface TunnelInterface
        {
            get { foreach (var n in NetworkInterface.GetAllNetworkInterfaces()) if (n.Name == VkFullProfile.TunName && n.OperationalStatus == OperationalStatus.Up) return n; return null; }
        }
        [DllImport("iphlpapi.dll")] private static extern uint ConvertInterfaceIndexToLuid(uint index, out ulong luid);

        internal static void Initialize()
        {
            lock (gate)
            {
                if (initialized) return;
                initialized = true;
                try
                {
                    if (NetworkGuard.Exists()) { phase = VkPhase.FaultBlocked; guardInstalled = true; message = "Сохранена сетевая блокировка. Для восстановления обычной сети нажмите отключение после закрытия Claude."; }
                    else if (VkBrowserProxy.Pending) { phase = VkPhase.FaultBlocked; message = "Остались настройки браузерного прокси VK. Нажмите отключение для восстановления после закрытия Claude."; }
                }
                catch { phase = VkPhase.FaultBlocked; message = "Не удалось проверить сетевую защиту. Ничего не отключено. Запустите ярлык от администратора."; }
            }
        }
        private static void State(VkPhase value, string text, bool error = false) { lock (gate) { phase = value; message = text; hasError = error || value == VkPhase.FaultBlocked; } }
        private static void RequireAdmin() { if (!Program.Admin) throw new InvalidOperationException("Откройте KZ VPN через ярлык от администратора."); }
        private static void RequireClaudeOff()
        {
            // Probe failures must block disconnect, not silently allow it.
            if (Probe.Read("").ClaudeBusy) throw new InvalidOperationException("Claude работает или его состояние неизвестно. Операция отменена.");
        }
        private static void Begin(VkPhase next, Action action)
        {
            RequireAdmin();
            VkPhase previous;
            lock (gate) { if (busy) throw new InvalidOperationException("Дождитесь текущей операции."); previous = phase; busy = true; phase = next; hasError = false; generation++; }
            var worker = new Thread(delegate()
            {
                Mutex operation = null; bool acquired = false;
                try
                {
                        operation = new Mutex(false, "Global\\KzVpnControlOperation");
                        try { acquired = operation.WaitOne(0); } catch (AbandonedMutexException) { acquired = true; }
                        if (!acquired) throw new InvalidOperationException("Другая операция VPN ещё выполняется.");
                        action();
                }
                catch (Exception e)
                    {
                        string failure = e is NetworkGuardException || e is InvalidOperationException ? e.Message : "Локальная ошибка " + e.GetType().Name + ".";
                        if (acquired)
                        {
                            try
                            {
                                StopOwned(); ReleaseLocks(); activeSettings = null;
                                ClaudeProtection.ResumeOrdinaryCheck();
                                State(guardInstalled ? VkPhase.FaultBlocked : VkPhase.Off, "VK не подключён. " + failure + " Общая блокировка этой версией не устанавливалась.", true);
                            }
                            catch { State(VkPhase.FaultBlocked, "VK не подключён. Не удалось подтвердить очистку компонентов или прокси. Нажмите отключение. " + failure, true); }
                        }
                        else State(previous, failure, true);
                    }
                finally
                {
                    try { if (acquired) operation.ReleaseMutex(); if (operation != null) operation.Dispose(); }
                    finally { lock (gate) busy = false; }
                }
            }) { IsBackground = true, Name = "KZ VK operation" };
            try { worker.Start(); }
            catch { lock (gate) { phase = previous; busy = false; } throw; }
        }
        internal static void Start(Settings settings, bool switchFromOrdinary)
        {
            if (Engaged) throw new InvalidOperationException("Сначала завершите предыдущую операцию VK.");
            var copy = settings.Copy();
            Begin(VkPhase.Preparing, delegate { StartCore(copy, switchFromOrdinary); });
        }
        internal static void Stop()
        {
            RequireClaudeOff();
            Begin(VkPhase.Stopping, delegate
            {
                RequireClaudeOff(); StopOwned(); RequireClaudeOff();
                StopTransitionOrdinary(); RequireClaudeOff();
                // Removing only our own filters requires explicit user disconnect.
                NetworkGuard.Remove(); guardInstalled = false; ReleaseLocks(); activeSettings = null;
                ClaudeProtection.ResumeOrdinaryCheck();
                State(VkPhase.Off, "VK отключён. Обычная сеть разрешена; Claude защищён отдельно.");
            });
        }
        internal static void SwitchVariant(Settings settings)
        {
            if (Phase != VkPhase.On || Busy) throw new InvalidOperationException("Сначала отключите неисправный VK.");
            RequireAdmin(); RequireClaudeOff();
            var copy = settings.Copy();
            // Reject invalid selection or binary before stopping a working connection.
            copy.VkArguments(); string helper = VkVariants.HelperPath(copy); RequireRegular(helper);
            if (Hash(helper) != VkVariants.ExpectedHash(copy)) throw new InvalidOperationException("Компонент выбранного варианта не прошёл проверку.");
            if (activeSettings == null || !String.Equals(copy.Engine, activeSettings.Engine, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(copy.StandardConfig, activeSettings.StandardConfig, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Пути обычного VPN изменились. Сначала отключите VK.");
            Begin(VkPhase.Preparing, delegate
            {
                RequireClaudeOff(); StopOwned(); ReleaseLocks(); activeSettings = null;
                StartCore(copy, false);
            });
        }
        internal static void SwitchToOrdinary(Settings settings)
        {
            if (Phase != VkPhase.On || Busy) throw new InvalidOperationException("Сначала восстановите или явно отключите текущий VK-режим.");
            RequireClaudeOff(); var copy = settings.Copy();
            Begin(VkPhase.Preparing, delegate
            {
                if (activeSettings == null || !String.Equals(PathRules.Normalize(copy.Engine), PathRules.Normalize(activeSettings.Engine), StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(PathRules.Normalize(copy.StandardConfig), PathRules.Normalize(activeSettings.StandardConfig), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Путь клиента или обычного профиля изменился. Переключение отменено.");
                RequireClaudeOff(); StopOwned(); RequireClaudeOff();
                int result = Helper.Run(new[] { "--helper-start", Helper.Encode(copy.Engine), Helper.Encode(copy.StandardConfig) });
                if (result != 0) throw new InvalidOperationException(Helper.Error(result));
                var deadline = DateTime.UtcNow.AddSeconds(30); Snapshot state = null;
                while (DateTime.UtcNow < deadline)
                {
                    state = Probe.Read(copy.Engine);
                    if (state.Pid != 0 && IsOrdinary(state, copy)) { startedOrdinary = state; startedOrdinarySettings = copy; }
                    if (state.State == Tunnel.On && IsOrdinary(state, copy)) break;
                    Thread.Sleep(250);
                }
                if (state == null || state.State != Tunnel.On || !IsOrdinary(state, copy)) throw new InvalidOperationException("Обычный VPN не подтвердил запуск. Claude остаётся без сети.");
                // The unchanged ordinary profile intentionally uses many public
                // prefixes, excluding LAN. Do not incorrectly require /0 or /1.
                // Claude permits remain tied to the verified ordinary interface.
                var routeDeadline = DateTime.UtcNow.AddSeconds(15);
                while (ClaudeProtection.OrdinaryLuid(copy) == 0 && DateTime.UtcNow < routeDeadline) Thread.Sleep(150);
                if (ClaudeProtection.OrdinaryLuid(copy) == 0) throw new InvalidOperationException("Обычный VPN не подтвердил свой интерфейс.");
                NetworkGuard.Remove(); guardInstalled = false; ReleaseLocks(); activeSettings = null;
                startedOrdinary = null; startedOrdinarySettings = null;
                ClaudeProtection.ResumeOrdinaryCheck();
                State(VkPhase.Off, "Переключено на обычный VPN.");
            });
        }
        private static void StartCore(Settings settings, bool switching)
        {
            State(VkPhase.Preparing, "Проверка локальных компонентов…");
            RequireClaudeOff();
            VkBrowserProxy.Preflight();
            Snapshot ordinary = Probe.Read(settings.Engine);
            if (switching) { RequireClaudeOff(); if (ordinary.State != Tunnel.On || !IsOrdinary(ordinary, settings)) throw new InvalidOperationException("Не удалось подтвердить принадлежность обычного VPN."); }
            else if (ordinary.State != Tunnel.Off) throw new InvalidOperationException("Уже работает VPN или неизвестный sing-box. Он не будет остановлен.");
            if (NetworkGuard.Exists()) throw new InvalidOperationException("Обнаружена прежняя сетевая блокировка. Сначала восстановите её через явное отключение.");
            VkNetworkChecks.AssertNoSubnetCollision();
            PhysicalLink link = PhysicalLink.Read();
            Prepared prepared = Prepare(settings, link, true);
            CheckPorts();
            activeSettings = settings.Copy();
            sessionStarted = DateTime.UtcNow;
            ClaudeProtection.BlockForVk();
            if (switching)
            {
                RequireClaudeOff();
                int stopped = Helper.Run(new[] { "--helper-stop", Helper.Encode(settings.Engine), Helper.Encode(settings.StandardConfig), ordinary.Pid.ToString(), ordinary.StartTicks.ToString(), settings.ClaudeWatch ? "watch" : "nowatch" });
                if (stopped != 0) throw new InvalidOperationException(Helper.Error(stopped));
                var until = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < until && ProcessAlive(ordinary.Pid, ordinary.StartTicks)) Thread.Sleep(100);
                if (ProcessAlive(ordinary.Pid, ordinary.StartTicks)) throw new InvalidOperationException("Прежний процесс ещё завершается; новый режим не запущен.");
            }
            if (Probe.EnginePresent()) throw new InvalidOperationException("Обнаружен другой sing-box. Запуск отменён без его остановки.");
            State(VkPhase.Preparing, "Создание защищённого интерфейса VK…");
            owner = new KzVkDiagnostic.ProcessHost();
            engineChild = owner.Start(settings.Engine, "run -c " + PathRules.Quote(prepared.Profile), false);
            NetworkInterface vkTun = WaitForTunRoutes(delegate { return TunnelInterface; },
                delegate { return !engineChild.HasExited; }, false);
            RequireDefaultTunRoutes(vkTun);
            State(VkPhase.Preparing, "Соединение транспорта VK…");
            transportChild = owner.Start(prepared.Helper, "run -config " + PathRules.Quote(prepared.Transport) + " -bootstrap-dns 127.0.0.1:19553" + settings.VkArguments(), true);
            var deadline = DateTime.UtcNow.AddSeconds(65);
            while (DateTime.UtcNow < deadline)
            {
                if (engineChild.HasExited || transportChild.HasExited) throw new InvalidOperationException(ChildFailure());
                if (TransportReady()) break;
                Thread.Sleep(250);
            }
            if (!TransportReady()) throw new InvalidOperationException("VK не подтвердил готовность. Отключите режим для восстановления обычной сети.");
            if (!ProbeEgress().Success) throw new InvalidOperationException("Транспорт VK запущен, но выход через Казахстан не подтверждён.");
            VkNetworkChecks.AssertOwnedHealthListener(engineChild);
            RequireClaudeOff(); VkBrowserProxy.Enable();
            State(VkPhase.On, "VK подключён: туннель и браузерный прокси. Белые списки проверяются отдельно.");
            monitor = new Timer(Monitor, null, 1000, 1000);
        }
        private static void Monitor(object unused)
        {
            if (Interlocked.Exchange(ref monitorActive, 1) != 0) return;
            long observed; lock (gate) observed = generation;
            try
            {
                if (Busy || owner == null) return;
                if (engineChild == null || transportChild == null || engineChild.HasExited || transportChild.HasExited || TunnelInterface == null)
                    Begin(VkPhase.Stopping, delegate { StopOwned(); ReleaseLocks(); activeSettings = null; ClaudeProtection.ResumeOrdinaryCheck(); State(VkPhase.Off, "VK прервался. Его компоненты и прокси отключены. Доступ без VPN разрешён, Claude защищён отдельно."); });
                else if (!TransportReady()) MonitorState(observed, VkPhase.FaultBlocked, "VK переподключается. Можно отключить его для обычного доступа к сети.");
                else if (!VkBrowserProxy.IsActive()) MonitorState(observed, VkPhase.FaultBlocked, "Настройки браузерного прокси изменены. Отключите VK перед повторным подключением.");
                else MonitorState(observed, VkPhase.On, "VK подключён: туннель и браузерный прокси.");
            }
            catch { MonitorState(observed, VkPhase.FaultBlocked, "Состояние VK не подтверждено. Нажмите отключение для очистки его компонентов."); }
            finally { Interlocked.Exchange(ref monitorActive, 0); }
        }
        private static void MonitorState(long observed, VkPhase value, string text)
        { lock (gate) { if (observed != generation || busy) return; phase = value; message = text; } }
        private static bool TransportReady()
        {
            try { var obj = Json(owner.LatestStatus); return Text(obj, "state") == "transport_ready" && Convert.ToInt32(obj["active_conns"]) > 0; } catch { return false; }
        }
        private static string ChildFailure()
        {
            bool engineExited = engineChild != null && engineChild.HasExited;
            Process child = engineExited ? engineChild : transportChild;
            int exitCode = child == null ? -1 : child.ExitCode;
            // Only bounded structured status is examined. Never expose raw stderr,
            // helper messages, invite URLs, keys, or arbitrary upstream codes.
            string code = engineExited ? "engine_exited" : SafeTransportError(owner == null ? null : owner.LatestStatus);
            return (engineExited ? "Клиент sing-box" : "Транспорт VK") + " завершился. Код: " + code +
                "; exit=" + exitCode.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".";
        }
        internal static string SafeTransportError(string status)
        {
            try
            {
                if (status == null || status.Length > 8192) return "status_unavailable";
                var item = Json(status);
                if (Text(item, "state") != "error") return "status_unavailable";
                switch (Text(item, "code"))
                {
                    case "bootstrap_failed": return "bootstrap_failed";
                    case "bootstrap_dns_failed": return "bootstrap_dns_failed";
                    case "bootstrap_network_timeout": return "bootstrap_network_timeout";
                    case "bootstrap_network_failed": return "bootstrap_network_failed";
                    case "bootstrap_api_failed": return "bootstrap_api_failed";
                    case "bootstrap_timeout": return "bootstrap_timeout";
                    case "manual_authentication_required": return "manual_authentication_required";
                    case "manual_credentials_invalid": return "manual_credentials_invalid";
                    case "loopback_port_unavailable": return "loopback_port_unavailable";
                    case "packet_forwarding_failed": return "packet_forwarding_failed";
                    case "invalid_config": return "invalid_config";
                    case "invalid_bootstrap_dns": return "invalid_bootstrap_dns";
                    case "invalid_arguments": return "invalid_arguments";
                    default: return "unclassified_transport_error";
                }
            }
            catch { return "status_unavailable"; }
        }
        // Only a user's full-mode start or explicit test button invokes this network request.
        private static VkDiagnosticResult ProbeEgress()
        {
            if (engineChild == null || transportChild == null || engineChild.HasExited || transportChild.HasExited || TunnelInterface == null)
                return new VkDiagnosticResult { Success = false, Summary = "Текущий VK-туннель не готов.", Details = "Full VK health: not ready. No process was stopped." };
            string curl = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
            VkNetworkChecks.AssertOwnedHealthListener(engineChild);
            RequireRegular(curl);
            bool success, browserSuccess;
            using (var imageLock = new FileStream(curl, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var check = new KzVkDiagnostic.ProcessHost())
            {
                var response = check.Probe(curl, "--disable --silent --show-error --fail --noproxy \"\" --proxy socks5://127.0.0.1:10980 --connect-timeout 10 --max-time 15 --proto =https https://1.1.1.1/cdn-cgi/trace", 17000);
                var matches = System.Text.RegularExpressions.Regex.Matches(response.Output, @"(?m)^ip=([^\r\n]+)\r?$");
                success = response.ExitCode == 0 && matches.Count == 1 && matches[0].Groups[1].Value == "212.19.134.251" && !engineChild.HasExited && !transportChild.HasExited;
                var browserResponse = check.Probe(curl, "--disable --silent --show-error --fail --noproxy \"\" --proxy http://127.0.0.1:10980 --connect-timeout 10 --max-time 20 --proto =https https://www.cloudflare.com/cdn-cgi/trace", 22000);
                var browserMatches = System.Text.RegularExpressions.Regex.Matches(browserResponse.Output, @"(?m)^ip=([^\r\n]+)\r?$");
                browserSuccess = browserResponse.ExitCode == 0 && browserMatches.Count == 1 && browserMatches[0].Groups[1].Value == "212.19.134.251" && !engineChild.HasExited && !transportChild.HasExited;
            }
            return new VkDiagnosticResult { Success = success && browserSuccess,
                Summary = success && browserSuccess ? "SOCKS и браузерный HTTP-прокси подтвердили выход в Казахстане. ChatGPT, белые списки и утечки проверяются отдельно." : "Не все пути VK подтвердили выход через Казахстан. Туннель не отключён.",
                Details = "Full VK / owned SOCKS: " + (success ? "PASS" : "FAIL") + " / owned HTTP CONNECT + DNS: " + (browserSuccess ? "PASS" : "FAIL") + "\r\nNo tunnel or transport was restarted. Probe child cleanup confirmed. No keys or raw response included." };
        }
        internal static VkDiagnosticResult TestCurrent()
        {
            lock (gate) { if (busy || phase != VkPhase.On) throw new InvalidOperationException("Дождитесь готовности полного VK."); busy = true; generation++; }
            try { return ProbeEgress(); }
            finally { lock (gate) busy = false; }
        }
        internal static string TransportSummary()
        {
            try
            {
                var status = Json(owner.LatestStatus); int count = Convert.ToInt32(status["active_conns"]);
                if (count < 0 || count > 10 || activeSettings == null) return "Статистика VK недоступна";
                return VkVariants.Name(activeSettings.VkVariant) + " · соединений: " + count +
                    (activeSettings.VkConnections == 0 ? " (по профилю)" : " / " + activeSettings.VkConnections);
            }
            catch { return "Статистика VK недоступна"; }
        }
        internal static string SessionReport()
        {
            Settings value = activeSettings;
            if (value == null) return lastSessionReport;
            string code = SafeTransportError(owner == null ? null : owner.LatestStatus);
            return "KZ VPN " + ReleaseInfo.Version + " / manual VK comparison\r\nVariant: " + VkVariants.Name(value.VkVariant) +
                "\r\nStarted UTC: " + sessionStarted.ToString("o") + "\r\nSnapshot UTC: " + DateTime.UtcNow.ToString("o") +
                "\r\nPhase: " + Phase + "\r\n" + TransportSummary() + "\r\nTransport error: " + code +
                "\r\nHelper SHA256: " + VkVariants.ExpectedHash(value) +
                "\r\nChat reply and Yota whitelist success: NOT VERIFIED by this report. No keys, invite links or raw logs included.";
        }
        internal static VkDiagnosticResult TestPerformance()
        {
            RequireClaudeOff();
            lock (gate) { if (busy || phase != VkPhase.On) throw new InvalidOperationException("Для замера включите полный VK в этом окне приложения."); busy = true; generation++; }
            try
            {
                return VkPerformance.Run(delegate
                {
                    RequireClaudeOff();
                    if (engineChild == null || transportChild == null || engineChild.HasExited || transportChild.HasExited || TunnelInterface == null || !TransportReady())
                        throw new InvalidOperationException("VK прервался. Замер остановлен без прямого обхода туннеля.");
                    VkNetworkChecks.AssertOwnedHealthListener(engineChild);
                }, delegate {
                    string summary = TransportSummary();
                    try {
                        var status = Json(owner.LatestStatus);
                        long stalls = Convert.ToInt64(status["write_stalls"]), reconnects = Convert.ToInt64(status["reconnects"]);
                        if (stalls >= 0 && reconnects >= 0) return summary + "; write_stalls=" + stalls + "; reconnects=" + reconnects;
                    } catch { }
                    return summary + "; write counters unavailable";
                });
            }
            finally { lock (gate) busy = false; }
        }
        private static void StopOwned()
        {
            if (activeSettings != null) lastSessionReport = SessionReport() + "\r\nSession cleanup requested UTC: " + DateTime.UtcNow.ToString("o");
            lock (gate) generation++;
            if (monitor != null) { monitor.Dispose(); monitor = null; }
            VkBrowserProxy.Restore();
            if (cleanupUncertain) throw new InvalidOperationException("Остановка компонентов ранее не подтвердилась. Требуется проверка оставшихся процессов.");
            if (owner != null)
            {
                try { owner.Dispose(); }
                catch { cleanupUncertain = true; throw new InvalidOperationException("Не подтверждена остановка компонентов VK. Повторное нажатие не обходит проверку принадлежности процессов."); }
                owner = null; engineChild = null; transportChild = null;
            }
            // An orphan guard has no authority to terminate a pre-existing process.
        }
        private static void StopTransitionOrdinary()
        {
            if (startedOrdinary == null) return;
            if (ProcessAlive(startedOrdinary.Pid, startedOrdinary.StartTicks))
            {
                RequireClaudeOff();
                int result = Helper.Run(new[] { "--helper-stop", Helper.Encode(startedOrdinarySettings.Engine), Helper.Encode(startedOrdinarySettings.StandardConfig), startedOrdinary.Pid.ToString(), startedOrdinary.StartTicks.ToString(), startedOrdinarySettings.ClaudeWatch ? "watch" : "nowatch" });
                if (result != 0) throw new InvalidOperationException(Helper.Error(result));
                var until = DateTime.UtcNow.AddSeconds(10);
                while (DateTime.UtcNow < until && ProcessAlive(startedOrdinary.Pid, startedOrdinary.StartTicks)) Thread.Sleep(100);
                if (ProcessAlive(startedOrdinary.Pid, startedOrdinary.StartTicks)) throw new InvalidOperationException("Новый обычный процесс не завершился.");
            }
            startedOrdinary = null; startedOrdinarySettings = null;
        }
        private static bool ProcessAlive(int id, long ticks)
        { try { using (var p = Process.GetProcessById(id)) return !p.HasExited && p.StartTime.ToUniversalTime().Ticks == ticks; } catch (ArgumentException) { return false; } }
        private static bool IsOrdinary(Snapshot snapshot, Settings settings)
        {
            try { using (var p = new ManagementObject("Win32_Process.Handle='" + snapshot.Pid + "'")) { p.Get(); return Helper.MatchesConfig(p["CommandLine"] as string, settings.StandardConfig) && ProcessAlive(snapshot.Pid, snapshot.StartTicks); } } catch { return false; }
        }
        private static void AllowTun(NetworkInterface adapter)
        {
            if (adapter == null || adapter.OperationalStatus != OperationalStatus.Up || adapter.Description.IndexOf("sing-tun", StringComparison.OrdinalIgnoreCase) < 0) throw new InvalidOperationException("Не подтверждён интерфейс sing-box.");
            ulong luid; if (ConvertInterfaceIndexToLuid((uint)adapter.GetIPProperties().GetIPv4Properties().Index, out luid) != 0) throw new InvalidOperationException("Не найден идентификатор VPN-интерфейса.");
            NetworkGuard.AllowTunnel(luid);
        }
        private static NetworkInterface WaitForTunRoutes(Func<NetworkInterface> readAdapter, Func<bool> engineAlive, bool requireIPv6)
        {
            // Windows exposes an Up adapter before sing-box Start has finished adding
            // its routes. Wait for the existing strict predicates, never add routes
            // here or remove the guard while readiness remains unconfirmed.
            var elapsed = Stopwatch.StartNew();
            while (elapsed.ElapsedMilliseconds < 15000)
            {
                if (!engineAlive()) throw new InvalidOperationException("Клиент VPN завершился до готовности маршрутов.");
                NetworkInterface adapter = readAdapter();
                bool ready = false;
                if (adapter != null)
                {
                    try
                    {
                        RequireDefaultTunRoutes(adapter);
                        if (requireIPv6) RequireIPv6TunRoutes(adapter);
                        ready = true;
                    }
                    catch (InvalidOperationException) { } // An expected route is not present yet.
                    catch (NetworkInformationException) { } // The adapter is still being configured.
                }
                if (ready && engineAlive()) return adapter;
                Thread.Sleep(150);
            }
            throw new InvalidOperationException("Маршруты VPN не появились вовремя.");
        }
        private static void RequireDefaultTunRoutes(NetworkInterface adapter)
        {
            if (adapter == null) throw new InvalidOperationException("VPN-интерфейс отсутствует.");
            int index = adapter.GetIPProperties().GetIPv4Properties().Index; bool whole = false, lower = false, upper = false;
            using (var search = new ManagementObjectSearcher("SELECT Destination,Mask,InterfaceIndex FROM Win32_IP4RouteTable WHERE InterfaceIndex = " + index.ToString(System.Globalization.CultureInfo.InvariantCulture)))
                foreach (ManagementObject route in search.Get()) using (route)
                {
                    if (Convert.ToInt32(route["InterfaceIndex"]) != index) continue;
                    string dest = Convert.ToString(route["Destination"]), mask = Convert.ToString(route["Mask"]);
                    whole |= dest == "0.0.0.0" && mask == "0.0.0.0";
                    lower |= dest == "0.0.0.0" && mask == "128.0.0.0";
                    upper |= dest == "128.0.0.0" && mask == "128.0.0.0";
                }
            if (!whole && !(lower && upper)) throw new InvalidOperationException("Не подтверждены маршруты всего IPv4 через TUN.");
        }
        private static void RequireIPv6TunRoutes(NetworkInterface adapter)
        {
            if (adapter == null) throw new InvalidOperationException("Нет подтверждённого IPv6 TUN.");
            int index = adapter.GetIPProperties().GetIPv6Properties().Index;
            bool whole = false, lower = false, upper = false;
            using (var search = new ManagementObjectSearcher(new ManagementScope(@"\\.\root\StandardCimv2"),
                new ObjectQuery("SELECT InterfaceIndex,DestinationPrefix FROM MSFT_NetRoute WHERE AddressFamily=23")))
                foreach (ManagementObject route in search.Get()) using (route)
                {
                    if (Convert.ToInt32(route["InterfaceIndex"]) != index) continue;
                    string prefix = Convert.ToString(route["DestinationPrefix"]);
                    whole |= prefix == "::/0"; lower |= prefix == "::/1"; upper |= prefix == "8000::/1";
                }
            if (!whole && !(lower && upper)) throw new InvalidOperationException("Обычный VPN не подтвердил маршрутизацию IPv6. Сетевая защита сохранена.");
        }
        private sealed class Prepared { internal string Helper, Profile, Transport; }
#if KZVPN_CHECKS
        internal static string TestHelperOverride, TestProfileOverride;
#endif
        internal static string PrivateRoot()
        {
            string diagRoot = VkDiagnosticRunner.TryFindRoot();
            if (diagRoot != null)
            {
                string locator = Path.Combine(diagRoot, "Transport", "Diagnostic", "private-location.json");
                if (File.Exists(locator))
                {
                    var data = Json(ReadBounded(locator, 4096));
                    if (data.Count != 3 || Convert.ToInt32(data["version"]) != 1 || Text(data, "owner_sid") != WindowsIdentity.GetCurrent().User.Value) throw new InvalidOperationException("Профиль принадлежит другой учётной записи.");
                    string root = PathRules.Normalize(Text(data, "private_root")); RequirePrivate(root); return root;
                }
            }
            return FallbackRoot();
        }
        private static string fallbackRoot;
        // A computer without the diagnostic locator — for example a device that only
        // used the registration key — keeps its private material in the application's
        // own protected folder. An existing locator always wins, so an established
        // installation is never relocated and its private ACLs stay untouched.
        private static string FallbackRoot()
        {
            lock (gate)
            {
                if (fallbackRoot != null) { RequirePrivate(fallbackRoot); return fallbackRoot; }
                string root = Path.Combine(DeviceIdentity.Folder, "VK");
                Directory.CreateDirectory(root);
                for (string part = root; !String.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
                    if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Приватный путь содержит ссылку.");
                var identity = WindowsIdentity.GetCurrent().User;
                var acl = Directory.GetAccessControl(root);
                acl.SetOwner(identity);
                acl.SetAccessRuleProtection(true, false);
                foreach (string sid in new[] { identity.Value, "S-1-5-18", "S-1-5-32-544" })
                    acl.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid), FileSystemRights.FullControl,
                        InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
                Directory.SetAccessControl(root, acl);
                RequirePrivate(root);
                fallbackRoot = root;
                return root;
            }
        }
        internal static string DefaultHelper
        {
            get
            {
#if KZVPN_CHECKS
                if (!String.IsNullOrWhiteSpace(TestHelperOverride)) return PathRules.Normalize(TestHelperOverride);
#endif
                string diagRoot = VkDiagnosticRunner.TryFindRoot();
                if (diagRoot != null)
                {
                    string diagHelper = Path.Combine(diagRoot, "Transport", "bin", "kz-vk-full-transport.exe");
                    if (File.Exists(diagHelper)) return diagHelper;
                }
                string pkg = Settings.PackageRoot;
                foreach (string candidate in new[] {
                    Path.Combine(pkg, "transport", "bin", "kz-vk-full-transport.exe"),
                    Path.Combine(pkg, "Transport", "bin", "kz-vk-full-transport.exe"),
                    Path.Combine(pkg, "kz-vk-full-transport.exe") })
                {
                    if (File.Exists(candidate)) return candidate;
                }
                for (var dir = new DirectoryInfo(pkg); dir != null; dir = dir.Parent)
                {
                    string repoHelper = Path.Combine(dir.FullName, "transport", "bin", "kz-vk-full-transport.exe");
                    if (File.Exists(repoHelper)) return repoHelper;
                    string repoV4 = Path.Combine(dir.FullName, "transport", "bin", "kz-vk-full-transport-v4.exe");
                    if (File.Exists(repoV4)) return repoV4;
                }
                return Path.Combine(pkg, "transport", "bin", "kz-vk-full-transport.exe");
            }
        }
        internal static string DefaultProfile
        {
            get
            {
#if KZVPN_CHECKS
                if (!String.IsNullOrWhiteSpace(TestProfileOverride)) return PathRules.Normalize(TestProfileOverride);
#endif
                return Path.Combine(PrivateRoot(), "sing-box-vk-full-v1.json");
            }
        }
        internal static string PrepareOffline(Settings settings)
        {
            try { VkNetworkChecks.AssertNoSubnetCollision(); Prepare(settings.Copy(), PhysicalLink.Read(), false); return "PASS: Full VK profile, subnet preflight and both executables checked offline. No TUN, WFP, DNS, route or network operation was started."; }
            finally { ReleaseLocks(); }
        }
        private static Prepared Prepare(Settings settings, PhysicalLink link, bool retain)
        {
            string root = PrivateRoot(), helper = VkVariants.HelperPath(settings);
            string profile = String.IsNullOrWhiteSpace(settings.VkConfig) ? DefaultProfile : settings.VkConfig;
            string diagnostic = Path.Combine(root, "sing-box-diagnostic.json"), transport = Path.Combine(root, "transport.json");
            foreach (string path in new[] { settings.Engine, helper }) { RequireRegular(path); locks.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)); }
            if (!Helper.TrustedEngine(settings.Engine) || Hash(helper) != VkVariants.ExpectedHash(settings)) throw new InvalidOperationException("Выберите проверенные компоненты полной версии VK; прежний диагностический TURN-клиент не подходит.");
            RequireRegular(settings.StandardConfig); locks.Add(new FileStream(settings.StandardConfig, FileMode.Open, FileAccess.Read, FileShare.Read));
            if (!settings.TrustsStandardConfig()) throw new InvalidOperationException("Обычный профиль отличается от проверенного. Он не изменён; переключение заблокировано.");
            RequirePrivate(diagnostic); RequirePrivate(transport);
            foreach (string path in new[] { diagnostic, transport }) locks.Add(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read));
            string baseline = ReadBounded(diagnostic, 65536);
            string candidate = VkFullProfile.Build(baseline, helper, link.Name, link.Dns);
            if (!String.Equals(PathRules.Normalize(profile), PathRules.Normalize(DefaultProfile), StringComparison.OrdinalIgnoreCase))
            {
                RequirePrivate(profile); VkFullProfile.Validate(ReadBounded(profile, 65536), baseline, helper, link.Name, link.Dns);
            }
            else
            {
                // Only our fixed generated file may be regenerated for another physical network.
                // Never overwrite the diagnostic profile or a user-selected custom file.
                if (File.Exists(profile))
                {
                    RequirePrivate(profile);
                    // A file at the generated name must still be our exact template,
                    // allowing only its former validated physical adapter/DNS/helper.
                    // The issued address is not one of those allowances: after a
                    // re-registration the server can hand out another address, and the
                    // previous generated file then simply no longer matches the current
                    // diagnostic baseline. It is our own generated artifact under the
                    // protected private root, so an out-of-date copy is regenerated by
                    // the code below instead of blocking VK forever.
                    try
                    {
                        string existing = ReadBounded(profile, 65536);
                        var previous = Json(existing);
                        var oldOutbound = (Dictionary<string, object>)((System.Collections.ArrayList)previous["outbounds"])[0];
                        var oldDns = (Dictionary<string, object>)((System.Collections.ArrayList)((Dictionary<string, object>)previous["dns"])["servers"])[0];
                        var oldRule = (Dictionary<string, object>)((System.Collections.ArrayList)((Dictionary<string, object>)previous["route"])["rules"])[2];
                        string oldHelper = Convert.ToString(((System.Collections.ArrayList)oldRule["process_path"])[0]);
                        VkFullProfile.Validate(existing, baseline, oldHelper, Text(oldOutbound, "bind_interface"), Text(oldDns, "server"));
                    }
                    catch (InvalidDataException) { }
                }
                string temporary = Path.Combine(root, "full-profile-" + Guid.NewGuid().ToString("N") + ".tmp");
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    using (var writer = new StreamWriter(output, new System.Text.UTF8Encoding(false))) writer.Write(candidate);
                    RequirePrivate(temporary);
                    if (File.Exists(profile)) File.Replace(temporary, profile, null); else File.Move(temporary, profile);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            RequirePrivate(profile); locks.Add(new FileStream(profile, FileMode.Open, FileAccess.Read, FileShare.Read));
            VkFullProfile.Validate(ReadBounded(profile, 65536), baseline, helper, link.Name, link.Dns);
            if (KzVkDiagnostic.ProcessHost.Check(settings.Engine, "check -c " + PathRules.Quote(profile), 15000) != 0 ||
                KzVkDiagnostic.ProcessHost.Check(helper, "check -config " + PathRules.Quote(transport) + settings.VkArguments(), 15000) != 0)
                throw new InvalidOperationException("Компонент отклонил конфигурацию. Сырые сообщения скрыты для защиты ключей.");
            return new Prepared { Helper = helper, Profile = profile, Transport = transport };
        }
        private static void ReleaseLocks() { foreach (var file in locks) file.Dispose(); locks.Clear(); }
        private static string Hash(string path) { using (var file = File.OpenRead(path)) using (var sha = SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(file)).Replace("-", ""); }
        private static void RequireRegular(string path)
        {
            FilePathSafety.RequireRegular(path);
        }
        internal static void RequirePrivate(string path)
        {
            bool directory = Directory.Exists(path);
            if (!directory) RequireRegular(path);
            for (string part = path; !String.IsNullOrEmpty(part); part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Приватный путь содержит ссылку.");
            FileSystemSecurity acl = directory ? (FileSystemSecurity)Directory.GetAccessControl(path) : File.GetAccessControl(path);
            var allowed = new HashSet<string>(new[] { WindowsIdentity.GetCurrent().User.Value, "S-1-5-18", "S-1-5-32-544" });
            if (!allowed.Contains(acl.GetOwner(typeof(SecurityIdentifier)).Value)) throw new InvalidOperationException("Неподтверждённый владелец приватного файла.");
            foreach (FileSystemAccessRule rule in acl.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (rule.AccessControlType == AccessControlType.Allow && !allowed.Contains(rule.IdentityReference.Value)) throw new InvalidOperationException("Приватный профиль доступен другой учётной записи.");
        }
        private static string ReadBounded(string path, int limit) { RequireRegular(path); if (new FileInfo(path).Length > limit) throw new InvalidDataException(); return File.ReadAllText(path); }
        private static Dictionary<string, object> Json(string value) { if (value == null || value.Length > 65536) throw new InvalidDataException(); return new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(value); }
        private static string Text(Dictionary<string, object> value, string key) { return Convert.ToString(value[key]); }
        private static void CheckPorts()
        {
            var properties = IPGlobalProperties.GetIPGlobalProperties();
            foreach (var point in properties.GetActiveTcpListeners()) if (point.Port == 19553 || point.Port == 10980) throw new InvalidOperationException("Порт VK занят. Закройте только окно теста и дождитесь его завершения.");
            foreach (var point in properties.GetActiveUdpListeners()) if (point.Port == 19553 || point.Port == 19090 || point.Port == 19091 || point.Port == 10980) throw new InvalidOperationException("Порт VK занят; существующий процесс не затронут.");
        }
        private sealed class PhysicalLink
        {
            internal string Name, Dns;
            private static string FirstIpv4Dns(NetworkInterface adapter)
            {
                try
                {
                    foreach (var address in adapter.GetIPProperties().DnsAddresses)
                        if (address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(address) && !address.Equals(IPAddress.Any))
                            return address.ToString();
                }
                catch { }
                return null;
            }
            private static bool HasIpv4Gateway(NetworkInterface adapter)
            {
                try
                {
                    foreach (var gw in adapter.GetIPProperties().GatewayAddresses)
                        if (gw.Address != null && gw.Address.AddressFamily == AddressFamily.InterNetwork && !gw.Address.Equals(IPAddress.Any))
                            return true;
                }
                catch { }
                return false;
            }
            private static int AdapterRank(NetworkInterface adapter)
            {
                int rank = 0;
                if (FirstIpv4Dns(adapter) != null) rank += 1000;
                if (HasIpv4Gateway(adapter)) rank += 500;
                if (adapter.NetworkInterfaceType == NetworkInterfaceType.Ethernet || adapter.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet) rank += 200;
                else if (adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211) rank += 100;
                return rank;
            }
            internal static PhysicalLink Read()
            {
                var candidates = new Dictionary<int, NetworkInterface>();
                var hardware = new HashSet<int>();
                using (var search = new ManagementObjectSearcher("SELECT InterfaceIndex FROM Win32_NetworkAdapter WHERE PhysicalAdapter=True"))
                    foreach (ManagementObject adapter in search.Get()) using (adapter) if (adapter["InterfaceIndex"] != null) hardware.Add(Convert.ToInt32(adapter["InterfaceIndex"]));
                foreach (var n in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (n.OperationalStatus != OperationalStatus.Up || n.NetworkInterfaceType == NetworkInterfaceType.Loopback || n.Description.IndexOf("sing-tun", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                    try { int index = n.GetIPProperties().GetIPv4Properties().Index; if (hardware.Contains(index)) candidates[index] = n; } catch { }
                }
                NetworkInterface selected = null; int bestMetric = Int32.MaxValue; int bestRank = Int32.MinValue; long bestSpeed = -1;
                using (var search = new ManagementObjectSearcher("SELECT InterfaceIndex,Metric1 FROM Win32_IP4RouteTable WHERE Destination='0.0.0.0' AND Mask='0.0.0.0'"))
                    foreach (ManagementObject route in search.Get()) using (route)
                    {
                        int index = Convert.ToInt32(route["InterfaceIndex"]), score = Convert.ToInt32(route["Metric1"]);
                        if (!candidates.ContainsKey(index)) continue;
                        var candidate = candidates[index];
                        int rank = AdapterRank(candidate);
                        long speed = candidate.Speed;
                        bool better = selected == null || score < bestMetric ||
                            (score == bestMetric && (rank > bestRank || (rank == bestRank && speed > bestSpeed)));
                        if (better) { bestMetric = score; bestRank = rank; bestSpeed = speed; selected = candidate; }
                    }
                if (selected == null) throw new InvalidOperationException("Не удалось найти активную исходную сеть для VK. Проверьте Wi-Fi или кабель.");
                string dns = FirstIpv4Dns(selected);
                if (dns == null) throw new InvalidOperationException("У исходного адаптера нет IPv4 DNS для подключения VK.");
                return new PhysicalLink { Name = selected.Name, Dns = dns };
            }
        }
    }
}
