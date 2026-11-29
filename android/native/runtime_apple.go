//go:build darwin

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
	"os"
	"runtime/debug"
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

type applePacketTun struct {
	mtu    int
	inCh   chan []byte
	events chan tun.Event
	done   chan struct{}
	once   sync.Once
}

func newApplePacketTun(mtu int) *applePacketTun {
	if mtu <= 0 {
		mtu = 1280
	}
	t := &applePacketTun{
		mtu:    mtu,
		inCh:   make(chan []byte, 512),
		events: make(chan tun.Event, 2),
		done:   make(chan struct{}),
	}
	t.events <- tun.EventUp
	return t
}

func (t *applePacketTun) File() *os.File        { return nil }
func (t *applePacketTun) MTU() (int, error)     { return t.mtu, nil }
func (t *applePacketTun) Name() (string, error) { return "utun-ios", nil }
func (t *applePacketTun) Events() <-chan tun.Event {
	return t.events
}
func (t *applePacketTun) BatchSize() int { return 1 }

func (t *applePacketTun) Read(bufs [][]byte, sizes []int, offset int) (int, error) {
	select {
	case <-t.done:
		return 0, os.ErrClosed
	case pkt, ok := <-t.inCh:
		if !ok {
			return 0, os.ErrClosed
		}
		if len(bufs) == 0 || len(sizes) == 0 || len(bufs[0]) <= offset {
			return 0, errors.New("short_buffer")
		}
		n := copy(bufs[0][offset:], pkt)
		sizes[0] = n
		return 1, nil
	}
}

func (t *applePacketTun) Write(bufs [][]byte, offset int) (int, error) {
	select {
	case <-t.done:
		return 0, os.ErrClosed
	default:
	}
	written := 0
	for _, buf := range bufs {
		if len(buf) <= offset {
			continue
		}
		pkt := buf[offset:]
		if len(pkt) < 1 {
			continue
		}
		ver := pkt[0] >> 4
		family := int32(unix.AF_INET)
		if ver == 6 {
			family = int32(unix.AF_INET6)
		}
		emitPacketToApple(pkt, family)
		written++
	}
	return written, nil
}

func (t *applePacketTun) Close() error {
	t.once.Do(func() {
		close(t.done)
		close(t.events)
	})
	return nil
}

var packetTunMu sync.Mutex
var activePacketTun *applePacketTun

func pushApplePacket(pkt []byte) {
	packetTunMu.Lock()
	t := activePacketTun
	packetTunMu.Unlock()
	if t == nil || len(pkt) == 0 {
		return
	}
	select {
	case <-t.done:
	case t.inCh <- pkt:
	default:
	}
}

type appleSession struct {
	ctx    context.Context
	cancel context.CancelFunc
	done   chan struct{}
	mu     sync.Mutex
	proxy  *proxy.Proxy
	wg     *device.Device
	status publicStatus
	mode   string
}

var runtimeAppleMu sync.Mutex
var currentApple *appleSession

func init() {
	log.SetOutput(io.Discard)
	// Keep Go heap comfortably inside the 50 MB iOS NetworkExtension Jetsam budget.
	debug.SetMemoryLimit(24 << 20)
}

func main() {}

func startTunnelIos(fd int, raw string, mode string) int {
	stopTunnelIos()
	if strings.EqualFold(strings.TrimSpace(mode), "KZ") {
		return startKZApple(fd, raw)
	}
	p, err := parseProfile(raw)
	if err != nil {
		return 1
	}
	runtimeAppleMu.Lock()
	defer runtimeAppleMu.Unlock()
	if currentApple != nil {
		select {
		case <-currentApple.done:
		default:
			return 1
		}
	}
	ctx, cancel := context.WithCancel(context.Background())
	s := &appleSession{
		ctx:    ctx,
		cancel: cancel,
		done:   make(chan struct{}),
		status: publicStatus{State: "connecting", HandshakeAge: -1, Mode: "VK"},
		mode:   "VK",
	}
	currentApple = s
	go s.run(fd, p)
	return 0
}

func (s *appleSession) setState(state, code string) {
	s.mu.Lock()
	s.status.State, s.status.Code = state, code
	s.mu.Unlock()
}

func (s *appleSession) run(fd int, cfg profile) {
	defer close(s.done)
	var t tun.Device
	var packetTun *applePacketTun
	var d *device.Device
	var p *proxy.Proxy
	defer func() {
		// Stop proxy BEFORE closing WireGuard device to prevent deadlock on TUN I/O.
		if p != nil {
			p.StopWithTimeout(2 * time.Second)
		}
		if packetTun != nil {
			packetTunMu.Lock()
			if activePacketTun == packetTun {
				activePacketTun = nil
			}
			packetTunMu.Unlock()
		}
		if d != nil {
			d.Close()
		} else if t != nil {
			t.Close()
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
	p = proxy.NewProxy(proxy.Config{
		PeerAddr:           cfg.Server,
		VKLink:             cfg.VKCallURL,
		UseSrtp:            true,
		UseDTLS:            true,
		UseUDP:             false,
		NumConns:           4,
		SRTPWriteTimeout:   2 * time.Second,
		DisableAutoCaptcha: true,
		CredCachePath:      "",
		CredPoolSize:       1,
		GOMAXPROCS:         2,
	})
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

	if fd > 0 {
		dupFd, dupErr := unix.Dup(fd)
		if dupErr == nil && unix.SetNonblock(dupFd, true) == nil {
			t, dupErr = tun.CreateTUNFromFile(os.NewFile(uintptr(dupFd), "utun"), cfg.MTU)
			if dupErr != nil {
				unix.Close(dupFd)
				t = nil
			}
		} else if dupFd > 0 {
			unix.Close(dupFd)
		}
	}
	if t == nil {
		packetTun = newApplePacketTun(cfg.MTU)
		packetTunMu.Lock()
		activePacketTun = packetTun
		packetTunMu.Unlock()
		t = packetTun
	}

	logger := &device.Logger{Verbosef: func(string, ...any) {}, Errorf: func(string, ...any) {}}
	d = device.NewDevice(t, turnbind.NewTURNBind(p), logger)
	s.mu.Lock()
	s.wg = d
	s.mu.Unlock()

	priv, _ := base64.StdEncoding.DecodeString(cfg.PrivateKey)
	peer, _ := base64.StdEncoding.DecodeString(cfg.PeerPublicKey)
	ipc := "private_key=" + hex.EncodeToString(priv) +
		"\nreplace_peers=true\npublic_key=" + hex.EncodeToString(peer) +
		"\nendpoint=127.0.0.1:19090\nreplace_allowed_ips=true\nallowed_ip=0.0.0.0/0\npersistent_keepalive_interval=25\n"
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
			hs, txBytes, rxBytes := parseAppleIpcMetrics(ipc)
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
			s.status = publicStatus{
				State:             state,
				ActiveConnections: ps.ActiveConns,
				TxBytes:           txBytes,
				RxBytes:           rxBytes,
				HandshakeAge:      age,
				Mode:              "VK",
			}
			s.mu.Unlock()
		}
	}
}

func parseAppleIpcMetrics(ipc string) (hs, tx, rx int64) {
	for len(ipc) > 0 {
		nl := strings.IndexByte(ipc, '\n')
		var line string
		if nl >= 0 {
			line = ipc[:nl]
			ipc = ipc[nl+1:]
		} else {
			line = ipc
			ipc = ""
		}
		eq := strings.IndexByte(line, '=')
		if eq <= 0 {
			continue
		}
		key, val := line[:eq], line[eq+1:]
		switch key {
		case "last_handshake_time_sec":
			hs, _ = strconv.ParseInt(val, 10, 64)
		case "tx_bytes":
			tx, _ = strconv.ParseInt(val, 10, 64)
		case "rx_bytes":
			rx, _ = strconv.ParseInt(val, 10, 64)
		}
	}
	return hs, tx, rx
}

func stopTunnelIos() {
	stopKZApple()
	runtimeAppleMu.Lock()
	s := currentApple
	runtimeAppleMu.Unlock()
	if s == nil {
		return
	}
	s.cancel()
	<-s.done
	runtimeAppleMu.Lock()
	if currentApple == s {
		currentApple = nil
	}
	runtimeAppleMu.Unlock()
}

func tunnelStatusIos() string {
	if kz, ok := kzStatusAppleJSON(); ok {
		return kz
	}
	runtimeAppleMu.Lock()
	s := currentApple
	runtimeAppleMu.Unlock()
	status := publicStatus{State: "idle", HandshakeAge: -1}
	if s != nil {
		s.mu.Lock()
		status = s.status
		s.mu.Unlock()
	}
	raw, _ := json.Marshal(status)
	return string(raw)
}

func pathChangedIos() {
	runtimeAppleMu.Lock()
	s := currentApple
	runtimeAppleMu.Unlock()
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
