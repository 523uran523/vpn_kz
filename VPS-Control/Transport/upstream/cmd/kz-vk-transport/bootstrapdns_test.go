// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"bytes"
	"context"
	"errors"
	"net"
	"testing"
)

func TestBootstrapResolverFixedLoopbackOnly(t *testing.T) {
	for _, network := range []string{"udp", "udp4", "tcp", "tcp4"} {
		calls := 0
		r, err := newBootstrapResolver(fullBootstrapDNS, func(ctx context.Context, actual, address string) (net.Conn, error) {
			calls++
			want := network
			if network == "udp" || network == "tcp" {
				want += "4"
			}
			if actual != want || address != fullBootstrapDNS {
				t.Fatalf("unexpected DNS destination %s %s", actual, address)
			}
			return nil, errors.New("synthetic dial failure")
		})
		if err != nil || !r.PreferGo {
			t.Fatal("resolver setup failed")
		}
		if _, err := r.Dial(context.Background(), network, "8.8.8.8:53"); err == nil || calls != 1 {
			t.Fatal("fixed bootstrap dial not used")
		}
	}
}

func TestBootstrapResolverRejectsOtherEndpointsAndFamilies(t *testing.T) {
	dial := func(context.Context, string, string) (net.Conn, error) { t.Fatal("unexpected dial"); return nil, nil }
	for _, address := range []string{"", "127.0.0.1:53", "127.0.0.2:19553", "[::1]:19553", "8.8.8.8:53", "localhost:19553"} {
		if _, err := newBootstrapResolver(address, dial); err == nil {
			t.Fatalf("accepted %s", address)
		}
	}
	r, err := newBootstrapResolver(fullBootstrapDNS, dial)
	if err != nil {
		t.Fatal(err)
	}
	for _, network := range []string{"udp6", "tcp6", "unix", ""} {
		if _, err := r.Dial(context.Background(), network, "1.1.1.1:53"); err == nil {
			t.Fatal("accepted unsupported network")
		}
	}
	ctx, cancel := context.WithCancel(context.Background())
	cancel()
	if _, err := r.Dial(ctx, "udp", "1.1.1.1:53"); !errors.Is(err, context.Canceled) {
		t.Fatal("cancelled context ignored")
	}
}

func TestBootstrapCheckNeverChangesResolverOrConstructsTransport(t *testing.T) {
	previous := net.DefaultResolver
	var out bytes.Buffer
	if execute(context.Background(), []string{"check", "-config", "not-read", "-bootstrap-dns", fullBootstrapDNS}, &out,
		func(config) packetTransport { t.Fatal("offline check constructed transport"); return nil }) != 2 {
		t.Fatal("check accepted live-only bootstrap flag")
	}
	if net.DefaultResolver != previous {
		t.Fatal("offline check changed resolver")
	}
}
