package main

import (
	"errors"
	"fmt"
	"net/netip"
	"os"
	"path/filepath"
	"strings"
	"time"
)

// tunnel is one KZ session, shared by the console mode and the service:
// lock, conflict checks, core start, system DNS switch and the way back.

type tunnelOptions struct {
	noDNS bool
	dns   systemDNS
	tunUp func(netip.Addr) bool // interfaceHas; replaced in tests
	logf  func(format string, args ...any)
	warnf func(format string, args ...any)
}

type tunnel struct {
	session engineSession
	lock    *fileLock
	dns     systemDNS
	dnsOn   bool
	changed []string
	started time.Time
	info    profileInfo
	logf    func(format string, args ...any)
}

func dnsBackupPath() string { return filepath.Join(stateDir, "dns-backup.json") }

func openTunnel(core engine, prepared []byte, info profileInfo, opt tunnelOptions) (*tunnel, error) {
	if opt.tunUp == nil {
		opt.tunUp = interfaceHas
	}
	if opt.logf == nil {
		opt.logf = func(string, ...any) {}
	}
	if opt.warnf == nil {
		opt.warnf = opt.logf
	}
	if err := ensurePrivateDir(stateDir); err != nil {
		return nil, fmt.Errorf("state folder %s: %w", stateDir, err)
	}
	lock, err := acquireLock(filepath.Join(stateDir, "lock"))
	if err != nil {
		return nil, errors.New("another KZ session is already running (console macos-kz or the service)")
	}
	ok := false
	defer func() {
		if !ok {
			lock.release()
		}
	}()
	if pids := runningSingBox(); len(pids) > 0 {
		return nil, fmt.Errorf("a separate sing-box is running (pid %s); stop that VPN first", strings.Join(pids, " "))
	}
	// Other sing-box based VPN apps use the same default tun address.
	if opt.tunUp(info.TunAddr4) {
		return nil, fmt.Errorf("%s is already used by another interface (another VPN?); turn it off first", info.TunAddr4)
	}
	if restored, err := opt.dns.restore(); err != nil {
		return nil, fmt.Errorf("the system DNS left by an interrupted session could not be restored: %w", err)
	} else if restored {
		opt.logf("restored the system DNS left by an interrupted session")
	}
	if err := core.Check(prepared); err != nil {
		return nil, fmt.Errorf("the core rejected the config: %w", err)
	}
	session, err := core.Start(prepared)
	if err != nil {
		return nil, err
	}
	t := &tunnel{session: session, lock: lock, dns: opt.dns, started: time.Now(), info: info, logf: opt.logf}
	ok = true

	switch {
	case !opt.tunUp(info.TunAddr4):
		opt.warnf("no utun with %s; the system DNS was left unchanged", info.TunAddr4)
	case opt.noDNS:
		opt.warnf("-no-system-dns: DNS queries go to your network's resolver, outside the tunnel")
	case !info.TunDNS4.IsValid():
		opt.warnf("the profile disables tun DNS (dns_mode disabled); the system DNS was left unchanged")
	default:
		changed, err := opt.dns.apply(info.TunDNS4)
		t.dnsOn = len(changed) > 0 // restore also after a partial switch
		if err != nil {
			opt.warnf("system DNS not switched to the tunnel: %v", err)
		} else {
			t.changed = changed
			opt.logf("system DNS -> %s for: %s (restored on exit)", info.TunDNS4, strings.Join(changed, ", "))
		}
	}
	return t, nil
}

// close puts the DNS back first, then stops the core and releases the lock.
func (t *tunnel) close(signals <-chan os.Signal) error {
	var errs []error
	if t.dnsOn {
		if _, err := t.dns.restore(); err != nil {
			errs = append(errs, fmt.Errorf("system DNS not restored (run: sudo %s -restore-dns): %w", executableName(), err))
		} else {
			t.logf("system DNS restored")
		}
	}
	if err := stopEngine(t.session, signals); err != nil {
		errs = append(errs, err)
	}
	t.lock.release()
	return errors.Join(errs...)
}
