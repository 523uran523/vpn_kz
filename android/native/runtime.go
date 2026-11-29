//go:build android

// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"context"
	"encoding/base64"
	"encoding/hex"
	"encoding/json"
	"errors"
	"io"
	"log"
	"strconv"
	"strings"
	"sync"
	"time"

	"github.com/cacggghp/vk-turn-proxy/pkg/proxy"
	"github.com/cacggghp/vk-turn-proxy/pkg/turnbind"
	"golang.org/x/sys/unix"
	"golang.zx2c4.com/wireguard/device"
	"golang.zx2c4.com/wireguard/tun"
)

type publicStatus struct {
	State             string `json:"state"`
	Code              string `json:"code,omitempty"`
	ActiveConnections int32  `json:"active_connections"`
	TxBytes           int64  `json:"tx_bytes"`
	RxBytes           int64  `json:"rx_bytes"`
	HandshakeAge      int64  `json:"handshake_age_seconds"`
	Mode              string `json:"mode,omitempty"`
}

type session struct {
	ctx    context.Context
	cancel context.CancelFunc
	done   chan struct{}
	mu     sync.Mutex
	proxy  *proxy.Proxy
	wg     *device.Device
	status publicStatus
	mode   string
}

var runtimeMu sync.Mutex
var current *session

func init() { log.SetOutput(io.Discard) }
func main() {}

func startTunnel(fd int, raw string, mode string) int {
	if strings.EqualFold(strings.TrimSpace(mode), "KZ") {
		stopVKOnly()
		return startKZ(fd, raw)
	}
	stopKZ()
	p, err := parseProfile(raw)
	if err != nil {
		unix.Close(fd)
		return 1
	}
	runtimeMu.Lock()
	defer runtimeMu.Unlock()
	if current != nil {
		select {
		case <-current.done:
		default:
			unix.Close(fd)
			return 1
		}
	}
	ctx, cancel := context.WithCancel(context.Background())
	s := &session{ctx: ctx, cancel: cancel, done: make(chan struct{}), status: publicStatus{State: "connecting", HandshakeAge: -1, Mode: mode}, mode: mode}
	current = s
	go s.run(fd, p)
	return 0
}

func (s *session) setState(state, code string) {
	s.mu.Lock()
	s.status.State, s.status.Code = state, code
	s.mu.Unlock()
}

func (s *session) run(fd int, cfg profile) {
	defer close(s.done)
	var t tun.Device
	var d *device.Device
	var p *proxy.Proxy
	ownsFD := true
	defer func() {
		if p != nil {
			p.StopWithTimeout(3 * time.Second)
		}
		if d != nil {
			d.Close()
		} else if t != nil {
			t.Close()
		} else if ownsFD {
			unix.Close(fd)
		}
		s.mu.Lock()
		s.proxy, s.wg = nil, nil
		if s.status.State != "error" {
			s.status.State = "idle"
		}
		s.status.ActiveConnections = 0
		s.mu.Unlock()
	}()
	proxy.SetVKCookieAuth(false, "", nil)
	p = proxy.NewProxy(proxy.Config{PeerAddr: cfg.Server, VKLink: cfg.VKCallURL, UseSrtp: true, UseDTLS: true, UseUDP: false, NumConns: 4, SRTPWriteTimeout: 2 * time.Second, DisableAutoCaptcha: true, CredCachePath: "", CredPoolSize: 1, GOMAXPROCS: 2})
	s.mu.Lock()
	s.proxy = p
	s.mu.Unlock()
	boot := make(chan error, 1)
	go func() {
		if err := p.Start(); err != nil {
			boot <- err
			return
		}
		boot <- p.WaitBootstrap(40 * time.Second)
	}()
	select {
	case <-s.ctx.Done():
		return
	case <-time.After(45 * time.Second):
		s.setState("error", "bootstrap_timeout")
		return
	case err := <-boot:
		if err != nil {
			var manual *proxy.ManualAuthenticationRequiredError
			if errors.As(err, &manual) {
				s.setState("error", "manual_authentication_required")
			} else {
				s.setState("error", "bootstrap_failed")
			}
			return
		}
	}
	if s.ctx.Err() != nil {
		return
	}
	t, _, err := tun.CreateUnmonitoredTUNFromFD(fd)
	if err != nil {
		s.setState("error", "tun_failed")
		return
	}
	ownsFD = false
	logger := &device.Logger{Verbosef: func(string, ...any) {}, Errorf: func(string, ...any) {}}
	d = device.NewDevice(t, turnbind.NewTURNBind(p), logger)
	s.mu.Lock()
	s.wg = d
	s.mu.Unlock()
	priv, _ := base64.StdEncoding.DecodeString(cfg.PrivateKey)
	peer, _ := base64.StdEncoding.DecodeString(cfg.PeerPublicKey)
	ipc := "private_key=" + hex.EncodeToString(priv) + "\nreplace_peers=true\npublic_key=" + hex.EncodeToString(peer) + "\nendpoint=127.0.0.1:19090\nreplace_allowed_ips=true\nallowed_ip=0.0.0.0/0\npersistent_keepalive_interval=25\n"
	if d.IpcSet(ipc) != nil || d.Up() != nil {
		s.setState("error", "wireguard_failed")
		return
	}
	tick := time.NewTicker(time.Second)
	defer tick.Stop()
	started := time.Now()
	seenHandshake := false
	for {
		select {
		case <-s.ctx.Done():
			return
		case <-tick.C:
			ps := p.GetStats()
			if ps.AuthError != "" || ps.CaptchaSID != "" || ps.CaptchaImageURL != "" {
				s.setState("error", "manual_authentication_required")
				return
			}
			ipc, err := d.IpcGet()
			if err != nil {
				s.setState("error", "wireguard_failed")
				return
			}
			hs, txB, rxB := parseIpcMetrics(ipc)
			age := int64(-1)
			if hs > 0 {
				seenHandshake = true
				age = time.Now().Unix() - hs
			}
			state := "connecting"
			if seenHandshake && ps.ActiveConns > 0 && age >= 0 && age < 180 {
				state = "connected"
			} else if seenHandshake {
				state = "reconnecting"
			}
			if !seenHandshake && time.Since(started) > 60*time.Second {
				s.setState("error", "handshake_timeout")
				return
			}
			s.mu.Lock()
			s.status = publicStatus{State: state, ActiveConnections: ps.ActiveConns, TxBytes: txB, RxBytes: rxB, HandshakeAge: age}
			s.mu.Unlock()
		}
	}
}

func parseIpcMetrics(ipc string) (lastHandshake, txBytes, rxBytes int64) {
	rest := ipc
	for len(rest) > 0 {
		line := rest
		if nl := strings.IndexByte(rest, '\n'); nl >= 0 {
			line = rest[:nl]
			rest = rest[nl+1:]
		} else {
			rest = ""
		}
		eq := strings.IndexByte(line, '=')
		if eq <= 0 {
			continue
		}
		k, v := line[:eq], line[eq+1:]
		switch k {
		case "last_handshake_time_sec":
			lastHandshake, _ = strconv.ParseInt(v, 10, 64)
		case "tx_bytes":
			txBytes, _ = strconv.ParseInt(v, 10, 64)
		case "rx_bytes":
			rxBytes, _ = strconv.ParseInt(v, 10, 64)
		}
	}
	return lastHandshake, txBytes, rxBytes
}

func stopVKOnly() {
	runtimeMu.Lock()
	s := current
	runtimeMu.Unlock()
	if s == nil {
		return
	}
	s.cancel()
	<-s.done
}

func stopTunnel() {
	stopKZ()
	stopVKOnly()
}

func tunnelStatus() string {
	if kz, ok := kzStatusJSON(); ok {
		return kz
	}
	runtimeMu.Lock()
	s := current
	runtimeMu.Unlock()
	status := publicStatus{State: "idle", HandshakeAge: -1}
	if s != nil {
		s.mu.Lock()
		status = s.status
		s.mu.Unlock()
	}
	raw, _ := json.Marshal(status)
	return string(raw)
}

func pathChanged() {
	runtimeMu.Lock()
	s := current
	runtimeMu.Unlock()
	if s == nil {
		return
	}
	s.mu.Lock()
	p := s.proxy
	s.mu.Unlock()
	if p != nil && s.ctx.Err() == nil {
		go p.OnPathChange()
	}
}
