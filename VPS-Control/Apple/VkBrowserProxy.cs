using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace KzVpn
{
    internal sealed class ProxyOptions
    {
        public int Flags { get; set; }
        public string Server { get; set; }
        public string Bypass { get; set; }
        public string AutoConfig { get; set; }
        internal ProxyOptions Copy() { return (ProxyOptions)MemberwiseClone(); }
        internal bool Same(ProxyOptions b)
        { return b != null && Flags == b.Flags && Server == b.Server && Bypass == b.Bypass && AutoConfig == b.AutoConfig; }
    }

    internal sealed class ProxyJournal
    {
        public int Version { get; set; }
        public string Sid { get; set; }
        public int Pid { get; set; }
        public long StartTicks { get; set; }
        public ProxyOptions Before { get; set; }
    }

    internal interface IProxyStore
    {
        ProxyOptions Read();
        void Write(ProxyOptions value);
        ProxyJournal Load();
        void Save(ProxyJournal value);
        void Clear();
        bool OtherOwnerAlive(ProxyJournal value);
    }

    internal static class VkBrowserProxy
    {
        internal const string Address = "http=127.0.0.1:10980;https=127.0.0.1:10980";
        internal static ProxyOptions Owned()
        { return new ProxyOptions { Flags = 3, Server = Address, Bypass = "localhost;127.0.0.1;[::1]", AutoConfig = "" }; }

        internal static void Preflight()
        {
            var store = new WindowsProxyStore();
            if (store.Load() != null) throw new InvalidOperationException("Остались настройки браузерного прокси VK. Сначала завершите предыдущий VK через приложение.");
            Validate(store.Read());
        }
        internal static bool Pending { get { return new WindowsProxyStore().Load() != null; } }
        internal static void Enable()
        {
            using (var process = Process.GetCurrentProcess())
                Acquire(new WindowsProxyStore(), new ProxyJournal { Version = 1, Sid = WindowsIdentity.GetCurrent().User.Value,
                    Pid = process.Id, StartTicks = process.StartTime.ToUniversalTime().Ticks });
        }
        internal static void Restore() { Release(new WindowsProxyStore()); }
        internal static bool IsActive() { return new WindowsProxyStore().Read().Same(Owned()); }

        internal static void Acquire(IProxyStore store, ProxyJournal journal)
        {
            if (store.Load() != null) throw new InvalidOperationException("Предыдущий браузерный прокси VK не восстановлен.");
            journal.Before = store.Read(); Validate(journal.Before);
            store.Save(journal);
            if (!store.Read().Same(journal.Before))
            { store.Clear(); throw new InvalidOperationException("Настройки прокси изменились одновременно. Запуск отменён."); }
            store.Write(Owned());
            if (!store.Read().Same(Owned())) throw new InvalidOperationException("Windows не подтвердила браузерный прокси VK.");
        }
        internal static void Release(IProxyStore store)
        {
            var journal = store.Load();
            if (journal == null) return;
            Validate(journal.Before);
            if (store.OtherOwnerAlive(journal)) throw new InvalidOperationException("Прокси принадлежит другому работающему окну KZ VPN. Закройте режим в нём.");
            var current = store.Read(); Validate(current);
            var restored = Merge(current, journal.Before);
            if (!current.Same(restored)) store.Write(restored);
            if (!store.Read().Same(restored)) throw new InvalidOperationException("Не подтверждено восстановление прокси. Повторите штатное отключение.");
            store.Clear();
        }
        internal static ProxyOptions Merge(ProxyOptions current, ProxyOptions before)
        {
            var owned = Owned(); var value = current.Copy();
            if (value.Server != owned.Server && value.Server != before.Server) return value;
            if (value.Flags == owned.Flags) value.Flags = before.Flags;
            if (value.Server == owned.Server) value.Server = before.Server;
            if (value.Bypass == owned.Bypass) value.Bypass = before.Bypass;
            if (value.AutoConfig == owned.AutoConfig) value.AutoConfig = before.AutoConfig;
            return value;
        }
        internal static void Validate(ProxyOptions options)
        {
            if (options == null || options.Flags < 0 || (options.Flags & ~15) != 0)
                throw new InvalidOperationException("Не удалось прочитать настройки прокси Windows.");
            foreach (string value in new[] { options.Server, options.Bypass, options.AutoConfig })
                if (value == null || value.Length > 16384 || value.IndexOf('\0') >= 0)
                    throw new InvalidOperationException("Некорректные настройки прокси Windows.");
        }
    }

    internal sealed class WindowsProxyStore : IProxyStore
    {
        private const string JournalKey = @"Software\KzVpnControl\VkBrowserProxyV1";
        private const string JournalValue = "Recovery";
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 131072, RecursionLimit = 8 }; }
        public ProxyJournal Load()
        {
            using (var key = Registry.CurrentUser.OpenSubKey(JournalKey, false))
            {
                if (key == null || key.GetValue(JournalValue) == null) return null;
                try
                {
                    string json = key.GetValue(JournalValue) as string;
                    if (json == null || json.Length > 131072) throw new InvalidOperationException();
                    var item = Serializer().Deserialize<ProxyJournal>(json);
                    if (item == null || item.Version != 1 || item.Sid != WindowsIdentity.GetCurrent().User.Value || item.Pid <= 0 || item.StartTicks <= 0)
                        throw new InvalidOperationException();
                    VkBrowserProxy.Validate(item.Before); return item;
                }
                catch { throw new InvalidOperationException("Не удалось проверить журнал восстановления прокси VK. Его содержимое не выводится."); }
            }
        }
        public void Save(ProxyJournal value)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(JournalKey))
            {
                key.SetValue(JournalValue, Serializer().Serialize(value), RegistryValueKind.String); key.Flush();
            }
            var saved = Load();
            if (saved == null || saved.Pid != value.Pid || saved.StartTicks != value.StartTicks || !saved.Before.Same(value.Before))
                throw new InvalidOperationException("Не удалось сохранить восстановление прокси; подключение отменено.");
        }
        public void Clear()
        { using (var key = Registry.CurrentUser.OpenSubKey(JournalKey, true)) if (key != null) { key.DeleteValue(JournalValue, false); key.Flush(); } }
        public bool OtherOwnerAlive(ProxyJournal value)
        {
            try
            {
                using (var process = Process.GetProcessById(value.Pid))
                using (var self = Process.GetCurrentProcess())
                    return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == value.StartTicks &&
                        (process.Id != self.Id || process.StartTime.ToUniversalTime().Ticks != self.StartTime.ToUniversalTime().Ticks);
            }
            catch (ArgumentException) { return false; }
        }

        [StructLayout(LayoutKind.Explicit, Size = 16)]
        private struct Option
        {
            [FieldOffset(0)] public uint Id;
            [FieldOffset(8)] public uint Number;
            [FieldOffset(8)] public IntPtr Text;
        }
        [StructLayout(LayoutKind.Sequential)]
        private struct OptionList
        {
            public uint Size;
            public IntPtr Connection;
            public uint Count, Error;
            public IntPtr Options;
        }
        [DllImport("wininet.dll", EntryPoint = "InternetQueryOptionW", SetLastError = true)]
        private static extern bool Query(IntPtr handle, uint option, ref OptionList list, ref uint length);
        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool Set(IntPtr handle, uint option, ref OptionList list, uint length);
        [DllImport("wininet.dll", EntryPoint = "InternetSetOptionW", SetLastError = true)]
        private static extern bool Notify(IntPtr handle, uint option, IntPtr buffer, uint length);
        [DllImport("kernel32.dll")] private static extern IntPtr GlobalFree(IntPtr pointer);

        internal static bool LayoutValid()
        { return IntPtr.Size == 8 && Marshal.SizeOf(typeof(Option)) == 16 && Marshal.SizeOf(typeof(OptionList)) == 32 && Marshal.OffsetOf(typeof(OptionList), "Options").ToInt32() == 24; }
        private static OptionList Allocate()
        {
            if (!LayoutValid()) throw new InvalidOperationException("Для прокси требуется 64-битное приложение.");
            IntPtr memory = Marshal.AllocHGlobal(64);
            for (int i = 0; i < 4; i++) Marshal.StructureToPtr(new Option { Id = (uint)(i + 1) }, IntPtr.Add(memory, i * 16), false);
            return new OptionList { Size = 32, Count = 4, Options = memory };
        }
        public ProxyOptions Read()
        {
            var list = Allocate();
            try
            {
                uint size = list.Size;
                if (!Query(IntPtr.Zero, 75, ref list, ref size)) throw Error("чтение");
                var result = new ProxyOptions { Flags = unchecked((int)ReadOption(list, 0).Number), Server = ReadText(list, 1), Bypass = ReadText(list, 2), AutoConfig = ReadText(list, 3) };
                VkBrowserProxy.Validate(result); return result;
            }
            finally
            {
                for (int i = 1; i < 4; i++) { IntPtr text = ReadOption(list, i).Text; if (text != IntPtr.Zero) GlobalFree(text); }
                Marshal.FreeHGlobal(list.Options);
            }
        }
        private static Option ReadOption(OptionList list, int index)
        { return (Option)Marshal.PtrToStructure(IntPtr.Add(list.Options, index * 16), typeof(Option)); }
        private static string ReadText(OptionList list, int index)
        { IntPtr text = ReadOption(list, index).Text; return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text); }
        public void Write(ProxyOptions value)
        {
            VkBrowserProxy.Validate(value);
            var list = Allocate();
            try
            {
                Marshal.StructureToPtr(new Option { Id = 1, Number = (uint)value.Flags }, list.Options, false);
                string[] values = { value.Server, value.Bypass, value.AutoConfig };
                for (int i = 1; i < 4; i++) Marshal.StructureToPtr(new Option { Id = (uint)(i + 1), Text = Marshal.StringToHGlobalUni(values[i - 1]) }, IntPtr.Add(list.Options, i * 16), false);
                if (!Set(IntPtr.Zero, 75, ref list, list.Size)) throw Error("запись");
                if (!Notify(IntPtr.Zero, 39, IntPtr.Zero, 0) || !Notify(IntPtr.Zero, 37, IntPtr.Zero, 0)) throw Error("обновление");
            }
            finally
            {
                for (int i = 1; i < 4; i++) { IntPtr text = ReadOption(list, i).Text; if (text != IntPtr.Zero) Marshal.FreeHGlobal(text); }
                Marshal.FreeHGlobal(list.Options);
            }
        }
        private static InvalidOperationException Error(string action)
        { return new InvalidOperationException("Прокси Windows: " + action + " не выполнено (" + Marshal.GetLastWin32Error() + ")."); }
    }
}
