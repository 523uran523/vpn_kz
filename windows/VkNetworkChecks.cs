using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Management;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;

namespace KzVpn
{
    // Read-only preflight. No route, DNS, firewall, process or adapter is changed.
    internal static class VkNetworkChecks
    {
        private const int AfInet = 2, TcpOwnerPidListener = 3, InsufficientBuffer = 122;
        private const uint TcpListen = 2, StillActive = 259;
        private const int MaxTcpTableBytes = 4 * 1024 * 1024;
        private static readonly Prefix[] Reserved = {
            Prefix.Parse("172.30.77.0/30"), Prefix.Parse("fdda:77:77::/126")
        };

        /// <summary>Require the exact loopback health listener to belong to the retained engine process.</summary>
        internal static void AssertOwnedHealthListener(Process engine)
        {
            if (engine == null) throw new InvalidOperationException("Не найден процесс VPN для проверки порта.");
            // Retain the process handle throughout enumeration. A PID alone is not identity.
            IntPtr handle = engine.Handle;
            int pid = engine.Id;
            long before = CreationTime(handle, pid);
            if (engine.HasExited || before != engine.StartTime.ToUniversalTime().ToFileTimeUtc())
                throw new InvalidOperationException("Процесс VPN изменился до проверки порта.");
            int matches = CountOwnedListeners(pid);
            if (matches != 1 || engine.HasExited || CreationTime(handle, pid) != before)
                throw new InvalidOperationException("Тестовый порт не принадлежит текущему процессу VPN. Запрос не отправлен.");
        }

        /// <summary>Reject pre-existing TUN names or overlapping assigned/routed prefixes before any mutation.</summary>
        internal static void AssertNoSubnetCollision()
        {
            var ipv6Indices = new HashSet<int>();
            var pendingV6 = new HashSet<string>(StringComparer.Ordinal);
            foreach (var adapter in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (String.Equals(adapter.Name, VkFullProfile.TunName, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Интерфейс VK уже существует. Он не будет изменён или захвачен.");
                if (adapter.OperationalStatus != OperationalStatus.Up) continue;
                IPInterfaceProperties properties = adapter.GetIPProperties();
                foreach (var address in properties.UnicastAddresses)
                {
                    if (address.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        if (address.Address.Equals(IPAddress.Any)) continue;
                        CheckReserved(new Prefix(address.Address.GetAddressBytes(), MaskLength(address.IPv4Mask.GetAddressBytes())));
                    }
                    else if (address.Address.AddressFamily == AddressFamily.InterNetworkV6)
                    {
                        if (address.Address.Equals(IPAddress.IPv6Any)) continue;
                        int index = properties.GetIPv6Properties().Index;
                        ipv6Indices.Add(index);
                        // A separate address-prefix table works with .NET Framework 4.0,
                        // which does not guarantee UnicastIPAddressInformation.PrefixLength.
                        pendingV6.Add(AddressKey(index, address.Address));
                    }
                }
            }
            if (pendingV6.Count > 0)
            {
                using (var search = Search("SELECT IPAddress,PrefixLength,InterfaceIndex FROM MSFT_NetIPAddress WHERE AddressFamily=23"))
                    foreach (ManagementObject row in search.Get()) using (row)
                    {
                        int index = Convert.ToInt32(row["InterfaceIndex"], CultureInfo.InvariantCulture);
                        if (!ipv6Indices.Contains(index)) continue;
                        IPAddress address;
                        if (!IPAddress.TryParse(Convert.ToString(row["IPAddress"], CultureInfo.InvariantCulture), out address) || address.AddressFamily != AddressFamily.InterNetworkV6)
                            throw new InvalidOperationException("Не удалось проверить IPv6-подсети исходной сети.");
                        string key = AddressKey(index, address);
                        if (!pendingV6.Remove(key)) continue;
                        CheckReserved(new Prefix(address.GetAddressBytes(), Convert.ToInt32(row["PrefixLength"], CultureInfo.InvariantCulture)));
                    }
                if (pendingV6.Count > 0) throw new InvalidOperationException("Не все IPv6-подсети удалось проверить. Сеть не изменена.");
            }
            // Include inactive/stale routes as well: silently reusing their private
            // ranges could break them on reconnect. Default /0 and split-default /1
            // routes are Internet coverage, not a claim to a private tunnel subnet.
            using (var search = Search("SELECT DestinationPrefix FROM MSFT_NetRoute WHERE AddressFamily=2 OR AddressFamily=23"))
                foreach (ManagementObject row in search.Get()) using (row)
                {
                    Prefix prefix = Prefix.Parse(Convert.ToString(row["DestinationPrefix"], CultureInfo.InvariantCulture));
                    if (prefix.Bits <= 1) continue;
                    CheckReserved(prefix);
                }
        }

        private static ManagementObjectSearcher Search(string query)
        { return new ManagementObjectSearcher(new ManagementScope(@"\\.\root\StandardCimv2"), new ObjectQuery(query)); }

        private static string AddressKey(int index, IPAddress address)
        { return index.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToBase64String(address.GetAddressBytes()); }

        private static void CheckReserved(Prefix prefix)
        {
            foreach (Prefix reserved in Reserved)
                if (prefix.Overlaps(reserved)) throw new InvalidOperationException("Подсеть VK пересекается с существующей сетью или маршрутом. Сеть не изменена.");
        }

        private static int MaskLength(byte[] mask)
        {
            if (mask == null || mask.Length != 4) throw new InvalidOperationException("Не удалось проверить маску IPv4-сети.");
            int bits = 0; bool zero = false;
            foreach (byte octet in mask)
                for (int bit = 7; bit >= 0; --bit)
                {
                    bool one = (octet & (1 << bit)) != 0;
                    if (one && zero) throw new InvalidOperationException("Некорректная маска IPv4-сети.");
                    if (one) ++bits; else zero = true;
                }
            return bits;
        }

        private static long CreationTime(IntPtr handle, int pid)
        {
            NativeFileTime created, exited, kernel, user; uint code;
            if (GetProcessId(handle) != unchecked((uint)pid) || !GetExitCodeProcess(handle, out code) || code != StillActive ||
                !GetProcessTimes(handle, out created, out exited, out kernel, out user))
                throw new InvalidOperationException("Не удалось подтвердить текущий процесс VPN.");
            return unchecked((long)(((ulong)created.High << 32) | created.Low));
        }

        private static int CountOwnedListeners(int pid)
        {
            int size = 0;
            uint result = GetExtendedTcpTable(IntPtr.Zero, ref size, false, AfInet, TcpOwnerPidListener, 0);
            if (result != InsufficientBuffer && result != 0) throw new InvalidOperationException("Таблица TCP недоступна; проверка не отправлена.");
            for (int attempt = 0; attempt < 3; ++attempt)
            {
                if (size < 4 || size > MaxTcpTableBytes) throw new InvalidOperationException("Недопустимый размер таблицы TCP.");
                int capacity = size;
                IntPtr buffer = Marshal.AllocHGlobal(capacity);
                try
                {
                    result = GetExtendedTcpTable(buffer, ref size, false, AfInet, TcpOwnerPidListener, 0);
                    if (result == InsufficientBuffer) continue;
                    if (result != 0 || size > capacity || size < 4) throw new InvalidOperationException("Не удалось прочитать таблицу TCP.");
                    int count = Marshal.ReadInt32(buffer), stride = Marshal.SizeOf(typeof(TcpRow));
                    if (count < 0 || count > (size - 4) / stride) throw new InvalidOperationException("Некорректная таблица TCP.");
                    int matches = 0;
                    for (int i = 0; i < count; ++i)
                    {
                        var row = (TcpRow)Marshal.PtrToStructure(IntPtr.Add(buffer, 4 + i * stride), typeof(TcpRow));
                        if (IsHealthAddress(row))
                        {
                            if (row.Pid != unchecked((uint)pid)) throw new InvalidOperationException("Тестовый порт занят другим процессом. Запрос не отправлен.");
                            ++matches;
                        }
                    }
                    return matches;
                }
                finally { Marshal.FreeHGlobal(buffer); }
            }
            throw new InvalidOperationException("Таблица TCP меняется; повторите проверку позже.");
        }

        private static bool IsHealthAddress(TcpRow row)
        {
            // MIB_TCPROW_OWNER_PID addresses/ports are stored in network byte order.
            // Windows is little-endian; decode bytes instead of relying on IP text.
            byte[] address = BitConverter.GetBytes(row.LocalAddress), port = BitConverter.GetBytes(row.LocalPort);
            return row.State == TcpListen && address[0] == 127 && address[1] == 0 && address[2] == 0 && address[3] == 1 &&
                ((int)port[0] << 8 | port[1]) == VkFullProfile.HealthPort;
        }

        /// <summary>Pure CIDR comparison used by offline tests. No OS/network calls.</summary>
        internal static bool PrefixesOverlap(string left, string right)
        { return Prefix.Parse(left).Overlaps(Prefix.Parse(right)); }

        private sealed class Prefix
        {
            internal readonly byte[] Bytes;
            internal readonly int Bits;
            internal Prefix(byte[] bytes, int bits)
            {
                if (bytes == null || (bytes.Length != 4 && bytes.Length != 16) || bits < 0 || bits > bytes.Length * 8)
                    throw new FormatException("Invalid IP prefix.");
                Bytes = (byte[])bytes.Clone(); Bits = bits;
            }
            internal static Prefix Parse(string text)
            {
                if (String.IsNullOrEmpty(text) || text != text.Trim()) throw new FormatException("Invalid IP prefix.");
                string[] pieces = text.Split('/'); int bits; IPAddress address;
                if (pieces.Length != 2 || pieces[0].IndexOf('%') >= 0 ||
                    !IPAddress.TryParse(pieces[0], out address) ||
                    !Int32.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out bits))
                    throw new FormatException("Invalid IP prefix.");
                if (address.AddressFamily == AddressFamily.InterNetwork && address.ToString() != pieces[0])
                    throw new FormatException("IPv4 prefix must use dotted decimal.");
                return new Prefix(address.GetAddressBytes(), bits);
            }
            internal bool Overlaps(Prefix other)
            {
                if (Bytes.Length != other.Bytes.Length) return false;
                int bits = Math.Min(Bits, other.Bits), fullBytes = bits / 8, rest = bits % 8;
                for (int i = 0; i < fullBytes; ++i) if (Bytes[i] != other.Bytes[i]) return false;
                if (rest == 0) return true;
                int mask = 255 << (8 - rest);
                return (Bytes[fullBytes] & mask) == (other.Bytes[fullBytes] & mask);
            }
        }

        /// <summary>Deterministic primitive/layout checks only; does not enumerate OS/network state.</summary>
        internal static int CheckOffline()
        {
            int count = 0;
            Check(PrefixesOverlap("172.30.77.0/30", "172.30.77.3/32"), ref count);
            Check(!PrefixesOverlap("172.30.77.0/30", "172.30.77.4/30"), ref count);
            Check(PrefixesOverlap("172.30.77.1/30", "172.30.0.0/16"), ref count);
            Check(PrefixesOverlap("172.30.77.0/30", "172.30.77.2/31"), ref count);
            Check(!PrefixesOverlap("172.30.77.0/30", "192.168.0.0/16"), ref count);
            Check(PrefixesOverlap("fdda:77:77::/126", "fdda:77:77::3/128"), ref count);
            Check(!PrefixesOverlap("fdda:77:77::/126", "fdda:77:77::4/126"), ref count);
            Check(PrefixesOverlap("fdda:77:77::/126", "fc00::/7"), ref count);
            Check(!PrefixesOverlap("fdda:77:77::/126", "fd00::/64"), ref count);
            Check(!PrefixesOverlap("0.0.0.0/0", "::/0"), ref count);
            Check(PrefixesOverlap("::/0", "fdda:77:77::/126"), ref count);
            Check(MaskLength(new byte[] { 255, 255, 255, 252 }) == 30, ref count);
            Check(MaskLength(new byte[] { 0, 0, 0, 0 }) == 0, ref count);
            Check(MaskLength(new byte[] { 255, 255, 255, 255 }) == 32, ref count);
            bool rejected = false; try { MaskLength(new byte[] { 255, 0, 255, 0 }); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, ref count);
            foreach (string bad in new[] { "1.2.3.4/33", "::/129", "127.1/8", "1.2.3.4/-1", "1.2.3.4/24/1", "::1%2/128", " 1.2.3.4/24" })
            {
                rejected = false; try { Prefix.Parse(bad); } catch (FormatException) { rejected = true; }
                Check(rejected, ref count);
            }
            Check(BitConverter.IsLittleEndian, ref count);
            Check(Marshal.SizeOf(typeof(TcpRow)) == 24, ref count);
            Check(Marshal.OffsetOf(typeof(TcpRow), "LocalAddress").ToInt32() == 4, ref count);
            Check(Marshal.OffsetOf(typeof(TcpRow), "LocalPort").ToInt32() == 8, ref count);
            Check(Marshal.OffsetOf(typeof(TcpRow), "Pid").ToInt32() == 20, ref count);
            Check(Marshal.SizeOf(typeof(NativeFileTime)) == 8, ref count);
            var row = new TcpRow { State = TcpListen, LocalAddress = 0x0100007f, LocalPort = 0x0000e42a, Pid = 123 };
            Check(IsHealthAddress(row), ref count);
            row.LocalAddress = 0; Check(!IsHealthAddress(row), ref count);
            row.LocalAddress = 0x0100007f; row.LocalPort = 0x0000e52a; Check(!IsHealthAddress(row), ref count);
            row.LocalPort = 0x0000e42a; row.State = 5; Check(!IsHealthAddress(row), ref count);
            return count;
        }
        private static void Check(bool value, ref int count)
        { if (!value) throw new InvalidOperationException("Offline VK network check failed at " + count.ToString(CultureInfo.InvariantCulture)); ++count; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TcpRow { internal uint State, LocalAddress, LocalPort, RemoteAddress, RemotePort, Pid; }
        [StructLayout(LayoutKind.Sequential)]
        private struct NativeFileTime { internal uint Low, High; }
        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, [MarshalAs(UnmanagedType.Bool)] bool order, int family, int tableClass, uint reserved);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetProcessId(IntPtr process);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);
        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes(IntPtr process, out NativeFileTime creation, out NativeFileTime exit, out NativeFileTime kernel, out NativeFileTime user);
    }
}
