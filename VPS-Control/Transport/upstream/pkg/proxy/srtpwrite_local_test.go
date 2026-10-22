package proxy

import (
	"errors"
	"net"
	"sync/atomic"
	"testing"
	"time"

	"github.com/pion/turn/v5"
)

type localSRTPWriter struct {
	net.Conn
	ctl net.PacketConn
}

func (c localSRTPWriter) Write(b []byte) (int, error)      { return c.ctl.WriteTo(b, nil) }
func (c localSRTPWriter) SetWriteDeadline(time.Time) error { return nil }
func (c localSRTPWriter) Close() error                     { return nil }

func TestLocalSRTPStubDeadlineDoesNotBoundWrite(t *testing.T) {
	ctl := newBlockedCtl(t)
	defer ctl.Close()
	c := localSRTPWriter{ctl: ctl}
	c.SetWriteDeadline(time.Now().Add(10 * time.Millisecond))
	done := make(chan error, 1)
	go func() { _, err := c.Write([]byte("packet")); done <- err }()
	select {
	case <-done:
		t.Fatal("negative control unexpectedly ended")
	case <-time.After(60 * time.Millisecond):
	}
	ctl.Close()
	select {
	case <-done:
	case <-time.After(time.Second):
		t.Fatal("cleanup blocked")
	}
}

func TestLocalSRTPWriteBoundAndPoison(t *testing.T) {
	ctl := newBlockedCtl(t)
	defer ctl.Close()
	var stalls atomic.Int64
	s := &srtpSessionConn{Conn: localSRTPWriter{ctl: ctl}, ctlConn: ctl, writeBudget: 40 * time.Millisecond, writeStalls: &stalls}
	done := make(chan error, 1)
	go func() { _, err := s.Write([]byte("packet")); done <- err }()
	select {
	case err := <-done:
		var ne net.Error
		if !errors.As(err, &ne) || !ne.Timeout() {
			t.Fatalf("not a timeout: %v", err)
		}
	case <-time.After(time.Second):
		t.Fatal("write bound failed")
	}
	if stalls.Load() != 1 {
		t.Fatal("stall not counted")
	}
	if _, err := s.Write([]byte("next")); !errors.Is(err, net.ErrClosed) {
		t.Fatal("failed stream reused")
	}
}

type localGoodCtl struct { *blockedCtl }

func (c localGoodCtl) WriteTo(b []byte, _ net.Addr) (int, error) { return len(b), nil }

func TestLocalSRTPHealthyWriteClearsIdleDeadline(t *testing.T) {
	ctl := localGoodCtl{blockedCtl: newBlockedCtl(t)}
	defer ctl.Close()
	s := &srtpSessionConn{Conn: localSRTPWriter{ctl: ctl}, ctlConn: ctl, writeBudget: 40 * time.Millisecond}
	for i := 0; i < 2; i++ {
		if n, err := s.Write([]byte("ok")); n != 2 || err != nil {
			t.Fatalf("healthy write: %d %v", n, err)
		}
		ctl.mu.Lock()
		d := ctl.deadline
		ctl.mu.Unlock()
		if !d.IsZero() {
			t.Fatal("idle deadline left active")
		}
		time.Sleep(50 * time.Millisecond)
	}
}

func TestLocalSRTPConcurrentCloseKeepsTeardownDeadline(t *testing.T) {
	ctl := newBlockedCtl(t)
	defer ctl.Close()
	s := &srtpSessionConn{Conn: localSRTPWriter{ctl: ctl}, ctlConn: ctl, relayConn: deallocatingRelay{PacketConn: ctl, ctl: ctl}, tc: noopCloser{}, writeBudget: time.Second}
	written := make(chan error, 1)
	go func() { _, err := s.Write([]byte("packet")); written <- err }()
	end := time.Now().Add(time.Second)
	for {
		ctl.mu.Lock()
		d := ctl.deadline
		ctl.mu.Unlock()
		if !d.IsZero() {
			break
		}
		if time.Now().After(end) {
			t.Fatal("write never armed")
		}
		time.Sleep(time.Millisecond)
	}
	closed := make(chan struct{})
	go func() { s.Close(); close(closed) }()
	select {
	case <-closed:
	case <-time.After(2 * time.Second):
		t.Fatal("close hung")
	}
	select {
	case <-written:
	case <-time.After(time.Second):
		t.Fatal("write survived close")
	}
	ctl.mu.Lock()
	d := ctl.deadline
	ctl.mu.Unlock()
	if d.IsZero() {
		t.Fatal("write cleared close deadline")
	}
	if _, err := s.Write([]byte("next")); !errors.Is(err, net.ErrClosed) {
		t.Fatal("closed stream reused")
	}
}

func TestLocalSRTPBoundReachesPionControlSocket(t *testing.T) {
	client, server := net.Pipe()
	defer client.Close()
	defer server.Close()
	ctl := turn.NewSTUNConn(client)
	s := &srtpSessionConn{Conn: localSRTPWriter{ctl: ctl}, ctlConn: ctl, writeBudget: 30 * time.Millisecond}
	done := make(chan error, 1)
	go func() { _, err := s.Write([]byte("unread frame")); done <- err }()
	select {
	case err := <-done:
		var ne net.Error
		if !errors.As(err, &ne) || !ne.Timeout() { t.Fatalf("actual control socket not bounded: %v", err) }
	case <-time.After(time.Second):
		t.Fatal("Pion control socket hung")
	}
}
