package main

import (
	"encoding/json"
	"errors"
	"net/netip"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

const serviceOrder = `An asterisk (*) denotes that a network service is disabled.
(1) USB 10/100 LAN
(Hardware Port: USB 10/100 LAN, Device: en6)

(2) Wi-Fi
(Hardware Port: Wi-Fi, Device: en0)

(*) Old Ethernet
(Hardware Port: Ethernet, Device: en1)

(3) VPN
(Hardware Port: com.fortinet.forticlient.macos.vpn, Device: )

(4) Czech Republic
(Hardware Port: com.wireguard.macos, Device: )
`

type fakeNetworksetup struct {
	dns     map[string][]string
	order   string
	failSet string
	calls   []string
}

func (f *fakeNetworksetup) Run(name string, args ...string) ([]byte, error) {
	f.calls = append(f.calls, strings.Join(append([]string{filepath.Base(name)}, args...), " "))
	if name != networksetup {
		return nil, nil
	}
	switch args[0] {
	case "-listnetworkserviceorder":
		return []byte(f.order), nil
	case "-getdnsservers":
		servers := f.dns[args[1]]
		if len(servers) == 0 {
			return []byte("There aren't any DNS Servers set on " + args[1] + ".\n"), nil
		}
		return []byte(strings.Join(servers, "\n") + "\n"), nil
	case "-setdnsservers":
		if args[1] == f.failSet {
			return []byte("** Error: The parameters were not valid.\n"), errors.New("exit status 4")
		}
		if args[2] == "Empty" {
			f.dns[args[1]] = nil
		} else {
			f.dns[args[1]] = append([]string(nil), args[2:]...)
		}
		return nil, nil
	}
	return nil, errors.New("unexpected call")
}

func newFake() *fakeNetworksetup {
	return &fakeNetworksetup{order: serviceOrder, dns: map[string][]string{
		"USB 10/100 LAN": {"1.1.1.1", "8.8.8.8"},
		"Wi-Fi":          nil,
	}}
}

func TestServicesSkipDisabledAndDeviceless(t *testing.T) {
	names, err := systemDNS{run: newFake()}.services()
	if err != nil {
		t.Fatal(err)
	}
	if strings.Join(names, "|") != "USB 10/100 LAN|Wi-Fi" {
		t.Errorf("services %q", names)
	}
}

func TestApplyAndRestoreDNS(t *testing.T) {
	fake := newFake()
	backup := filepath.Join(t.TempDir(), "state", "dns-backup.json")
	dns := systemDNS{run: fake, backupPath: backup}
	tunDNS := netip.MustParseAddr("172.19.0.2")

	changed, err := dns.apply(tunDNS)
	if err != nil {
		t.Fatal(err)
	}
	if len(changed) != 2 || fake.dns["Wi-Fi"][0] != "172.19.0.2" || fake.dns["USB 10/100 LAN"][0] != "172.19.0.2" {
		t.Fatalf("not applied: %v %v", changed, fake.dns)
	}
	info, err := os.Stat(backup)
	if err != nil {
		t.Fatal(err)
	}
	if info.Mode().Perm() != 0o600 {
		t.Errorf("backup mode %v", info.Mode().Perm())
	}
	var saved dnsBackup
	data, _ := os.ReadFile(backup)
	if err := json.Unmarshal(data, &saved); err != nil || saved.Server != "172.19.0.2" || len(saved.Services) != 2 {
		t.Fatalf("backup %s", data)
	}

	if _, err := dns.apply(tunDNS); err == nil {
		t.Error("second apply over an existing backup accepted")
	}

	restored, err := dns.restore()
	if err != nil || !restored {
		t.Fatalf("restore: %v %v", restored, err)
	}
	if strings.Join(fake.dns["USB 10/100 LAN"], " ") != "1.1.1.1 8.8.8.8" || len(fake.dns["Wi-Fi"]) != 0 {
		t.Errorf("not restored: %v", fake.dns)
	}
	if _, err := os.Stat(backup); !os.IsNotExist(err) {
		t.Error("backup kept after a full restore")
	}
	if restored, err := dns.restore(); restored || err != nil {
		t.Errorf("restore without backup: %v %v", restored, err)
	}
	flushed := false
	for _, call := range fake.calls {
		if strings.HasPrefix(call, "killall -HUP mDNSResponder") {
			flushed = true
		}
	}
	if !flushed {
		t.Error("DNS cache not flushed")
	}
}

func TestApplyRollsBackOnFailure(t *testing.T) {
	fake := newFake()
	fake.failSet = "Wi-Fi"
	backup := filepath.Join(t.TempDir(), "dns-backup.json")
	dns := systemDNS{run: fake, backupPath: backup}
	// The first service switches, the second fails; restoring Wi-Fi to "Empty"
	// also fails, so the backup must stay for -restore-dns.
	if _, err := dns.apply(netip.MustParseAddr("172.19.0.2")); err == nil {
		t.Fatal("failure not reported")
	}
	if strings.Join(fake.dns["USB 10/100 LAN"], " ") != "1.1.1.1 8.8.8.8" {
		t.Errorf("first service not rolled back: %v", fake.dns)
	}
	if _, err := os.Stat(backup); err != nil {
		t.Error("backup removed although a restore failed")
	}
	fake.failSet = ""
	if restored, err := dns.restore(); !restored || err != nil {
		t.Errorf("later restore: %v %v", restored, err)
	}
}

func TestRestoreSkipsRemovedServicesAndStaleOverride(t *testing.T) {
	fake := newFake()
	fake.dns["Wi-Fi"] = []string{"172.19.0.2"} // left over without a backup
	backup := filepath.Join(t.TempDir(), "dns-backup.json")
	dns := systemDNS{run: fake, backupPath: backup}
	if _, err := dns.apply(netip.MustParseAddr("172.19.0.2")); err != nil {
		t.Fatal(err)
	}
	fake.order = strings.Replace(serviceOrder, "(1) USB 10/100 LAN", "(*) USB 10/100 LAN", 1)
	fake.dns["USB 10/100 LAN"] = []string{"172.19.0.2"}
	if restored, err := dns.restore(); !restored || err != nil {
		t.Fatalf("restore: %v %v", restored, err)
	}
	if len(fake.dns["Wi-Fi"]) != 0 {
		t.Errorf("stale override restored as itself: %v", fake.dns["Wi-Fi"])
	}
	if fake.dns["USB 10/100 LAN"][0] != "172.19.0.2" {
		t.Error("disabled service touched")
	}
}
