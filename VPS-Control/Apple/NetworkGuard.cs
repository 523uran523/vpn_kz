using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace KzVpn
{
    internal sealed class NetworkGuardException : Exception
    {
        internal readonly string Code;
        internal readonly uint NativeCode;
        internal NetworkGuardException(string code, uint nativeCode) : base("Network guard: " + code + " (0x" + nativeCode.ToString("X8") + ")")
        { Code = code; NativeCode = nativeCode; }
    }

    // Native x64 WFP primitive. No calls are made at type initialization.
    // Persistent, non-dynamic filters survive this controller's exit/crash.
    // This is NOT a tested reboot/BFE-restart or established-flow leak guarantee.
    // Caller must keep the verified image/config handles locked for the whole
    // connection, validate TUN ownership before AllowTunnel, and NEVER Remove on
    // errors/crash. Remove is for an explicit user disconnect after child cleanup.
    // References: Microsoft fwpmu.h/fwpmtypes.h/fwptypes.h and Filter Arbitration.
    internal static partial class NetworkGuard
    {
        private static readonly Guid ProviderKey = new Guid("f56f1ea7-c86a-4347-a5a0-c596e6c72b80");
        private static readonly Guid SubKey = new Guid("f56f1ea7-c86a-4347-a5a0-c596e6c72b81");
        private static readonly Guid Layer4 = new Guid("c38d57d1-05a7-4c33-904f-7fbceee60e82");
        private static readonly Guid Layer6 = new Guid("4a72393b-319f-44bc-84c3-ba54dcb3b6b4");
        private static readonly Guid AppId = new Guid("d78e1e87-8644-4ea5-9437-d809ecefc971");
        private static readonly Guid Flags = new Guid("632ce23b-5167-435c-86d7-e903684aa80c");
        private static readonly Guid LocalInterface = new Guid("4cd62a49-59c3-4969-b7f3-bda5d32890a4");
        private static readonly Guid NextHopInterface = new Guid("93ae8f5b-7f6f-4719-98c8-14e97429ef04");
        private static readonly Guid Protocol = new Guid("3971ef2b-623e-4f9a-8cb1-6e79b806b9a7");
        private static readonly Guid LocalPort = new Guid("0c1ba1af-5765-453f-af22-a8f791ac775b");
        private static readonly Guid RemotePort = new Guid("c35a604d-d22b-4e1a-91b4-68f674ee674b");
        private static readonly Guid RemoteAddress = new Guid("b235ae9a-1d64-49b8-a44c-5ff3d9095045");
        private const string OwnerMark = "KZVPN/network-guard/v1";
        private const string EngineHash = "B838DE45BD0B2E6DDBED1977E4745622F7DFFAB3B293807FF4C6B1B640FED909";
        private const string HelperHash = "49A483F7B816E9587C63A9AB72FDDEB56BA3125878DE82E39A314D7370F8C8FE";
        private const uint Persistent = 1, Disabled = 0x20, Indexed = 0x40, Permit = 0x1002, Block = 0x1001;
        private const uint FilterMissing = 0x80320003, ProviderMissing = 0x80320005, SubMissing = 0x80320007;
        private const ushort SubWeight = 0xFFF0;
        // 1/2 block; 3/4 pinned engine; 5/6 loopback; 7 DHCPv4; 8/9 one TUN.
        private static Guid Key(int role) { return new Guid("6b64d385-e90c-4a0a-a414-" + role.ToString("D12")); }
        private static bool V6(int role) { return role == 2 || role == 4 || role == 6 || role == 9; }
        private static ulong Weight(int role) { return role <= 2 ? 1UL : role <= 4 ? 500UL : role <= 6 ? 600UL : role == 7 ? 400UL : 300UL; }
        private static void Fail(string code) { throw new NetworkGuardException(code, 0); }
        private static void Check(uint result, string code) { if (result != 0) throw new NetworkGuardException(code, result); }
        private static void Admin()
        {
            CheckLayout();
            if (!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)) Fail("administrator-required");
        }

        internal static bool Exists()
        {
            CheckLayout();
            using (var session = new Session())
            {
                session.Begin(true);
                bool exists = Inspect(session.Handle, true);
                session.Commit();
                return exists;
            }
        }

        internal static void Install(string trustedEngine, string trustedHelper)
        {
            Admin();
            // Helper is checked but is deliberately NOT exempted on physical NICs.
            // Its outbound traffic must follow the caller's reviewed engine route.
            using (var engine = LockedImage(trustedEngine, EngineHash))
            using (var helper = LockedImage(trustedHelper, HelperHash))
            using (var memory = new Memory())
            using (var session = new Session())
            {
                IntPtr engineId = memory.ApplicationId(trustedEngine);
                IntPtr dhcpId = memory.ApplicationId(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "svchost.exe"));
                session.Begin(false);
                bool exists = Inspect(session.Handle, false);
                if (!exists) AddContainers(session.Handle, memory);
                else DeleteKnownFilters(session.Handle);
                for (int role = 1; role <= 7; role++)
                    AddFilter(session.Handle, role, Conditions(role, engineId, dhcpId, 0, memory), memory);
                // Installation/replacement is atomic, including removal of a stale TUN
                // exemption. A failed replacement rolls back to the prior full policy.
                if (!Inspect(session.Handle, true)) Fail("install-verification");
                session.Commit();
            }
        }

        internal static void AllowTunnel(ulong interfaceLuid)
        {
            Admin();
            if (interfaceLuid == 0) Fail("invalid-tunnel");
            var alias = new StringBuilder(257);
            Check(ConvertInterfaceLuidToAlias(ref interfaceLuid, alias, (UIntPtr)257), "tunnel-lookup");
            // Interface naming/owner-process proof belongs to the controller. Reject
            // a vanished/empty alias here; an arbitrary physical LUID is never inferred.
            if (String.IsNullOrWhiteSpace(alias.ToString())) Fail("invalid-tunnel");
            using (var memory = new Memory())
            using (var session = new Session())
            {
                session.Begin(false);
                if (!Inspect(session.Handle, true)) Fail("guard-not-installed");
                for (int role = 8; role <= 9; role++)
                {
                    Guid key = Key(role); uint deleted = FwpmFilterDeleteByKey0(session.Handle, ref key);
                    if (deleted != 0 && deleted != FilterMissing) Check(deleted, "replace-tunnel");
                    AddFilter(session.Handle, role, Conditions(role, IntPtr.Zero, IntPtr.Zero, interfaceLuid, memory), memory);
                }
                if (!Inspect(session.Handle, true)) Fail("tunnel-verification");
                session.Commit();
            }
        }

        internal static void Remove()
        {
            Admin();
            using (var session = new Session())
            {
                session.Begin(false);
                if (Inspect(session.Handle, false))
                {
                    DeleteKnownFilters(session.Handle);
                    Guid sub = SubKey, provider = ProviderKey;
                    Check(FwpmSubLayerDeleteByKey0(session.Handle, ref sub), "delete-sublayer");
                    Check(FwpmProviderDeleteByKey0(session.Handle, ref provider), "delete-provider");
                }
                session.Commit();
            }
        }

        private static FileStream LockedImage(string path, string expected)
        {
            try
            {
                if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path) || path.StartsWith("\\\\") ||
                    path.IndexOfAny(new[] { '"', '\r', '\n', '\0' }) >= 0 || path.IndexOf(':', 2) >= 0) Fail("image-path");
                FilePathSafety.RequireRegular(path);
                var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                try
                {
                    using (var sha = SHA256.Create())
                        if (BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") != expected) Fail("image-checksum");
                    return stream;
                }
                catch { stream.Dispose(); throw; }
            }
            catch (NetworkGuardException) { throw; }
            catch { throw new NetworkGuardException("image-unavailable", 0); }
        }

        private static void AddContainers(IntPtr handle, Memory memory)
        {
            var provider = new Provider { key = ProviderKey, display = memory.Display("KZ VPN guard ownership"), flags = Persistent, data = memory.Blob(OwnerMark + "/provider") };
            Check(FwpmProviderAdd0(handle, ref provider, memory.Security()), "add-provider");
            // Optional provider pointers remain NULL: there is no dedicated auto-start
            // service. Do not attach filters to a provider whose absent service could
            // disable them at BFE restart. The provider above is an ownership marker.
            var sub = new SubLayer { key = SubKey, display = memory.Display("KZ VPN fail-closed guard"), flags = Persistent, data = memory.Blob(OwnerMark + "/sublayer"), weight = SubWeight };
            Check(FwpmSubLayerAdd0(handle, ref sub, memory.Security()), "add-sublayer");
        }
        private static void AddFilter(IntPtr handle, int role, Condition[] conditions, Memory memory)
        {
            var filter = new Filter
            {
                key = Key(role), display = memory.Display("KZ VPN guard / " + role), flags = Persistent,
                data = memory.Blob(OwnerMark + "/filter/" + role), layer = V6(role) ? Layer6 : Layer4, sub = SubKey,
                weight = memory.Uint64(Weight(role)), count = (uint)conditions.Length, conditions = memory.Array(conditions),
                action = new Action { type = role <= 2 ? Block : Permit }
            };
            ulong id;
            Check(FwpmFilterAdd0(handle, ref filter, memory.Security(), out id), "add-filter-" + role);
        }
        private static Condition C(Guid key, uint type, ulong value)
        { return new Condition { key = key, value = new Value { type = type, scalar = value } }; }
        private static Condition[] Conditions(int role, IntPtr engine, IntPtr dhcp, ulong luid, Memory memory)
        {
            if (role <= 2) return new Condition[0];
            if (role <= 4) return new[] { new Condition { key = AppId, value = new Value { type = 12, pointer = engine } } };
            if (role <= 6) { Condition c = C(Flags, 3, 1); c.match = 6; return new[] { c }; }
            if (role == 7) return new[] {
                new Condition { key = AppId, value = new Value { type = 12, pointer = dhcp } },
                C(Protocol, 1, 17), C(LocalPort, 2, 68), C(RemotePort, 2, 67), C(RemoteAddress, 3, UInt32.MaxValue)
            };
            // ALE_AUTH_CONNECT supports both LUID conditions on Windows 7+.
            // The local-address interface is not necessarily the actual egress
            // interface (weak-host/routing changes), so both must be our TUN.
            // An inbound reauthorization may have an empty next-hop value: in
            // that case this narrow permit intentionally does not match.
            return new[] {
                new Condition { key = LocalInterface, value = memory.Uint64(luid) },
                new Condition { key = NextHopInterface, value = memory.Uint64(luid) }
            };
        }
        private static void DeleteKnownFilters(IntPtr handle)
        {
            // Inspect must run in this same transaction first. Never enumerate/delete
            // by display name or touch any other provider's policies.
            for (int role = 1; role <= 9; role++)
            {
                Guid key = Key(role); uint result = FwpmFilterDeleteByKey0(handle, ref key);
                if (result != 0 && result != FilterMissing) Check(result, "delete-filter-" + role);
            }
        }
        private static bool SameBlob(Blob actual, string expected)
        { return Encoding.UTF8.GetString(Bytes(actual, 4096)) == expected; }
        private static byte[] Bytes(Blob blob, int maximum)
        {
            if (blob.size > maximum || (blob.size != 0 && blob.data == IntPtr.Zero)) { Fail("invalid-native-blob"); }
            var bytes = new byte[(int)blob.size]; if (bytes.Length > 0) Marshal.Copy(blob.data, bytes, 0, bytes.Length); return bytes;
        }
        private static T Read<T>(IntPtr pointer) where T : struct
        { if (pointer == IntPtr.Zero) Fail("invalid-native-pointer"); return (T)Marshal.PtrToStructure(pointer, typeof(T)); }
        private static bool Inspect(IntPtr handle, bool requireComplete)
        {
            Guid providerKey = ProviderKey, subKey = SubKey;
            IntPtr p = IntPtr.Zero; bool providerFound, subFound; int found = 0; bool[] present = new bool[10];
            string engineSignature = null, tunnelSignature = null;
            uint result = FwpmProviderGetByKey0(handle, ref providerKey, out p);
            providerFound = result != ProviderMissing;
            if (providerFound)
            {
                Check(result, "read-provider");
                try { Provider v = Read<Provider>(p); if (v.key != ProviderKey || !SameBlob(v.data, OwnerMark + "/provider") || (v.flags & ~0x10U) != Persistent || v.service != IntPtr.Zero) Fail("foreign-provider"); }
                finally { FwpmFreeMemory0(ref p); }
            }
            result = FwpmSubLayerGetByKey0(handle, ref subKey, out p); subFound = result != SubMissing;
            if (subFound)
            {
                Check(result, "read-sublayer");
                try { SubLayer v = Read<SubLayer>(p); if (v.key != SubKey || v.provider != IntPtr.Zero || v.flags != Persistent || v.weight != SubWeight || !SameBlob(v.data, OwnerMark + "/sublayer")) Fail("foreign-sublayer"); }
                finally { FwpmFreeMemory0(ref p); }
            }
            for (int role = 1; role <= 9; role++)
            {
                Guid key = Key(role); result = FwpmFilterGetByKey0(handle, ref key, out p);
                if (result == FilterMissing) continue;
                Check(result, "read-filter-" + role);
                try
                {
                    string signature = ValidateFilter(Read<Filter>(p), role, requireComplete);
                    if (role == 3) engineSignature = signature;
                    if (role == 4 && engineSignature != null && signature != engineSignature) Fail("engine-pair-mismatch");
                    if (role == 8) tunnelSignature = signature;
                    if (role == 9 && tunnelSignature != null && signature != tunnelSignature) Fail("tunnel-pair-mismatch");
                    present[role] = true; found++;
                }
                finally { FwpmFreeMemory0(ref p); }
            }
            RejectUnknownFilters(handle);
            if (!providerFound && !subFound && found == 0) return false;
            if (!providerFound || !subFound) Fail("incomplete-ownership");
            if (requireComplete)
            {
                for (int role = 1; role <= 7; role++) if (!present[role]) Fail("incomplete-filter-set");
                if (present[8] != present[9]) Fail("incomplete-tunnel-pair");
            }
            return true;
        }
        private static string ValidateFilter(Filter v, int role, bool mustBeEnabled)
        {
            // INDEXED is documented BFE lookup metadata, not a permission change.
            // Accept it when reading; never loosen action/ownership/context checks.
            // https://learn.microsoft.com/windows/win32/api/fwpmtypes/ns-fwpmtypes-fwpm_filter0
            uint allowedFlags = Persistent | Disabled | Indexed;
            // Field-specific codes deliberately contain no native pointers, AppID,
            // providerData, paths or key material. They make round-trip failures
            // diagnosable without weakening the fail-closed validation contract.
            if (v.key != Key(role)) Fail("foreign-filter-key-" + role);
            if (v.sub != SubKey) Fail("foreign-filter-sublayer-" + role);
            if (v.layer != (V6(role) ? Layer6 : Layer4)) Fail("foreign-filter-layer-" + role);
            if (v.provider != IntPtr.Zero) Fail("foreign-filter-provider-" + role);
            if ((v.flags & ~allowedFlags) != 0) Fail("foreign-filter-flags-" + role);
            if ((v.flags & Persistent) == 0) Fail("foreign-filter-persistence-" + role);
            if (!SameBlob(v.data, OwnerMark + "/filter/" + role)) Fail("foreign-filter-owner-" + role);
            if (v.action.type != (role <= 2 ? Block : Permit)) Fail("foreign-filter-action-" + role);
            if (v.action.key != Guid.Empty) Fail("foreign-filter-action-key-" + role);
            if (v.context != Guid.Empty) Fail("foreign-filter-context-" + role);
            if (v.reserved != IntPtr.Zero) Fail("foreign-filter-reserved-" + role);
            if (v.weight.type != 4) Fail("foreign-filter-weight-type-" + role);
            if (v.weight.pointer == IntPtr.Zero) Fail("foreign-filter-weight-pointer-" + role);
            if (unchecked((ulong)Marshal.ReadInt64(v.weight.pointer)) != Weight(role)) Fail("foreign-filter-weight-value-" + role);
            if (mustBeEnabled && (v.flags & Disabled) != 0) Fail("disabled-filter-" + role);
            int expectedCount = role <= 2 ? 0 : role == 7 ? 5 : role >= 8 ? 2 : 1;
            if (v.count != expectedCount || (v.count > 0 && v.conditions == IntPtr.Zero)) Fail("foreign-conditions-" + role);
            var c = new Condition[expectedCount];
            for (int i = 0; i < c.Length; i++) c[i] = Read<Condition>(IntPtr.Add(v.conditions, i * Marshal.SizeOf(typeof(Condition))));
            if (role <= 2) return "";
            if (role <= 4 || role == 7)
            {
                if (c[0].key != AppId || c[0].match != 0 || c[0].value.type != 12) Fail("foreign-app-condition");
                byte[] app = Bytes(Read<Blob>(c[0].value.pointer), 65536);
                if (app.Length < 4 || (app.Length & 1) != 0 || app[app.Length - 1] != 0 || app[app.Length - 2] != 0) Fail("invalid-app-id");
                // Engine filters are validated as a pair in Install through the pinned
                // image; recovery only checks their exact narrow AppID shape.
                if (role == 7)
                {
                    using (var memory = new Memory())
                    {
                        byte[] expected = Bytes(Read<Blob>(memory.ApplicationId(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "svchost.exe"))), 65536);
                        if (!Equal(app, expected)) Fail("foreign-dhcp-app");
                    }
                    Scalar(c[1], Protocol, 1, 17); Scalar(c[2], LocalPort, 2, 68); Scalar(c[3], RemotePort, 2, 67); Scalar(c[4], RemoteAddress, 3, UInt32.MaxValue);
                }
                return Convert.ToBase64String(app);
            }
            else if (role <= 6)
            { if (c[0].key != Flags || c[0].match != 6 || c[0].value.type != 3 || (c[0].value.scalar & UInt32.MaxValue) != 1) Fail("foreign-loopback-condition"); }
            else
            {
                if (c[0].key != LocalInterface || c[0].match != 0 || c[0].value.type != 4 || c[0].value.pointer == IntPtr.Zero || Marshal.ReadInt64(c[0].value.pointer) == 0) Fail("foreign-tunnel-condition");
                if (c[1].key != NextHopInterface || c[1].match != 0 || c[1].value.type != 4 || c[1].value.pointer == IntPtr.Zero ||
                    Marshal.ReadInt64(c[1].value.pointer) != Marshal.ReadInt64(c[0].value.pointer)) Fail("foreign-next-hop-condition");
            }
            return role >= 8 ? Marshal.ReadInt64(c[0].value.pointer).ToString("X16") : "";
        }
        private static bool Equal(byte[] a, byte[] b)
        { if (a.Length != b.Length) return false; for (int i = 0; i < a.Length; i++) if (a[i] != b[i]) return false; return true; }
        private static void Scalar(Condition c, Guid key, uint type, ulong value)
        { ulong mask = type == 1 ? Byte.MaxValue : type == 2 ? UInt16.MaxValue : UInt32.MaxValue; if (c.key != key || c.match != 0 || c.value.type != type || (c.value.scalar & mask) != value) Fail("foreign-scalar-condition"); }
        private static void RejectUnknownFilters(IntPtr handle)
        {
            IntPtr enumerator; Check(FwpmFilterCreateEnumHandle0(handle, IntPtr.Zero, out enumerator), "enumerate-start");
            try
            {
                for (int page = 0; ; page++)
                {
                    if (page > 4096) Fail("enumeration-limit");
                    IntPtr entries = IntPtr.Zero; uint count;
                    Check(FwpmFilterEnum0(handle, enumerator, 64, out entries, out count), "enumerate");
                    try
                    {
                        if (count > 64 || (count != 0 && entries == IntPtr.Zero)) Fail("invalid-enumeration");
                        for (int i = 0; i < count; i++)
                        {
                            Filter filter = Read<Filter>(Marshal.ReadIntPtr(entries, i * IntPtr.Size));
                            if (filter.sub != SubKey) continue;
                            bool known = false; for (int role = 1; role <= 9; role++) if (filter.key == Key(role)) known = true;
                            if (!known) Fail("unknown-owned-sublayer-filter");
                        }
                    }
                    finally { if (entries != IntPtr.Zero) FwpmFreeMemory0(ref entries); }
                    if (count < 64) break;
                }
            }
            finally { Check(FwpmFilterDestroyEnumHandle0(handle, enumerator), "enumerate-end"); }
        }

        // Pure managed/native-layout check: does not open WFP, send traffic, or mutate.
        internal static void CheckLayout()
        {
            if (IntPtr.Size != 8 || Marshal.SizeOf(typeof(Value)) != 16 || Marshal.SizeOf(typeof(Blob)) != 16 ||
                Marshal.SizeOf(typeof(Condition)) != 40 || Marshal.SizeOf(typeof(Action)) != 20 ||
                Marshal.SizeOf(typeof(Filter)) != 200 || Marshal.SizeOf(typeof(Provider)) != 64 || Marshal.SizeOf(typeof(SubLayer)) != 72 ||
                Marshal.OffsetOf(typeof(Filter), "conditions").ToInt32() != 120 || Marshal.OffsetOf(typeof(Filter), "context").ToInt32() != 152 ||
                Marshal.OffsetOf(typeof(Filter), "id").ToInt32() != 176 || Marshal.OffsetOf(typeof(Condition), "value").ToInt32() != 24) Fail("native-layout");
        }
        internal static int CheckOfflinePolicy()
        {
            // Synthetic structures only: never instantiate Session, resolve a real
            // AppID, inspect adapters, or invoke any WFP function from this check.
            CheckLayout(); int checkedCases = 1;
            using (var memory = new Memory())
            {
                IntPtr fakeApp = memory.BlobPointer(Encoding.Unicode.GetBytes("\\device\\offline-synthetic\\sing-box.exe\0"));
                for (int role = 1; role <= 9; role++)
                {
                    Condition[] conditions = Conditions(role, fakeApp, fakeApp, 0x350000000123UL, memory);
                    if (role == 7)
                    {
                        if (conditions.Length != 5 || conditions[0].key != AppId || conditions[0].value.pointer != fakeApp) Fail("offline-dhcp-shape");
                        Scalar(conditions[1], Protocol, 1, 17); Scalar(conditions[2], LocalPort, 2, 68);
                        Scalar(conditions[3], RemotePort, 2, 67); Scalar(conditions[4], RemoteAddress, 3, UInt32.MaxValue);
                        checkedCases++; continue;
                    }
                    Filter filter = new Filter { key = Key(role), flags = Persistent,
                        data = memory.Blob(OwnerMark + "/filter/" + role), layer = V6(role) ? Layer6 : Layer4,
                        sub = SubKey, weight = memory.Uint64(Weight(role)), count = (uint)conditions.Length,
                        conditions = memory.Array(conditions), action = new Action { type = role <= 2 ? Block : Permit } };
                    ValidateFilter(filter, role, true); checkedCases++;
                    Filter baseline = filter;
                    filter.flags = Persistent | Indexed;
                    ValidateFilter(filter, role, true); checkedCases++;
                    filter.flags = Persistent | Indexed | Disabled;
                    OfflineRejected(filter, role, "disabled-filter-" + role, ref checkedCases);
                    foreach (uint forbidden in new uint[] { 0x2, 0x4, 0x8, 0x10, 0x80, 0x80000000 })
                    {
                        filter.flags = Persistent | Indexed | forbidden;
                        OfflineRejected(filter, role, "foreign-filter-flags-" + role, ref checkedCases);
                    }
                    filter.flags = Indexed;
                    OfflineRejected(filter, role, "foreign-filter-persistence-" + role, ref checkedCases);
                    filter = baseline;
                    filter.flags |= Disabled;
                    try { ValidateFilter(filter, role, true); Fail("offline-disabled-accepted"); }
                    catch (NetworkGuardException e) { if (e.Code != "disabled-filter-" + role) throw; }
                    checkedCases++;
                    filter.flags = Persistent; filter.action.type = role <= 2 ? Permit : Block;
                    try { ValidateFilter(filter, role, true); Fail("offline-wrong-action-accepted"); }
                    catch (NetworkGuardException e) { if (e.Code != "foreign-filter-action-" + role) throw; }
                    checkedCases++;
                    if (role == 3)
                    {
                        // Adding INDEXED must not legitimize any other altered
                        // field. Every structural error retains a distinct code.
                        baseline.flags = Persistent | Indexed;
                        Filter changed = baseline; changed.key = Guid.Empty;
                        OfflineRejected(changed, role, "foreign-filter-key-3", ref checkedCases);
                        changed = baseline; changed.sub = Guid.Empty;
                        OfflineRejected(changed, role, "foreign-filter-sublayer-3", ref checkedCases);
                        changed = baseline; changed.layer = Layer6;
                        OfflineRejected(changed, role, "foreign-filter-layer-3", ref checkedCases);
                        changed = baseline; changed.provider = new IntPtr(1);
                        OfflineRejected(changed, role, "foreign-filter-provider-3", ref checkedCases);
                        changed = baseline; changed.data = memory.Blob("synthetic-wrong-owner");
                        OfflineRejected(changed, role, "foreign-filter-owner-3", ref checkedCases);
                        changed = baseline; changed.action.type = Block;
                        OfflineRejected(changed, role, "foreign-filter-action-3", ref checkedCases);
                        changed = baseline; changed.action.key = Key(1);
                        OfflineRejected(changed, role, "foreign-filter-action-key-3", ref checkedCases);
                        changed = baseline; changed.context = Key(1);
                        OfflineRejected(changed, role, "foreign-filter-context-3", ref checkedCases);
                        changed = baseline; changed.reserved = new IntPtr(1);
                        OfflineRejected(changed, role, "foreign-filter-reserved-3", ref checkedCases);
                        changed = baseline; changed.weight.type = 0;
                        OfflineRejected(changed, role, "foreign-filter-weight-type-3", ref checkedCases);
                        changed = baseline; changed.weight.pointer = IntPtr.Zero;
                        OfflineRejected(changed, role, "foreign-filter-weight-pointer-3", ref checkedCases);
                        changed = baseline; changed.weight = memory.Uint64(Weight(role) + 1);
                        OfflineRejected(changed, role, "foreign-filter-weight-value-3", ref checkedCases);
                        changed = baseline; changed.count = 0;
                        OfflineRejected(changed, role, "foreign-conditions-3", ref checkedCases);
                    }
                    if (role >= 8)
                    {
                        filter.action.type = Permit;
                        // Both LUIDs are necessary, and they must agree. A missing,
                        // wildcard or physical next-hop must never become a permit.
                        Condition savedNext = conditions[1];
                        conditions[1].value = memory.Uint64(0x350000000124UL);
                        filter.conditions = memory.Array(conditions);
                        try { ValidateFilter(filter, role, true); Fail("offline-next-hop-mismatch-accepted"); }
                        catch (NetworkGuardException e) { if (e.Code != "foreign-next-hop-condition") throw; }
                        checkedCases++;
                        conditions[1].value = new Value { type = 0, pointer = IntPtr.Zero };
                        filter.conditions = memory.Array(conditions);
                        try { ValidateFilter(filter, role, true); Fail("offline-next-hop-empty-accepted"); }
                        catch (NetworkGuardException e) { if (e.Code != "foreign-next-hop-condition") throw; }
                        checkedCases++;
                        conditions[1] = savedNext; filter.conditions = memory.Array(conditions); filter.count = 1;
                        try { ValidateFilter(filter, role, true); Fail("offline-next-hop-missing-accepted"); }
                        catch (NetworkGuardException e) { if (e.Code != "foreign-conditions-" + role) throw; }
                        checkedCases++;
                    }
                }
            }
            return checkedCases;
        }
        private static void OfflineRejected(Filter value, int role, string expected, ref int count)
        {
            try { ValidateFilter(value, role, true); }
            catch (NetworkGuardException e) { if (e.Code != expected) throw; count++; return; }
            Fail("offline-expected-" + expected);
        }
        private sealed class Session : IDisposable
        {
            internal IntPtr Handle; private bool transaction;
            internal Session() { Check(FwpmEngineOpen0(null, 10, IntPtr.Zero, IntPtr.Zero, out Handle), "engine-open"); }
            internal void Begin(bool readOnly) { Check(FwpmTransactionBegin0(Handle, readOnly ? 1U : 0U), "transaction-begin"); transaction = true; }
            internal void Commit() { Check(FwpmTransactionCommit0(Handle), "transaction-commit"); transaction = false; }
            public void Dispose()
            {
                if (Handle == IntPtr.Zero) return;
                // Aborting an unsuccessful transaction restores the OLD policy; never
                // remove previously committed filters in an exception/finalizer path.
                if (transaction) FwpmTransactionAbort0(Handle);
                FwpmEngineClose0(Handle); Handle = IntPtr.Zero;
            }
        }
        private sealed class Memory : IDisposable
        {
            private readonly List<IntPtr> allocated = new List<IntPtr>(), wfp = new List<IntPtr>(), local = new List<IntPtr>();
            private IntPtr Alloc(int size) { IntPtr p = Marshal.AllocHGlobal(size); allocated.Add(p); return p; }
            private IntPtr Text(string s) { IntPtr p = Marshal.StringToHGlobalUni(s); allocated.Add(p); return p; }
            internal Display Display(string name) { return new Display { name = Text(name), description = Text(OwnerMark) }; }
            internal Blob Blob(string text)
            { byte[] bytes = Encoding.UTF8.GetBytes(text); IntPtr p = Alloc(bytes.Length); Marshal.Copy(bytes, 0, p, bytes.Length); return new Blob { size = (uint)bytes.Length, data = p }; }
            internal IntPtr BlobPointer(byte[] bytes)
            {
                IntPtr data = Alloc(bytes.Length), pointer = Alloc(Marshal.SizeOf(typeof(Blob)));
                Marshal.Copy(bytes, 0, data, bytes.Length);
                Marshal.StructureToPtr(new Blob { size = (uint)bytes.Length, data = data }, pointer, false);
                return pointer;
            }
            internal Value Uint64(ulong value) { IntPtr p = Alloc(8); Marshal.WriteInt64(p, unchecked((long)value)); return new Value { type = 4, pointer = p }; }
            internal IntPtr Array(Condition[] values)
            {
                if (values.Length == 0) return IntPtr.Zero;
                int size = Marshal.SizeOf(typeof(Condition)); IntPtr p = Alloc(size * values.Length);
                for (int i = 0; i < values.Length; i++) Marshal.StructureToPtr(values[i], IntPtr.Add(p, size * i), false);
                return p;
            }
            internal IntPtr ApplicationId(string path)
            { IntPtr p; Check(FwpmGetAppIdFromFileName0(path, out p), "application-id"); wfp.Add(p); return p; }
            internal IntPtr Security()
            {
                IntPtr p; uint size;
                if (!ConvertStringSecurityDescriptorToSecurityDescriptorW("D:P(A;;GA;;;SY)(A;;GA;;;BA)(A;;GR;;;IU)", 1, out p, out size))
                    throw new NetworkGuardException("object-security", (uint)Marshal.GetLastWin32Error());
                local.Add(p); return p;
            }
            public void Dispose()
            {
                foreach (IntPtr original in wfp) { IntPtr p = original; FwpmFreeMemory0(ref p); }
                foreach (IntPtr p in allocated) Marshal.FreeHGlobal(p);
                foreach (IntPtr p in local) LocalFree(p);
            }
        }
        [StructLayout(LayoutKind.Sequential)] private struct Blob { internal uint size; internal IntPtr data; }
        [StructLayout(LayoutKind.Sequential)] private struct Display { internal IntPtr name, description; }
        [StructLayout(LayoutKind.Explicit, Size = 16)] private struct Value
        { [FieldOffset(0)] internal uint type; [FieldOffset(8)] internal ulong scalar; [FieldOffset(8)] internal IntPtr pointer; }
        [StructLayout(LayoutKind.Sequential)] private struct Condition { internal Guid key; internal uint match; internal Value value; }
        [StructLayout(LayoutKind.Sequential)] private struct Action { internal uint type; internal Guid key; }
        [StructLayout(LayoutKind.Sequential)] private struct Provider { internal Guid key; internal Display display; internal uint flags; internal Blob data; internal IntPtr service; }
        [StructLayout(LayoutKind.Sequential)] private struct SubLayer { internal Guid key; internal Display display; internal uint flags; internal IntPtr provider; internal Blob data; internal ushort weight; }
        [StructLayout(LayoutKind.Explicit, Size = 200)] private struct Filter
        {
            [FieldOffset(0)] internal Guid key;
            [FieldOffset(16)] internal Display display;
            [FieldOffset(32)] internal uint flags;
            [FieldOffset(40)] internal IntPtr provider;
            [FieldOffset(48)] internal Blob data;
            [FieldOffset(64)] internal Guid layer;
            [FieldOffset(80)] internal Guid sub;
            [FieldOffset(96)] internal Value weight;
            [FieldOffset(112)] internal uint count;
            [FieldOffset(120)] internal IntPtr conditions;
            [FieldOffset(128)] internal Action action;
            [FieldOffset(152)] internal Guid context;
            [FieldOffset(168)] internal IntPtr reserved;
            [FieldOffset(176)] internal ulong id;
            [FieldOffset(184)] internal Value effectiveWeight;
        }
        [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmEngineOpen0(string server, uint authn, IntPtr identity, IntPtr session, out IntPtr engine);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmEngineClose0(IntPtr engine);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionBegin0(IntPtr engine, uint flags);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionCommit0(IntPtr engine);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmTransactionAbort0(IntPtr engine);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmProviderAdd0(IntPtr engine, ref Provider provider, IntPtr security);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmProviderGetByKey0(IntPtr engine, ref Guid key, out IntPtr provider);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmProviderDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerAdd0(IntPtr engine, ref SubLayer subLayer, IntPtr security);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerGetByKey0(IntPtr engine, ref Guid key, out IntPtr subLayer);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmSubLayerDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterAdd0(IntPtr engine, ref Filter filter, IntPtr security, out ulong id);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterGetByKey0(IntPtr engine, ref Guid key, out IntPtr filter);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterDeleteByKey0(IntPtr engine, ref Guid key);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterCreateEnumHandle0(IntPtr engine, IntPtr template, out IntPtr enumeration);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterEnum0(IntPtr engine, IntPtr enumeration, uint requested, out IntPtr entries, out uint count);
        [DllImport("fwpuclnt.dll")] private static extern uint FwpmFilterDestroyEnumHandle0(IntPtr engine, IntPtr enumeration);
        [DllImport("fwpuclnt.dll", CharSet = CharSet.Unicode)] private static extern uint FwpmGetAppIdFromFileName0(string file, out IntPtr appId);
        [DllImport("fwpuclnt.dll")] private static extern void FwpmFreeMemory0(ref IntPtr memory);
        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string text, uint revision, out IntPtr descriptor, out uint size);
        [DllImport("kernel32.dll")] private static extern IntPtr LocalFree(IntPtr pointer);
        [DllImport("iphlpapi.dll", CharSet = CharSet.Unicode)] private static extern uint ConvertInterfaceLuidToAlias(ref ulong luid, StringBuilder alias, UIntPtr length);
    }
}
