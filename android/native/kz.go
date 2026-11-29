//go:build android

// SPDX-License-Identifier: GPL-3.0-or-later
package main

/*
extern int kzProtectFd(int fd);
*/
import "C"

import (
	"context"
	"encoding/json"
	"errors"
	"fmt"
	"net"
	"net/http"
	"net/netip"
	"os"
	"sync"
	"time"

	box "github.com/sagernet/sing-box"
	"github.com/sagernet/sing-box/adapter"
	sbdns "github.com/sagernet/sing-box/dns"
	"github.com/sagernet/sing-box/include"
	"github.com/sagernet/sing-box/option"
	singjson "github.com/sagernet/sing/common/json"
	"github.com/sagernet/sing/common/logger"
	"github.com/sagernet/sing/service"
	singtun "github.com/sagernet/sing-tun"
	"golang.org/x/sys/unix"
)

const kzTunName = "kztun0"

type kzPlatform struct {
	networkManager adapter.NetworkManager
	fd             int
}

func (p *kzPlatform) Initialize(networkManager adapter.NetworkManager) error {
	p.networkManager = networkManager
	return nil
}

func (p *kzPlatform) UsePlatformAutoDetectInterfaceControl() bool { return true }
func (p *kzPlatform) AutoDetectInterfaceControl(fd int) error {
	if fd < 0 {
		return nil
	}
	if C.kzProtectFd(C.int(fd)) == 0 {
		return errors.New("protect_fd_failed")
	}
	return nil
}
func (p *kzPlatform) UsePlatformInterface() bool { return true }

func (p *kzPlatform) OpenInterface(options *singtun.Options, platformOptions option.TunPlatformOptions) (singtun.Tun, error) {
	if p.fd <= 0 {
		return nil, os.ErrInvalid
	}
	tunOptions := *options
	tunOptions.Name = kzTunName
	tunOptions.FileDescriptor = p.fd
	tunOptions.AutoRoute = false
	tunOptions.StrictRoute = false
	tunOptions.GSO = false
	if tunOptions.MTU == 0 {
		tunOptions.MTU = 1400
	}
	tunInterface, err := singtun.New(tunOptions)
	if err != nil {
		return nil, err
	}
	p.fd = 0
	return tunInterface, nil
}

func (p *kzPlatform) ProcessPlatformOptions(options option.TunPlatformOptions) error {
	return nil
}
func (p *kzPlatform) UsePlatformDefaultInterfaceMonitor() bool { return false }
func (p *kzPlatform) CreateDefaultInterfaceMonitor(logger logger.Logger) singtun.DefaultInterfaceMonitor {
	return nil
}
func (p *kzPlatform) UsePlatformNetworkInterfaces() bool { return false }
func (p *kzPlatform) NetworkInterfaces() ([]adapter.NetworkInterface, error) {
	return nil, os.ErrInvalid
}
func (p *kzPlatform) UnderNetworkExtension() bool         { return false }
func (p *kzPlatform) NetworkExtensionIncludeAllNetworks() bool { return false }
func (p *kzPlatform) ClearDNSCache()                      {}
func (p *kzPlatform) RequestPermissionForWIFIState() error { return nil }
func (p *kzPlatform) UsePlatformWIFIMonitor() bool        { return false }
func (p *kzPlatform) ReadWIFIState(ctx context.Context) adapter.WIFIState {
	return adapter.WIFIState{}
}
func (p *kzPlatform) UsePlatformConnectionOwnerFinder() bool { return false }
func (p *kzPlatform) FindConnectionOwner(request *adapter.FindConnectionOwnerRequest) (*adapter.ConnectionOwner, error) {
	return nil, os.ErrInvalid
}
func (p *kzPlatform) UsePlatformNotification() bool { return false }
func (p *kzPlatform) SendNotification(notification *adapter.Notification) error {
	return nil
}
func (p *kzPlatform) CancelNotification(identifier string, typeID int32) error { return nil }
func (p *kzPlatform) MyInterfaceAddress() []netip.Addr                         { return nil }
func (p *kzPlatform) UsePlatformNeighborResolver() bool                        { return false }
func (p *kzPlatform) StartNeighborMonitor(listener adapter.NeighborUpdateListener) error {
	return os.ErrInvalid
}
func (p *kzPlatform) CloseNeighborMonitor(listener adapter.NeighborUpdateListener) error {
	return nil
}
func (p *kzPlatform) UsePlatformShell() bool     { return false }
func (p *kzPlatform) CheckPlatformShell() error  { return nil }
func (p *kzPlatform) OpenShellSession(user *adapter.PlatformUser, command string, env []string, term string, rows int32, cols int32) (adapter.ShellSession, error) {
	return nil, os.ErrInvalid
}
func (p *kzPlatform) LookupSFTPServer() (string, error)    { return "", os.ErrInvalid }
func (p *kzPlatform) ReadSystemSSHHostKey() ([]byte, error) { return nil, os.ErrInvalid }
func (p *kzPlatform) TailscaleHostname() string            { return "" }
func (p *kzPlatform) UsePlatformBridge() bool              { return false }
func (p *kzPlatform) CreateBridge(options adapter.BridgeOptions) (adapter.BridgeSession, error) {
	return nil, os.ErrInvalid
}
func (p *kzPlatform) LookupUser(username string) (*adapter.PlatformUser, error) {
	return nil, os.ErrInvalid
}
func (p *kzPlatform) UsePlatformLocalDNSTransport() bool { return false }
func (p *kzPlatform) LocalDNSTransport() sbdns.TransportConstructorFunc[option.LocalDNSServerOptions] {
	return nil
}

type kzSession struct {
	ctx      context.Context
	cancel   context.CancelFunc
	done     chan struct{}
	mu       sync.Mutex
	status   publicStatus
	platform *kzPlatform
	inst     *box.Box
	tx       int64
	rx       int64
}

var kzMu sync.Mutex
var currentKZ *kzSession

func prepareKZConfig(raw string) (string, string, error) {
	var doc map[string]any
	if err := json.Unmarshal([]byte(raw), &doc); err != nil {
		return "", "", errors.New("invalid_json")
	}
	inbounds, ok := doc["inbounds"].([]any)
	if !ok || len(inbounds) == 0 {
		return "", "", errors.New("missing_tun_inbound")
	}
	foundTun := false
	for _, entry := range inbounds {
		inbound, isMap := entry.(map[string]any)
		if !isMap {
			continue
		}
		if typ, _ := inbound["type"].(string); typ == "tun" {
			foundTun = true
			// Android VpnService owns routing, interface naming, and DNS servers.
			// Forcing the gVisor userspace TCP/UDP stack ensures packets on the
			// unprivileged VpnService fd are accepted cleanly across Android 11-15.
			delete(inbound, "dns_mode")
			delete(inbound, "dns_address")
			delete(inbound, "auto_route")
			delete(inbound, "strict_route")
			delete(inbound, "interface_name")
			inbound["stack"] = "gvisor"
			if mtu, hasMtu := inbound["mtu"].(float64); !hasMtu || mtu <= 0 {
				inbound["mtu"] = 1400
			}
		}
	}
	if !foundTun {
		return "", "", errors.New("missing_tun_inbound")
	}

	// Ensure DNS servers exist so imported minimal/Windows profiles never fail DNS resolution.
	dnsCfg, _ := doc["dns"].(map[string]any)
	if dnsCfg == nil {
		dnsCfg = map[string]any{}
		doc["dns"] = dnsCfg
	}
	servers, _ := dnsCfg["servers"].([]any)
	if len(servers) == 0 {
		dnsCfg["servers"] = []any{
			map[string]any{
				"type":        "https",
				"tag":         "remote-dns",
				"server":      "1.1.1.1",
				"server_port": 443,
				"path":        "/dns-query",
				"tls": map[string]any{
					"enabled":     true,
					"server_name": "cloudflare-dns.com",
				},
				"detour": "proxy",
			},
		}
		dnsCfg["final"] = "remote-dns"
		dnsCfg["strategy"] = "ipv4_only"
	}

	if route, ok := doc["route"].(map[string]any); ok {
		delete(route, "auto_detect_interface")
		delete(route, "default_interface")
		delete(route, "default_network_strategy")
		delete(route, "default_mark")
		if rules, hasRules := route["rules"].([]any); hasRules {
			hasSniff := false
			for i, item := range rules {
				rule, isRule := item.(map[string]any)
				if !isRule {
					continue
				}
				if action, _ := rule["action"].(string); action == "sniff" {
					hasSniff = true
				}
				if proto, _ := rule["protocol"].(string); proto == "dns" {
					// Legacy profiles may route DNS to direct/dns-out; convert to hijack-dns
					// so sing-box answers tunneled DNS queries inside the gVisor stack.
					if action, _ := rule["action"].(string); action == "" {
						rules[i] = map[string]any{"protocol": "dns", "action": "hijack-dns"}
					}
				}
			}
			if !hasSniff {
				route["rules"] = append([]any{map[string]any{"action": "sniff"}}, rules...)
			}
		}
	}
	listener, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		return "", "", err
	}
	port := listener.Addr().(*net.TCPAddr).Port
	listener.Close()
	controller := fmt.Sprintf("127.0.0.1:%d", port)
	exp, _ := doc["experimental"].(map[string]any)
	if exp == nil {
		exp = map[string]any{}
		doc["experimental"] = exp
	}
	clash, _ := exp["clash_api"].(map[string]any)
	if clash == nil {
		clash = map[string]any{}
		exp["clash_api"] = clash
	}
	if existing, ok := clash["external_controller"].(string); !ok || existing == "" {
		clash["external_controller"] = controller
	}
	out, err := json.Marshal(doc)
	if err != nil {
		return "", "", err
	}
	return string(out), "http://" + controller + "/traffic", nil
}

func parseKZOptions(cfgText string) (option.Options, error) {
	ctx := include.Context(context.Background())
	return singjson.UnmarshalExtendedContext[option.Options](ctx, []byte(cfgText))
}

func validateKZ(raw string) error {
	cfg, _, err := prepareKZConfig(raw)
	if err != nil {
		return err
	}
	_, err = parseKZOptions(cfg)
	return err
}

func startKZ(fd int, raw string) int {
	if fd < 0 {
		return 1
	}
	cfg, clashURL, err := prepareKZConfig(raw)
	if err != nil {
		unix.Close(fd)
		return 1
	}
	opts, err := parseKZOptions(cfg)
	if err != nil {
		unix.Close(fd)
		return 1
	}
	kzMu.Lock()
	if currentKZ != nil {
		select {
		case <-currentKZ.done:
		default:
			kzMu.Unlock()
			unix.Close(fd)
			return 1
		}
	}
	ctx, cancel := context.WithCancel(context.Background())
	s := &kzSession{
		ctx:      ctx,
		cancel:   cancel,
		done:     make(chan struct{}),
		status:   publicStatus{State: "connecting", HandshakeAge: -1, Mode: "KZ"},
		platform: &kzPlatform{fd: fd},
	}
	currentKZ = s
	kzMu.Unlock()
	go s.run(opts, clashURL)
	return 0
}

func (s *kzSession) run(opts option.Options, clashURL string) {
	defer close(s.done)
	defer func() {
		if s.inst != nil {
			s.inst.Close()
		}
		if s.platform.fd > 0 {
			unix.Close(s.platform.fd)
			s.platform.fd = 0
		}
		s.mu.Lock()
		s.inst = nil
		if s.status.State != "error" {
			s.status.State = "idle"
		}
		s.mu.Unlock()
	}()
	ctx := include.Context(s.ctx)
	ctx = service.ContextWith[adapter.PlatformInterface](ctx, s.platform)
	instance, err := box.New(box.Options{Context: ctx, Options: opts})
	if err != nil {
		logNativeError("box.New: " + err.Error())
		s.setState("error", "kz_config_failed")
		return
	}
	if err := instance.Start(); err != nil {
		logNativeError("box.Start: " + err.Error())
		s.setState("error", "kz_start_failed")
		return
	}
	s.mu.Lock()
	s.inst = instance
	s.status.State = "connected"
	s.mu.Unlock()
	if clashURL != "" {
		go s.readTraffic(clashURL)
	}
	<-s.ctx.Done()
}

func (s *kzSession) setState(state, code string) {
	s.mu.Lock()
	s.status.State, s.status.Code = state, code
	s.mu.Unlock()
}

func (s *kzSession) readTraffic(url string) {
	transport := &http.Transport{DisableKeepAlives: false, MaxIdleConns: 2, IdleConnTimeout: 30 * time.Second}
	defer transport.CloseIdleConnections()
	client := &http.Client{Timeout: 0, Transport: transport}
	for {
		if s.ctx.Err() != nil {
			return
		}
		req, err := http.NewRequestWithContext(s.ctx, http.MethodGet, url, nil)
		if err != nil {
			return
		}
		resp, err := client.Do(req)
		if err != nil {
			if !s.sleep(700 * time.Millisecond) {
				return
			}
			continue
		}
		if resp.StatusCode != http.StatusOK {
			resp.Body.Close()
			if !s.sleep(700 * time.Millisecond) {
				return
			}
			continue
		}
		decoder := json.NewDecoder(resp.Body)
		for {
			var sample struct {
				Up   int64 `json:"up"`
				Down int64 `json:"down"`
			}
			if err := decoder.Decode(&sample); err != nil {
				break
			}
			s.mu.Lock()
			s.tx += sample.Up
			s.rx += sample.Down
			s.mu.Unlock()
		}
		resp.Body.Close()
		if !s.sleep(300 * time.Millisecond) {
			return
		}
	}
}

func (s *kzSession) sleep(d time.Duration) bool {
	select {
	case <-s.ctx.Done():
		return false
	case <-time.After(d):
		return true
	}
}

func stopKZ() {
	kzMu.Lock()
	s := currentKZ
	kzMu.Unlock()
	if s == nil {
		return
	}
	s.cancel()
	<-s.done
	kzMu.Lock()
	if currentKZ == s {
		currentKZ = nil
	}
	kzMu.Unlock()
}

func kzStatusJSON() (string, bool) {
	kzMu.Lock()
	s := currentKZ
	kzMu.Unlock()
	if s == nil {
		return "", false
	}
	s.mu.Lock()
	status := s.status
	status.TxBytes = s.tx
	status.RxBytes = s.rx
	if status.Mode == "" {
		status.Mode = "KZ"
	}
	s.mu.Unlock()
	raw, _ := json.Marshal(status)
	return string(raw), true
}
