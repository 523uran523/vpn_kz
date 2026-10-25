using System;

namespace KzVpn
{
    internal static class VkBrowserProxyChecks
    {
        private sealed class Fake : IProxyStore
        {
            internal ProxyOptions Current = new ProxyOptions { Flags = 9, Server = "old:1234", Bypass = "<local>", AutoConfig = "https://example.invalid/pac" };
            internal ProxyJournal Journal;
            internal bool OtherAlive, FailSave, FailWrite, PartialWrite, FailClear, MutateAfterSave;
            internal int Writes;
            public ProxyOptions Read() { return Current.Copy(); }
            public void Write(ProxyOptions value)
            {
                Writes++;
                if (Journal == null) throw new Exception("write without recovery record");
                if (PartialWrite) { Current.Server = value.Server; throw new InvalidOperationException(); }
                if (FailWrite) throw new InvalidOperationException();
                Current = value.Copy();
            }
            public ProxyJournal Load() { return Journal; }
            public void Save(ProxyJournal value)
            {
                if (FailSave) throw new InvalidOperationException();
                Journal = value;
                if (MutateAfterSave) Current.Server = "third-party:5678";
            }
            public void Clear() { if (FailClear) throw new InvalidOperationException(); Journal = null; }
            public bool OtherOwnerAlive(ProxyJournal value) { return OtherAlive; }
        }
        private static int count;
        private static void Check(bool value) { if (!value) throw new Exception("Proxy recovery check " + count); count++; }
        private static bool Throws(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
        private static void Start(Fake fake) { VkBrowserProxy.Acquire(fake, new ProxyJournal { Version = 1, Pid = 42, StartTicks = 43, Sid = "test" }); }
        internal static int Run()
        {
            count = 0; Check(WindowsProxyStore.LayoutValid());
            var fake = new Fake(); var before = fake.Current.Copy(); Start(fake);
            Check(fake.Journal != null && fake.Current.Same(VkBrowserProxy.Owned()));
            Check(Throws(delegate { Start(fake); }));
            VkBrowserProxy.Release(fake); Check(fake.Current.Same(before) && fake.Journal == null);
            VkBrowserProxy.Release(fake); Check(fake.Writes == 2);
            fake = new Fake { FailSave = true }; Check(Throws(delegate { Start(fake); }) && fake.Writes == 0);
            fake = new Fake { FailWrite = true }; before = fake.Current.Copy();
            Check(Throws(delegate { Start(fake); }) && fake.Journal != null);
            fake.FailWrite = false; VkBrowserProxy.Release(fake); Check(fake.Current.Same(before) && fake.Journal == null);
            fake = new Fake { PartialWrite = true }; before = fake.Current.Copy();
            Check(Throws(delegate { Start(fake); })); fake.PartialWrite = false;
            VkBrowserProxy.Release(fake); Check(fake.Current.Same(before) && fake.Journal == null);
            fake = new Fake(); Start(fake); fake.OtherAlive = true;
            Check(Throws(delegate { VkBrowserProxy.Release(fake); }) && fake.Writes == 1 && fake.Journal != null);
            fake.OtherAlive = false; fake.Current.Server = "external:9090";
            VkBrowserProxy.Release(fake); Check(fake.Current.Server == "external:9090" && fake.Current.Flags == 3 && fake.Journal == null);
            fake = new Fake(); before = fake.Current.Copy(); Start(fake); fake.FailWrite = true;
            Check(Throws(delegate { VkBrowserProxy.Release(fake); }) && fake.Journal != null);
            fake.FailWrite = false; fake.FailClear = true;
            Check(Throws(delegate { VkBrowserProxy.Release(fake); }) && fake.Journal != null && fake.Current.Same(before));
            fake.FailClear = false; VkBrowserProxy.Release(fake); Check(fake.Journal == null && fake.Current.Same(before));
            fake = new Fake { MutateAfterSave = true }; Check(Throws(delegate { Start(fake); }) && fake.Writes == 0 && fake.Journal == null && fake.Current.Server == "third-party:5678");
            Check(Throws(delegate { VkBrowserProxy.Validate(new ProxyOptions { Flags = 128, Server = "", Bypass = "", AutoConfig = "" }); }));
            Check(Throws(delegate { VkBrowserProxy.Validate(new ProxyOptions { Flags = 1, Server = "x\0x", Bypass = "", AutoConfig = "" }); }));
            return count;
        }
    }
}
