// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"bytes"
	"context"
	"crypto/ecdh"
	"encoding/base64"
	"encoding/json"
	"errors"
	"net"
	"os"
	"path/filepath"
	"strings"
	"testing"
	"time"

	"github.com/cacggghp/vk-turn-proxy/pkg/proxy"
)

func validConfig() config {
	return config{Version: 1, Listen: localListen, Client: localClient, Server: "93.184.216.34:56001", VKCallURL: "https://vk.ru/call/join/NOT_A_REAL_INVITE", NumConns: 1, CredentialMode: "anonymous-link", AllowAnonymousLink: true}
}

func writeTestJSON(t *testing.T, value any) string {
	t.Helper()
	file := filepath.Join(t.TempDir(), "test.json")
	data, err := json.Marshal(value)
	if err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(file, data, 0600); err != nil {
		t.Fatal(err)
	}
	return file
}

func TestConfigValidation(t *testing.T) {
	if err := validConfig().validate(); err != nil {
		t.Fatal(err)
	}
	tests := map[string]func(*config){
		"wildcard_listen":  func(c *config) { c.Listen = "0.0.0.0:19090" },
		"other_loopback":   func(c *config) { c.Listen = "127.0.0.2:19090" },
		"source_latch":     func(c *config) { c.Client = "" },
		"other_peer":       func(c *config) { c.Client = "127.0.0.1:7777" },
		"wrong_version":    func(c *config) { c.Version = 2 },
		"private_server":   func(c *config) { c.Server = "192.168.1.5:56001" },
		"cgnat_server":     func(c *config) { c.Server = "100.64.1.5:56001" },
		"doc_server":       func(c *config) { c.Server = "203.0.113.5:56001" },
		"ipv6_server":      func(c *config) { c.Server = "[2606:4700:4700::1111]:56001" },
		"hostname_server":  func(c *config) { c.Server = "example.org:56001" },
		"wrong_port":       func(c *config) { c.Server = "93.184.216.34:443" },
		"link_http":        func(c *config) { c.VKCallURL = "http://vk.ru/call/join/NOT_A_REAL_INVITE" },
		"link_other_host":  func(c *config) { c.VKCallURL = "https://vk.ru.example.com/call/join/NOT_A_REAL_INVITE" },
		"link_credentials": func(c *config) { c.VKCallURL = "https://user@vk.ru/call/join/NOT_A_REAL_INVITE" },
		"link_query":       func(c *config) { c.VKCallURL += "?secret=test" },
		"link_fragment":    func(c *config) { c.VKCallURL += "#test" },
		"link_escape":      func(c *config) { c.VKCallURL = "https://vk.ru/call/join/NOT%5FA_REAL_INVITE" },
		"link_short":       func(c *config) { c.VKCallURL = "https://vk.ru/call/join/x" },
		"zero_conns":       func(c *config) { c.NumConns = 0 },
		"too_many_conns":   func(c *config) { c.NumConns = 11 },
		"no_permission":    func(c *config) { c.AllowAnonymousLink = false },
		"cookie_mode":      func(c *config) { c.CredentialMode = "cookie" },
		"manual_no_file":   func(c *config) { c.CredentialMode = "manual-file"; c.AllowAnonymousLink = false },
		"manual_unc": func(c *config) {
			c.CredentialMode = "manual-file"
			c.AllowAnonymousLink = false
			c.CredentialsFile = `\\host\share\creds.json`
		},
	}
	for name, mutate := range tests {
		t.Run(name, func(t *testing.T) {
			c := validConfig()
			mutate(&c)
			if c.validate() == nil {
				t.Fatal("accepted unsafe configuration")
			}
		})
	}
}

func TestCheckAndNoArgsNeverStart(t *testing.T) {
	factory := func(config) packetTransport { t.Fatal("offline command constructed transport"); return nil }
	for _, args := range [][]string{nil, {"check", "-config", writeTestJSON(t, validConfig())}} {
		var output bytes.Buffer
		if code := execute(context.Background(), args, &output, factory); code != 0 {
			t.Fatalf("exit %d", code)
		}
		if strings.Contains(output.String(), "NOT_A_REAL_INVITE") {
			t.Fatal("invitation leaked")
		}
	}
}

func TestInvalidJSONDoesNotLeakContent(t *testing.T) {
	file := filepath.Join(t.TempDir(), "invalid.json")
	if err := os.WriteFile(file, []byte(`{"secret":"DO_NOT_PRINT"}`), 0600); err != nil {
		t.Fatal(err)
	}
	var out bytes.Buffer
	if execute(context.Background(), []string{"check", "-config", file}, &out, func(config) packetTransport { t.Fatal("started"); return nil }) != 2 {
		t.Fatal("expected validation failure")
	}
	if strings.Contains(out.String(), "DO_NOT_PRINT") || strings.Contains(out.String(), file) {
		t.Fatal("input leaked")
	}
}

func TestTrailingJSONRejected(t *testing.T) {
	file := writeTestJSON(t, validConfig())
	f, err := os.OpenFile(file, os.O_APPEND|os.O_WRONLY, 0600)
	if err != nil {
		t.Fatal(err)
	}
	_, err = f.WriteString("{}")
	f.Close()
	if err != nil {
		t.Fatal(err)
	}
	if _, err := loadConfig(file); err == nil {
		t.Fatal("accepted second document")
	}
}

func TestManualCredentialsOfflineAndExpiry(t *testing.T) {
	creds := manualCredentials{Username: "LOCAL_ONLY_USER", Password: "LOCAL_ONLY_PASSWORD", Address: "93.184.216.34:3478", ExpiresAt: time.Now().Add(time.Hour).UTC().Format(time.RFC3339)}
	path := writeTestJSON(t, creds)
	c := validConfig()
	c.CredentialMode = "manual-file"
	c.AllowAnonymousLink = false
	c.CredentialsFile = path
	var out bytes.Buffer
	if execute(context.Background(), []string{"check", "-config", writeTestJSON(t, c)}, &out, func(config) packetTransport { t.Fatal("started"); return nil }) != 0 {
		t.Fatal(out.String())
	}
	if strings.Contains(out.String(), "LOCAL_ONLY") {
		t.Fatal("credentials leaked")
	}
	if _, err := loadManualCredentials(path, time.Now().Add(2*time.Hour)); err == nil {
		t.Fatal("expired credentials accepted")
	}
	creds.Address = "127.0.0.1:3478"
	if _, err := loadManualCredentials(writeTestJSON(t, creds), time.Now()); err == nil {
		t.Fatal("private relay accepted")
	}
}

func TestTransportConfigSafety(t *testing.T) {
	c := validConfig()
	pc := transportConfig(c)
	if !pc.UseSrtp || !pc.UseDTLS || pc.UseUDP || !pc.DisableAutoCaptcha || pc.CredCachePath != "" || pc.CredPoolSize != 1 || pc.CaptchaSolver != nil {
		t.Fatal("unsafe transport options")
	}
	c.CredentialMode = "manual-file"
	c.CredentialsFile = filepath.Join(t.TempDir(), "missing.json")
	c.AllowAnonymousLink = false
	pc = transportConfig(c)
	if pc.CredentialFetcher == nil {
		t.Fatal("manual mode has no exclusive provider")
	}
	_, err := pc.CredentialFetcher(context.Background(), 0)
	var manual *proxy.ManualAuthenticationRequiredError
	if !errors.As(err, &manual) {
		t.Fatal("missing credential file did not require manual input")
	}
}

type fakeTransport struct {
	sent    chan []byte
	receive chan []byte
}

func (f *fakeTransport) Start() error                      { return nil }
func (f *fakeTransport) WaitBootstrap(time.Duration) error { return nil }
func (f *fakeTransport) GetStats() proxy.Stats             { return proxy.Stats{ActiveConns: 1} }
func (f *fakeTransport) StopWithTimeout(time.Duration)     {}
func (f *fakeTransport) SendPacket(b []byte) error         { f.sent <- append([]byte(nil), b...); return nil }
func (f *fakeTransport) ReceivePacketUntil(done <-chan struct{}, b []byte) (int, error) {
	select {
	case packet := <-f.receive:
		return copy(b, packet), nil
	case <-done:
		return 0, net.ErrClosed
	}
}

func TestSenderFilterAndEncryptedPacketOnly(t *testing.T) {
	f := &fakeTransport{sent: make(chan []byte, 10)}
	count := &counters{}
	packet := make([]byte, 32)
	packet[0] = 4
	for _, peer := range []*net.UDPAddr{nil, {IP: net.IPv4(127, 0, 0, 1), Port: 19092}, {IP: net.IPv4(127, 0, 0, 2), Port: 19091}, {IP: net.IPv4(192, 168, 1, 2), Port: 19091}} {
		if err := forwardLocal(f, peer, packet, count); err != nil {
			t.Fatal(err)
		}
	}
	peer := &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 19091}
	forwardLocal(f, peer, []byte("plaintext"), count)
	if len(f.sent) != 0 || count.rejected.Load() != 5 {
		t.Fatal("unauthorized datagram forwarded")
	}
	forwardLocal(f, peer, packet, count)
	if len(f.sent) != 1 || count.tx.Load() != 32 {
		t.Fatal("valid datagram not forwarded")
	}
}

func TestLoopbackPacketBridge(t *testing.T) {
	client, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1), Port: 19091})
	if err != nil {
		t.Skip("fixed local client test port already occupied; no existing process is touched")
	}
	defer client.Close()
	udp, err := net.ListenUDP("udp4", &net.UDPAddr{IP: net.IPv4(127, 0, 0, 1)})
	if err != nil {
		t.Fatal(err)
	}
	defer udp.Close()
	ctx, cancel := context.WithCancel(context.Background())
	f := &fakeTransport{sent: make(chan []byte, 1), receive: make(chan []byte, 1)}
	count := &counters{}
	_, wg := startPacketLoops(ctx, udp, f, count)
	defer func() { cancel(); udp.Close(); wg.Wait() }()
	packet := make([]byte, 32)
	packet[0] = 4
	if _, err := client.WriteToUDP(packet, udp.LocalAddr().(*net.UDPAddr)); err != nil {
		t.Fatal(err)
	}
	select {
	case p := <-f.sent:
		if !bytes.Equal(packet, p) {
			t.Fatal("uplink changed")
		}
	case <-time.After(2 * time.Second):
		t.Fatal("uplink timeout")
	}
	f.receive <- packet
	client.SetReadDeadline(time.Now().Add(2 * time.Second))
	b := make([]byte, 100)
	n, _, err := client.ReadFromUDP(b)
	if err != nil {
		t.Fatal(err)
	}
	if !bytes.Equal(packet, b[:n]) {
		t.Fatal("downlink changed")
	}
}

func TestKeygenCreateOnlyAndMatchingPublic(t *testing.T) {
	path := filepath.Join(t.TempDir(), "new-key.json")
	var out bytes.Buffer
	if execute(context.Background(), []string{"keygen", "-out", path}, &out, func(config) packetTransport { t.Fatal("started"); return nil }) != 0 {
		t.Fatal(out.String())
	}
	var keys keyFile
	if err := readJSON(path, &keys); err != nil {
		t.Fatal(err)
	}
	raw, err := base64.StdEncoding.DecodeString(keys.PrivateKey)
	if err != nil {
		t.Fatal(err)
	}
	if len(raw) != 32 || raw[0]&7 != 0 || raw[31]&128 != 0 || raw[31]&64 == 0 {
		t.Fatal("private key does not use WireGuard clamped representation")
	}
	priv, err := ecdh.X25519().NewPrivateKey(raw)
	if err != nil {
		t.Fatal(err)
	}
	if keys.PublicKey != base64.StdEncoding.EncodeToString(priv.PublicKey().Bytes()) {
		t.Fatal("public does not match private")
	}
	if strings.Contains(out.String(), keys.PrivateKey) || strings.Contains(out.String(), path) {
		t.Fatal("private key or path leaked")
	}
	before, _ := os.ReadFile(path)
	if _, err := generateKeyFile(path); err == nil {
		t.Fatal("overwrote existing key")
	}
	after, _ := os.ReadFile(path)
	if !bytes.Equal(before, after) {
		t.Fatal("existing key changed")
	}
}
