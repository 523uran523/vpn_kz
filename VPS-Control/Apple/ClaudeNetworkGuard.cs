using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace KzVpn
{
    internal static partial class NetworkGuard
    {
        private static readonly Guid ClaudeSub = new Guid("725d5433-c992-4e89-8e13-420132ee0c01");
        private const string ClaudeMark = "KZVPN/claude-only/v1";
        private static IntPtr claudePermitSession;
        private static string claudePermitSignature;
        private static readonly object claudePolicyLock = new object();
        private static IntPtr ClaudeAppId(Memory memory, string path)
        {
            // FwpmGetAppIdFromFileName normalizes ASCII but can retain uppercase
            // Cyrillic directory names. ALE comparison needs normalized UTF-16.
            IntPtr native = memory.ApplicationId(path);
            string text = Encoding.Unicode.GetString(Bytes(Read<Blob>(native), 65536));
            return memory.BlobPointer(Encoding.Unicode.GetBytes(text.ToLowerInvariant()));
        }

        private static Guid ClaudeKey(string path, bool ipv6)
        {
            using (var hash = SHA256.Create())
            {
                byte[] bytes = hash.ComputeHash(Encoding.UTF8.GetBytes(ClaudeMark + "/" + path.ToLowerInvariant() + "/" + ipv6));
                byte[] key = new byte[16]; Array.Copy(bytes, key, 16); return new Guid(key);
            }
        }
        private static Condition[] ClaudeConditions(IntPtr app, ulong luid, Memory memory)
        {
            var condition = new Condition { key = AppId, value = new Value { type = 12, pointer = app } };
            return luid == 0 ? new[] { condition } : new[] { condition,
                new Condition { key = LocalInterface, value = memory.Uint64(luid) },
                new Condition { key = NextHopInterface, value = memory.Uint64(luid) } };
        }
        internal static void ClaudeRestrict(string[] paths, ulong ordinaryLuid)
        {
            lock (claudePolicyLock)
            {
                Admin();
                string signature = String.Join("\n", paths) + "/" + ordinaryLuid;
                if (signature == claudePermitSignature) return;
                ClaudeBlockNow();
                using (var session = new Session()) using (var memory = new Memory())
                {
                    session.Begin(false);
                    Guid key = ClaudeSub; IntPtr existing;
                    uint code = FwpmSubLayerGetByKey0(session.Handle, ref key, out existing);
                    if (code == SubMissing)
                    {
                        var sub = new SubLayer { key = ClaudeSub, display = memory.Display("KZ VPN: Claude only"), flags = Persistent,
                            data = memory.Blob(ClaudeMark), weight = 0xFFF1 };
                        Check(FwpmSubLayerAdd0(session.Handle, ref sub, memory.Security()), "claude-sublayer-add");
                    }
                    else
                    {
                        Check(code, "claude-sublayer-read");
                        try { var sub = Read<SubLayer>(existing); if (sub.key != ClaudeSub || sub.flags != Persistent || sub.provider != IntPtr.Zero || sub.weight != 0xFFF1 || !SameBlob(sub.data, ClaudeMark)) Fail("claude-foreign-sublayer"); }
                        finally { FwpmFreeMemory0(ref existing); }
                    }
                    foreach (string path in paths)
                    {
                        FilePathSafety.RequireRegular(path);
                        if (!System.IO.Path.GetFileName(path).Equals("claude.exe", StringComparison.OrdinalIgnoreCase)) Fail("claude-image-name");
                        IntPtr app = ClaudeAppId(memory, path);
                        foreach (bool ipv6 in new[] { false, true })
                        {
                            Guid filterKey = ClaudeKey(path, ipv6); IntPtr item;
                            uint found = FwpmFilterGetByKey0(session.Handle, ref filterKey, out item);
                            if (found == FilterMissing) AddClaudeFilter(session.Handle, filterKey, ipv6, app, 0, true, memory);
                            else
                            {
                                Check(found, "claude-filter-read");
                                try
                                {
                                    var filter = Read<Filter>(item);
                                    if (filter.key != filterKey || filter.sub != ClaudeSub || filter.layer != (ipv6 ? Layer6 : Layer4) ||
                                        filter.action.type != Block || filter.provider != IntPtr.Zero || (filter.flags & ~Indexed) != Persistent ||
                                        filter.count != 1 || !SameBlob(filter.data, ClaudeMark) || filter.weight.type != 4 || Marshal.ReadInt64(filter.weight.pointer) != 1)
                                        Fail("claude-foreign-filter");
                                    var condition = Read<Condition>(filter.conditions);
                                    if (condition.key != AppId || condition.match != 0 || condition.value.type != 12 ||
                                        Convert.ToBase64String(Bytes(Read<Blob>(condition.value.pointer), 65536)) != Convert.ToBase64String(Bytes(Read<Blob>(app), 65536))) Fail("claude-image-mismatch");
                                }
                                finally { FwpmFreeMemory0(ref item); }
                            }
                        }
                    }
                    session.Commit();
                }
                if (ordinaryLuid != 0 && paths.Length > 0)
                {
                    var definition = new ClaudeSession { flags = 1 };
                    IntPtr pointer = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(ClaudeSession)));
                    try
                    {
                        Marshal.StructureToPtr(definition, pointer, false);
                        Check(FwpmEngineOpen0(null, 10, IntPtr.Zero, pointer, out claudePermitSession), "claude-permit-session");
                    }
                    finally { Marshal.FreeHGlobal(pointer); }
                    try
                    {
                        Check(FwpmTransactionBegin0(claudePermitSession, 0), "claude-permit-begin");
                        using (var memory = new Memory()) foreach (string path in paths)
                        {
                            IntPtr app = ClaudeAppId(memory, path);
                            foreach (bool ipv6 in new[] { false, true }) AddClaudeFilter(claudePermitSession, Guid.NewGuid(), ipv6, app, ordinaryLuid, false, memory);
                        }
                        Check(FwpmTransactionCommit0(claudePermitSession), "claude-permit-commit");
                    }
                    catch { ClaudeBlockNow(); throw; }
                }
                claudePermitSignature = signature;
            }
        }
        private static void AddClaudeFilter(IntPtr session, Guid key, bool ipv6, IntPtr app, ulong luid, bool persistent, Memory memory)
        {
            var conditions = ClaudeConditions(app, luid, memory);
            var filter = new Filter { key = key, display = memory.Display("KZ VPN: Claude " + (persistent ? "block" : "ordinary VPN only")),
                flags = persistent ? Persistent : 0, data = memory.Blob(ClaudeMark), layer = ipv6 ? Layer6 : Layer4,
                sub = ClaudeSub, weight = memory.Uint64(persistent ? 1UL : 500UL), count = (uint)conditions.Length,
                conditions = memory.Array(conditions), action = new Action { type = persistent ? Block : Permit } };
            ulong id; Check(FwpmFilterAdd0(session, ref filter, memory.Security(), out id), "claude-filter-add");
        }
        internal static void ClaudeBlockNow()
        {
            lock (claudePolicyLock)
            {
                if (claudePermitSession != IntPtr.Zero)
                {
                    Check(FwpmEngineClose0(claudePermitSession), "claude-permit-close");
                    claudePermitSession = IntPtr.Zero;
                }
                claudePermitSignature = null;
            }
        }
        [StructLayout(LayoutKind.Sequential)] private struct ClaudeSession
        { internal Guid key; internal Display display; internal uint flags, timeout, pid; internal IntPtr sid, username; internal int kernel; }
        internal static int ClaudePolicyOffline()
        {
            CheckLayout(); if (Marshal.SizeOf(typeof(ClaudeSession)) != 72) Fail("claude-session-layout");
            using (var memory = new Memory())
            {
                IntPtr app = memory.BlobPointer(Encoding.Unicode.GetBytes("\\device\\fake\\claude.exe\0"));
                foreach (ulong luid in new[] { 0UL, 123UL })
                {
                    var conditions = ClaudeConditions(app, luid, memory);
                    if (conditions.Length != (luid == 0 ? 1 : 3) || conditions[0].key != AppId || conditions[0].value.pointer != app) Fail("claude-scope");
                    if (luid != 0 && (conditions[1].key != LocalInterface || conditions[2].key != NextHopInterface)) Fail("claude-tunnel-scope");
                }
                if (ClaudeKey("C:\\a\\claude.exe", false) != ClaudeKey("c:\\A\\CLAUDE.EXE", false) ||
                    ClaudeKey("C:\\a\\claude.exe", false) == ClaudeKey("C:\\a\\claude.exe", true)) Fail("claude-key");
            }
            return 4;
        }
    }
}
