package main

import (
	"encoding/json"
	"errors"
	"fmt"
	"net/netip"
	"os"
	"os/exec"
	"regexp"
	"strings"
)

// On macOS sing-box (outside a Network Extension) does not touch the system
// resolver. The router's DNS (192.168.x.1) sits on a directly connected subnet,
// so queries bypass the utun: they leak to the provider and blocked names stay
// poisoned. While connected the wrapper points every hardware network service
// at the tun DNS address, where sing-box hijacks the queries, and puts the old
// values back on exit. The previous values are written to disk first, so a
// killed wrapper or a power loss can be undone on the next start or with
// -restore-dns.

type commandRunner interface {
	Run(name string, args ...string) ([]byte, error)
}

type execRunner struct{}

func (execRunner) Run(name string, args ...string) ([]byte, error) {
	return exec.Command(name, args...).CombinedOutput()
}

type dnsBackup struct {
	Version  int          `json:"version"`
	Server   string       `json:"server"`
	Services []dnsService `json:"services"`
}

type dnsService struct {
	Name    string   `json:"name"`
	Servers []string `json:"servers"` // empty: DHCP/automatic ("Empty")
}

type systemDNS struct {
	run        commandRunner
	backupPath string
}

const networksetup = "/usr/sbin/networksetup"

var (
	serviceLine  = regexp.MustCompile(`^\((\d+|\*)\)\s+(.+)$`)
	hardwareLine = regexp.MustCompile(`^\(Hardware Port: (.*), Device: (.*)\)$`)
)

// services lists enabled network services that sit on a real device (en0,
// bridge0, ...). VPN services from other apps have no device and are skipped.
func (s systemDNS) services() ([]string, error) {
	out, err := s.run.Run(networksetup, "-listnetworkserviceorder")
	if err != nil {
		return nil, fmt.Errorf("networksetup -listnetworkserviceorder: %v: %s", err, strings.TrimSpace(string(out)))
	}
	var names []string
	pending := ""
	for _, line := range strings.Split(string(out), "\n") {
		line = strings.TrimSpace(line)
		if match := serviceLine.FindStringSubmatch(line); match != nil {
			pending = ""
			if match[1] != "*" {
				pending = match[2]
			}
			continue
		}
		if match := hardwareLine.FindStringSubmatch(line); match != nil {
			if pending != "" && strings.TrimSpace(match[2]) != "" {
				names = append(names, pending)
			}
			pending = ""
		}
	}
	if len(names) == 0 {
		return nil, errors.New("no enabled network services with a device")
	}
	return names, nil
}

func (s systemDNS) get(service string) ([]string, error) {
	out, err := s.run.Run(networksetup, "-getdnsservers", service)
	if err != nil {
		return nil, fmt.Errorf("get DNS for %q: %v: %s", service, err, strings.TrimSpace(string(out)))
	}
	var servers []string
	for _, line := range strings.Split(string(out), "\n") {
		line = strings.TrimSpace(line)
		if _, err := netip.ParseAddr(line); err == nil {
			servers = append(servers, line)
		}
	}
	return servers, nil
}

func (s systemDNS) set(service string, servers []string) error {
	args := []string{"-setdnsservers", service}
	if len(servers) == 0 {
		args = append(args, "Empty")
	} else {
		args = append(args, servers...)
	}
	out, err := s.run.Run(networksetup, args...)
	if err != nil {
		return fmt.Errorf("set DNS for %q: %v: %s", service, err, strings.TrimSpace(string(out)))
	}
	// networksetup reports some failures on stdout with exit code 0.
	if text := strings.TrimSpace(string(out)); text != "" && strings.Contains(strings.ToLower(text), "error") {
		return fmt.Errorf("set DNS for %q: %s", service, text)
	}
	return nil
}

func (s systemDNS) flush() {
	_, _ = s.run.Run("/usr/bin/dscacheutil", "-flushcache")
	_, _ = s.run.Run("/usr/bin/killall", "-HUP", "mDNSResponder")
}

// apply points the services at server. It returns the names it changed.
func (s systemDNS) apply(server netip.Addr) ([]string, error) {
	if _, err := os.Stat(s.backupPath); err == nil {
		return nil, errors.New("a DNS backup from an earlier session is still present; run -restore-dns first")
	}
	names, err := s.services()
	if err != nil {
		return nil, err
	}
	backup := dnsBackup{Version: 1, Server: server.String()}
	for _, name := range names {
		servers, err := s.get(name)
		if err != nil {
			return nil, err
		}
		// Our own address with no backup means an earlier override was lost;
		// automatic DNS is the only sane value to return to.
		if len(servers) == 1 && servers[0] == backup.Server {
			servers = nil
		}
		backup.Services = append(backup.Services, dnsService{Name: name, Servers: servers})
	}
	data, err := json.MarshalIndent(backup, "", "  ")
	if err != nil {
		return nil, err
	}
	if err := writePrivateFile(s.backupPath, data); err != nil {
		return nil, fmt.Errorf("save DNS backup: %w", err)
	}
	var changed []string
	for _, service := range backup.Services {
		if err := s.set(service.Name, []string{backup.Server}); err != nil {
			// Undo what was already switched; keep the backup if that fails.
			if _, restoreErr := s.restore(); restoreErr != nil {
				return changed, fmt.Errorf("%v; restoring failed too: %v", err, restoreErr)
			}
			return nil, err
		}
		changed = append(changed, service.Name)
	}
	s.flush()
	return changed, nil
}

// restore puts the saved values back. Missing backup is not an error.
// The backup is removed only when every still-existing service was restored.
func (s systemDNS) restore() (bool, error) {
	data, err := os.ReadFile(s.backupPath)
	if errors.Is(err, os.ErrNotExist) {
		return false, nil
	}
	if err != nil {
		return false, err
	}
	var backup dnsBackup
	if err := json.Unmarshal(data, &backup); err != nil || backup.Version != 1 {
		return false, fmt.Errorf("DNS backup %s is damaged; set DNS manually in System Settings and delete the file", s.backupPath)
	}
	present := map[string]bool{}
	if names, err := s.services(); err == nil {
		for _, name := range names {
			present[name] = true
		}
	}
	var failures []string
	for _, service := range backup.Services {
		if len(present) > 0 && !present[service.Name] {
			continue // service was removed or disabled meanwhile
		}
		if err := s.set(service.Name, service.Servers); err != nil {
			failures = append(failures, err.Error())
		}
	}
	s.flush()
	if len(failures) > 0 {
		return true, errors.New(strings.Join(failures, "; "))
	}
	if err := os.Remove(s.backupPath); err != nil && !errors.Is(err, os.ErrNotExist) {
		return true, err
	}
	return true, nil
}
