using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;

namespace KzVpn
{
    internal static class ClaudeProtection
    {
        private const string WatchOffStatus = "Слежение за Claude выключено в настройках";
        private static readonly object gate = new object();
        private static Timer timer;
        private static Settings settings;
        private static int running;
        private static bool suspended;
        private static bool watching = true;
        private static string status = "Защита Claude ещё не проверена";
        private static int verifiedPid;
        private static long verifiedStart;
        [DllImport("iphlpapi.dll")] private static extern uint ConvertInterfaceIndexToLuid(uint index, out ulong luid);
        internal static string Status { get { lock (gate) return status; } }
        // The owner's option. When off, this app applies no Claude filters and
        // no Claude process may block a VPN action.
        internal static bool Watching { get { lock (gate) return watching; } }
        // Applies the current setting. Turning the timer off never removes WFP
        // filters that are already installed; it only stops adding new ones.
        internal static void Start(Settings value)
        {
            bool enabled = value == null || value.ClaudeWatch;
            lock (gate)
            {
                watching = enabled;
                if (!enabled) { StopTimer(); status = WatchOffStatus; return; }
            }
            if (!Program.Admin) { lock (gate) status = "Для защиты Claude нужны права администратора"; return; }
            lock (gate)
            {
                settings = value.Copy();
                verifiedPid = 0; verifiedStart = 0;
                if (timer == null) timer = new Timer(Tick, null, 0, 1500);
            }
        }
        internal static void Stop()
        {
            lock (gate)
            {
                watching = false; suspended = false;
                StopTimer();
                status = WatchOffStatus;
            }
        }
        private static void StopTimer()
        {
            if (timer == null) return;
            try { timer.Dispose(); } catch { }
            timer = null;
        }
        internal static void BlockForVk()
        {
            lock (gate)
            {
                // The owner opted out: do not install Claude filters for VK.
                if (!watching) { suspended = true; status = WatchOffStatus; return; }
                suspended = true;
                NetworkGuard.ClaudeBlockNow();
                string[] paths = FindImages();
                NetworkGuard.ClaudeRestrict(paths, 0);
                status = "Claude: сеть запрещена вне обычного VPN";
            }
        }
        internal static void ResumeOrdinaryCheck() { lock (gate) { suspended = false; if (!watching) status = WatchOffStatus; } }
        private static void Tick(object unused)
        {
            if (Interlocked.Exchange(ref running, 1) != 0) return;
            try
            {
                lock (gate)
                {
                    if (!watching) { status = WatchOffStatus; return; }
                    var paths = FindImages();
                    ulong luid = suspended || VkRuntime.Engaged ? 0 : OrdinaryLuid(settings);
                    NetworkGuard.ClaudeRestrict(paths, luid);
                    status = paths.Length == 0 ? "Claude.exe не найден: защита не подтверждена" : luid == 0 ? "Claude: сеть запрещена вне обычного VPN" : "Claude: сеть только через обычный VPN";
                }
            }
            catch
            {
                try { NetworkGuard.ClaudeBlockNow(); } catch { }
                lock (gate) status = "Защита Claude не подтверждена — не запускайте его";
            }
            finally { Interlocked.Exchange(ref running, 0); }
        }
        private static string[] FindImages()
        {
            var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            AddImage(paths, Path.Combine(home, ".local", "bin", "claude.exe"));
            string local = Path.Combine(home, "AppData", "Local", "AnthropicClaude");
            if (Directory.Exists(local)) foreach (string folder in Directory.GetDirectories(local, "app-*", SearchOption.TopDirectoryOnly)) AddImage(paths, Path.Combine(folder, "claude.exe"));
            foreach (var process in Process.GetProcessesByName("claude")) using (process)
            {
                string path;
                if (process.HasExited) continue;
                if (!Probe.Image(process.Id, out path)) throw new InvalidOperationException();
                AddImage(paths, path);
            }
            if (paths.Count > 32) throw new InvalidOperationException();
            var result = new string[paths.Count]; paths.CopyTo(result); return result;
        }
        private static void AddImage(SortedSet<string> paths, string path)
        { if (File.Exists(path)) { FilePathSafety.RequireRegular(path); paths.Add(PathRules.Normalize(path)); } }
        internal static ulong OrdinaryLuid(Settings value)
        {
            var snapshot = Probe.Read(value.Engine);
            if (snapshot.State != Tunnel.On || snapshot.Pid == 0) return 0;
            using (var process = new ManagementObject("Win32_Process.Handle='" + snapshot.Pid + "'"))
            { process.Get(); if (!Helper.MatchesConfig(process["CommandLine"] as string, value.StandardConfig)) return 0; }
            if (verifiedPid != snapshot.Pid || verifiedStart != snapshot.StartTicks)
            {
                if (!Helper.TrustedEngine(value.Engine)) return 0;
                using (var file = File.OpenRead(value.StandardConfig)) using (var sha = SHA256.Create())
                    if (BitConverter.ToString(sha.ComputeHash(file)).Replace("-", "") != "0819916F64F4B1537C9974E788FF34BB9F46C2ED10C7FCED7D093A8C10BF3378") return 0;
                verifiedPid = snapshot.Pid; verifiedStart = snapshot.StartTicks;
            }
            var adapter = Probe.ActiveTun();
            if (adapter == null || adapter.Name == VkFullProfile.TunName) return 0;
            int index = adapter.GetIPProperties().GetIPv4Properties().Index;
            // The pinned ordinary profile excludes LAN ranges and therefore has
            // many public prefixes, not /0 or two /1 routes. The permit itself
            // is scoped to this LUID: traffic using ANY other route stays blocked.
            using (var process = Process.GetProcessById(snapshot.Pid))
                if (process.HasExited || process.StartTime.ToUniversalTime().Ticks != snapshot.StartTicks) return 0;
            ulong luid; return ConvertInterfaceIndexToLuid((uint)index, out luid) == 0 ? luid : 0;
        }
    }
}
