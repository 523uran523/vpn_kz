// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"context"
	"encoding/binary"
	"errors"
	"net"
	"sync"
	"sync/atomic"
	"time"

	"github.com/cacggghp/vk-turn-proxy/pkg/proxy"
)

type packetTransport interface {
	Start() error
	WaitBootstrap(time.Duration) error
	SendPacket([]byte) error
	ReceivePacketUntil(<-chan struct{}, []byte) (int, error)
	GetStats() proxy.Stats
	StopWithTimeout(time.Duration)
}

type counters struct {
	tx       atomic.Uint64
	rx       atomic.Uint64
	rejected atomic.Uint64
}

func allowedSender(addr *net.UDPAddr) bool {
	return addr != nil && addr.Port == 19091 && addr.Zone == "" && addr.IP.Equal(net.IPv4(127, 0, 0, 1))
}

// Only encrypted WireGuard protocol packets, never application plaintext.
func wireGuardPacket(b []byte) bool {
	if len(b) < 4 {
		return false
	}
	switch binary.LittleEndian.Uint32(b[:4]) {
	case 1:
		return len(b) == 148
	case 2:
		return len(b) == 92
	case 3:
		return len(b) == 64
	case 4:
		return len(b) >= 32 && len(b)%16 == 0
	default:
		return false
	}
}

func forwardLocal(p packetTransport, addr *net.UDPAddr, packet []byte, count *counters) error {
	if !allowedSender(addr) || !wireGuardPacket(packet) {
		count.rejected.Add(1)
		return nil
	}
	if err := p.SendPacket(packet); err != nil {
		return errors.New("transport_send_failed")
	}
	count.tx.Add(uint64(len(packet)))
	return nil
}

func startPacketLoops(ctx context.Context, udp *net.UDPConn, p packetTransport, count *counters) (<-chan error, *sync.WaitGroup) {
	results := make(chan error, 2)
	wg := &sync.WaitGroup{}
	wg.Add(2)
	go func() {
		defer wg.Done()
		buf := make([]byte, 65535)
		for {
			n, addr, err := udp.ReadFromUDP(buf)
			if err != nil {
				results <- errors.New("local_receive_failed")
				return
			}
			if ctx.Err() != nil {
				results <- nil
				return
			}
			if err := forwardLocal(p, addr, buf[:n], count); err != nil {
				results <- err
				return
			}
		}
	}()
	go func() {
		defer wg.Done()
		buf := make([]byte, 65535)
		peer := &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 19091}
		for {
			n, err := p.ReceivePacketUntil(ctx.Done(), buf)
			if err != nil {
				results <- errors.New("transport_receive_failed")
				return
			}
			if n < 0 || n > len(buf) || !wireGuardPacket(buf[:n]) {
				count.rejected.Add(1)
				continue
			}
			if _, err := udp.WriteToUDP(buf[:n], peer); err != nil {
				results <- errors.New("local_send_failed")
				return
			}
			count.rx.Add(uint64(n))
		}
	}()
	return results, wg
}

func newTransport(c config) packetTransport {
	proxy.SetVKCookieAuth(false, "", nil)
	return proxy.NewProxy(transportConfig(c))
}

func transportConfig(c config) proxy.Config {
	pc := proxy.Config{
		PeerAddr: c.Server, VKLink: c.VKCallURL, UseSrtp: true,
		UseDTLS: true, UseUDP: c.UseUDP, NumConns: c.NumConns,
		SRTPWriteTimeout: 2 * time.Second,
		DisableAutoCaptcha: true, CredCachePath: "", CredPoolSize: 1, GOMAXPROCS: -1,
	}
	if c.CredentialMode == "manual-file" {
		pc.CredentialFetcher = func(ctx context.Context, _ int) (*proxy.TURNCreds, error) {
			if err := ctx.Err(); err != nil {
				return nil, err
			}
			creds, err := loadManualCredentials(c.CredentialsFile, time.Now())
			if err != nil {
				return nil, &proxy.ManualAuthenticationRequiredError{Reason: "manual credentials need renewal"}
			}
			return creds, nil
		}
	}
	return pc
}

func runTransport(ctx context.Context, c config, emit func(event), makeTransport func(config) packetTransport) int {
	udp, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 19090})
	if err != nil {
		emit(event{State: "error", Code: "loopback_port_unavailable"})
		return 3
	}
	defer udp.Close()
	p := makeTransport(c)
	defer p.StopWithTimeout(3 * time.Second)
	emit(event{State: "transport_starting"})
	boot := make(chan error, 1)
	go func() {
		if err := p.Start(); err != nil {
			boot <- err
			return
		}
		boot <- p.WaitBootstrap(30 * time.Second)
	}()
	timer := time.NewTimer(30 * time.Second)
	defer timer.Stop()
	select {
	case <-ctx.Done():
		emit(event{State: "stopped"})
		return 0
	case <-timer.C:
		emit(event{State: "error", Code: "bootstrap_timeout"})
		return 4
	case err := <-boot:
		if err != nil {
			var manual *proxy.ManualAuthenticationRequiredError
			code := "bootstrap_failed"
			if errors.As(err, &manual) {
				code = proxy.ManualBootstrapCode(err)
			}
			emit(event{State: "error", Code: code})
			return 4
		}
	}
	bridgeCtx, cancel := context.WithCancel(ctx)
	count := &counters{}
	results, wg := startPacketLoops(bridgeCtx, udp, p, count)
	defer func() {
		cancel()
		udp.Close()
		p.StopWithTimeout(3 * time.Second)
		wg.Wait()
	}()
	initialStats := p.GetStats()
	initialState := "transport_ready"
	if initialStats.ActiveConns == 0 {
		initialState = "transport_reconnecting"
	}
	emit(event{State: initialState, ActiveConns: initialStats.ActiveConns})
	tick := time.NewTicker(time.Second)
	defer tick.Stop()
	for {
		select {
		case <-ctx.Done():
			emit(event{State: "stopped", TxBytes: count.tx.Load(), RxBytes: count.rx.Load()})
			return 0
		case <-results:
			if ctx.Err() != nil {
				emit(event{State: "stopped"})
				return 0
			}
			emit(event{State: "error", Code: "packet_forwarding_failed"})
			return 5
		case <-tick.C:
			s := p.GetStats()
			if s.AuthError != "" || s.CaptchaImageURL != "" || s.CaptchaSID != "" {
				emit(event{State: "error", Code: "manual_authentication_required"})
				return 4
			}
			state := "transport_ready"
			if s.ActiveConns == 0 {
				state = "transport_reconnecting"
			}
			emit(event{State: state, ActiveConns: s.ActiveConns, TxBytes: count.tx.Load(), RxBytes: count.rx.Load(), RejectedPackets: count.rejected.Load(), WriteStalls: s.SRTPWriteStalls, Reconnects: s.Reconnects})
		}
	}
}
