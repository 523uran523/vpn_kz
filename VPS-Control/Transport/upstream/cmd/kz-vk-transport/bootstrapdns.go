// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"context"
	"errors"
	"net"
	"time"
)

const fullBootstrapDNS = "127.0.0.1:19553"

type bootstrapDNSDial func(context.Context, string, string) (net.Conn, error)

// The full-PC profile provides a separate loopback-only DNS ingress. Ordinary
// application DNS remains inside WireGuard; only this helper's resolver uses
// the ingress forwarded to the physical network's numeric DNS server. No host
// route, physical adapter setting or OS resolver is changed here.
func newBootstrapResolver(address string, dial bootstrapDNSDial) (*net.Resolver, error) {
	if address != fullBootstrapDNS || dial == nil {
		return nil, errors.New("invalid bootstrap DNS endpoint")
	}
	return &net.Resolver{
		PreferGo: true,
		Dial: func(ctx context.Context, network, _ string) (net.Conn, error) {
			if err := ctx.Err(); err != nil {
				return nil, err
			}
			switch network {
			case "udp", "udp4":
				network = "udp4"
			case "tcp", "tcp4":
				network = "tcp4"
			default:
				return nil, errors.New("unsupported bootstrap DNS network")
			}
			// The system-supplied resolver address is intentionally ignored.
			// There is no external-DNS or system-resolver fallback.
			return dial(ctx, network, fullBootstrapDNS)
		},
	}, nil
}

func installBootstrapDNS(address string) (func(), error) {
	dialer := &net.Dialer{Timeout: 8 * time.Second}
	resolver, err := newBootstrapResolver(address, dialer.DialContext)
	if err != nil {
		return nil, err
	}
	previous := net.DefaultResolver
	net.DefaultResolver = resolver
	return func() { net.DefaultResolver = previous }, nil
}
