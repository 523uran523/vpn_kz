//go:build darwin

// SPDX-License-Identifier: GPL-3.0-or-later
package main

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

type appleKZPlatform struct {
	networkManager adapter.NetworkManager
	fd             int
}

func (p *appleKZPlatform) Initialize(networkManager adapter.NetworkManager) error {
	p.networkManager = networkManager
	return nil
}

func (p *appleKZPlatform) UsePlatformAutoDetectInterfaceControl() bool { return false }
func (p *appleKZPlatform) AutoDetectInterfaceControl(fd int) error     { return nil }
func (p *appleKZPlatform) UsePlatformInterface() bool                  { return true }

func (p *appleKZPlatform) OpenInterface(options *singtun.Options, platformOptions option.TunPlatformOptions) (singtun.Tun, error) {
	if p.fd <= 0 {
		return nil, errors.New("apple_tun_fd_unavailable")
	}
	dupFd, err := unix.Dup(p.fd)
	if err != nil {
		return nil, err
	}
	if err := unix.SetNonblock(dupFd, true); err != nil {
		unix.Close(dupFd)
		return nil, err
	}
	tunOptions := *options
	tunOptions.FileDescriptor = dupFd
	tunOptions.AutoRoute = false
	tunOptions.StrictRoute = false
	tunOptions.GSO = false
	if tunOptions.MTU == 0 {
		tunOptions.MTU = 1400
	}
	tunInterface, err := singtun.New(tunOptions)
	if err != nil {
		unix.Close(dupFd)
		return nil, err
	}
	p.fd = -1
	return tunInterface, nil
}

func (p *appleKZPlatform) ProcessPlatformOptions(options option.TunPlatformOptions) error {
	return nil
}
func (p *appleKZPlatform) UsePlatformDefaultInterfaceMonitor() bool { return false }
func (p *appleKZPlatform) CreateDefaultInterfaceMonitor(logger logger.Logger) singtun.DefaultInterfaceMonitor {
	return nil
}
func (p *appleKZPlatform) UsePlatformNetworkInterfaces() bool { return false }
func (p *appleKZPlatform) NetworkInterfaces() ([]adapter.NetworkInterface, error) {
	return nil, os.ErrInvalid
}
func (p *appleKZPlatform) UnderNetworkExtension() bool                { return true }
func (p *appleKZPlatform) NetworkExtensionIncludeAllNetworks() bool   { return false }
func (p *appleKZPlatform) ClearDNSCache()                             {}
func (p *appleKZPlatform) RequestPermissionForWIFIState() error        { return nil }
func (p *appleKZPlatform) UsePlatformWIFIMonitor() bool               { return false }
func (p *appleKZPlatform) ReadWIFIState(ctx context.Context) adapter.WIFIState {
	return adapter.WIFIState{}
}
func (p *appleKZPlatform) UsePlatformConnectionOwnerFinder() bool { return false }
func (p *appleKZPlatform) FindConnectionOwner(request *adapter.FindConnectionOwnerRequest) (*adapter.ConnectionOwner, error) {
	return nil, os.ErrInvalid
}
func (p *appleKZPlatform) UsePlatformNotification() bool { return false }
func (p *appleKZPlatform) SendNotification(notification *adapter.Notification) error {
	return nil
}
func (p *appleKZPlatform) CancelNotification(identifier string, typeID int32) error { return nil }
func (p *appleKZPlatform) MyInterfaceAddress() []netip.Addr                         { return nil }
func (p *appleKZPlatform) UsePlatformNeighborResolver() bool                        { return false }
func (p *appleKZPlatform) StartNeighborMonitor(listener adapter.NeighborUpdateListener) error {
	return os.ErrInvalid
}
func (p *appleKZPlatform) CloseNeighborMonitor(listener adapter.NeighborUpdateListener) error {
	return nil
}
func (p *appleKZPlatform) UsePlatformShell() bool    { return false }
func (p *appleKZPlatform) CheckPlatformShell() error { return nil }
func (p *appleKZPlatform) OpenShellSession(user *adapter.PlatformUser, command string, env []string, term string, rows int32, cols int32) (adapter.ShellSession, error) {
	return nil, os.ErrInvalid
}
func (p *appleKZPlatform) LookupSFTPServer() (string, error)    { return "", os.ErrInvalid }
func (p *appleKZPlatform) ReadSystemSSHHostKey() ([]byte, error) { return nil, os.ErrInvalid }
func (p *appleKZPlatform) TailscaleHostname() string            { return "" }
func (p *appleKZPlatform) UsePlatformBridge() bool              { return false }
func (p *appleKZPlatform) CreateBridge(options adapter.BridgeOptions) (adapter.BridgeSession, error) {
	return nil, os.ErrInvalid
}
func (p *appleKZPlatform) LookupUser(username string) (*adapter.PlatformUser, error) {
	return nil, os.ErrInvalid
}
func (p *appleKZPlatform) UsePlatformLocalDNSTransport() bool { return false }
func (p *appleKZPlatform) LocalDNSTransport() sbdns.TransportConstructorFunc[option.LocalDNSServerOptions] {
	return nil
}

type kzAppleSession struct {
	ctx      context.Context
	cancel   context.CancelFunc
	done     chan struct{}
	mu       sync.Mutex
	status   publicStatus
	platform *appleKZPlatform
	inst     *box.Box
	tx       int64
	rx       int64
}

var kzAppleMu sync.Mutex
var currentKZApple *kzAppleSession

func prepareKZConfigApple(raw string) (string, string, error) {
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
			// Apple NetworkExtension owns utun routes, interface naming, and DNS servers.
			// Use gVisor stack and remove desktop/legacy fields rejected by sing-box 1.14+.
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

func parseKZOptionsApple(cfgText string) (option.Options, error) {
	ctx := include.Context(context.Background())
	return singjson.UnmarshalExtendedContext[option.Options](ctx, []byte(cfgText))
}

func validateKZ(raw string) error {
	if raw == "" {
		return errors.New("empty_config")
	}
	cfg, _, err := prepareKZConfigApple(raw)
	if err != nil {
		return err
	}
	_, err = parseKZOptionsApple(cfg)
	return err
}

func startKZApple(fd int, raw string) int {
	if fd <= 0 {
		fd = findAppleUtunFd()
	}
	if fd <= 0 {
		return 1
	}
	cfg, clashURL, err := prepareKZConfigApple(raw)
	if err != nil {
		return 1
	}
	opts, err := parseKZOptionsApple(cfg)
	if err != nil {
		return 1
	}
	kzAppleMu.Lock()
	if currentKZApple != nil {
		select {
		case <-currentKZApple.done:
		default:
			kzAppleMu.Unlock()
			return 1
		}
	}
	ctx, cancel := context.WithCancel(context.Background())
	s := &kzAppleSession{
		ctx:      ctx,
		cancel:   cancel,
		done:     make(chan struct{}),
		status:   publicStatus{State: "connecting", HandshakeAge: -1, Mode: "KZ"},
		platform: &appleKZPlatform{fd: fd},
	}
	currentKZApple = s
	kzAppleMu.Unlock()
	go s.run(opts, clashURL)
	return 0
}

func (s *kzAppleSession) run(opts option.Options, clashURL string) {
	defer close(s.done)
	defer func() {
		if s.inst != nil {
			s.inst.Close()
		}
		if s.platform != nil {
			s.platform.fd = -1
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
		s.setState("error", "kz_config_failed")
		return
	}
	if err := instance.Start(); err != nil {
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

func (s *kzAppleSession) setState(state, code string) {
	s.mu.Lock()
	s.status.State, s.status.Code = state, code
	s.mu.Unlock()
}

func (s *kzAppleSession) readTraffic(url string) {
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

func (s *kzAppleSession) sleep(d time.Duration) bool {
	select {
	case <-s.ctx.Done():
		return false
	case <-time.After(d):
		return true
	}
}

func stopKZApple() {
	kzAppleMu.Lock()
	s := currentKZApple
	kzAppleMu.Unlock()
	if s == nil {
		return
	}
	s.cancel()
	<-s.done
	kzAppleMu.Lock()
	if currentKZApple == s {
		currentKZApple = nil
	}
	kzAppleMu.Unlock()
}

func kzStatusAppleJSON() (string, bool) {
	kzAppleMu.Lock()
	s := currentKZApple
	kzAppleMu.Unlock()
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
