// SPDX-License-Identifier: GPL-3.0-or-later
// Local Windows-compatible adapter for the GPL-3.0 upstream transport.
// Does not manage VPN processes, interfaces, routes, firewall or DNS.
package main

import (
	"context"
	"encoding/json"
	"flag"
	"io"
	"log"
	"os"
	"os/signal"
	"sync"
	"time"
)

type event struct {
	WriteStalls     int64 `json:"write_stalls"`
	Reconnects      int64 `json:"reconnects"`
	State           string `json:"state"`
	Code            string `json:"code,omitempty"`
	Message         string `json:"message,omitempty"`
	ActiveConns     int32  `json:"active_conns,omitempty"`
	TxBytes         uint64 `json:"tx_bytes"`
	RxBytes         uint64 `json:"rx_bytes"`
	RejectedPackets uint64 `json:"rejected_packets,omitempty"`
	PublicKey       string `json:"public_key,omitempty"`
}

func main() {
	// Upstream errors and logs may contain call/session/credential material.
	// Never relay them to stdout/stderr or a file. Only fixed JSON status below.
	log.SetOutput(io.Discard)
	ctx, cancel := signal.NotifyContext(context.Background(), os.Interrupt)
	defer cancel()
	os.Exit(execute(ctx, os.Args[1:], os.Stdout, newTransport))
}

func execute(ctx context.Context, args []string, out io.Writer, factory func(config) packetTransport) int {
	var mu sync.Mutex
	emit := func(e event) { mu.Lock(); defer mu.Unlock(); _ = json.NewEncoder(out).Encode(e) }
	if len(args) == 0 {
		emit(event{State: "usage", Message: "check -config ABSOLUTE_FILE | run -config ABSOLUTE_FILE | keygen -out ABSOLUTE_NEW_FILE"})
		return 0
	}
	if args[0] == "keygen" {
		return keygenCommand(args[1:], emit)
	}
	if args[0] != "check" && args[0] != "run" {
		emit(event{State: "error", Code: "unknown_command"})
		return 2
	}
	fs := flag.NewFlagSet(args[0], flag.ContinueOnError)
	fs.SetOutput(io.Discard)
	path := fs.String("config", "", "absolute configuration path")
	bootstrapDNS := fs.String("bootstrap-dns", "", "full-mode loopback DNS endpoint")
	connections := fs.Int("connections", 0, "0 preserves profile; otherwise 1..10")
	transport := fs.String("transport", "tcp", "tcp or udp; no automatic fallback")
	if fs.Parse(args[1:]) != nil || fs.NArg() != 0 {
		emit(event{State: "error", Code: "invalid_arguments"})
		return 2
	}
	bootstrapSet := false
	fs.Visit(func(f *flag.Flag) {
		if f.Name == "bootstrap-dns" {
			bootstrapSet = true
		}
	})
	if bootstrapSet && (args[0] != "run" || *bootstrapDNS != fullBootstrapDNS) {
		emit(event{State: "error", Code: "invalid_bootstrap_dns"})
		return 2
	}
	c, err := loadConfig(*path)
	if err != nil {
		emit(event{State: "error", Code: "invalid_config", Message: err.Error()})
		return 2
	}
	if *connections < 0 || *connections > 10 || (*transport != "tcp" && *transport != "udp") {
		emit(event{State: "error", Code: "invalid_tuning"})
		return 2
	}
	if *connections != 0 {
		c.NumConns = *connections
	}
	c.UseUDP = *transport == "udp"
	if c.CredentialMode == "manual-file" {
		if _, err := loadManualCredentials(c.CredentialsFile, time.Now()); err != nil {
			emit(event{State: "error", Code: "manual_credentials_invalid", Message: err.Error()})
			return 2
		}
	}
	if args[0] == "check" {
		emit(event{State: "config_valid", Message: "Offline validation only; no connection was attempted."})
		return 0
	}
	if *bootstrapDNS != "" {
		restore, err := installBootstrapDNS(*bootstrapDNS)
		if err != nil {
			emit(event{State: "error", Code: "invalid_bootstrap_dns"})
			return 2
		}
		defer restore()
	}
	return runTransport(ctx, c, emit, factory)
}
