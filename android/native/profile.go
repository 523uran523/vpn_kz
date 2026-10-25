// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"bytes"
	"crypto/ecdh"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"errors"
	"io"
	"net/netip"
	"net/url"
	"regexp"
	"strings"
)

type profile struct {
	Version       int      `json:"version"`
	Server        string   `json:"server"`
	VKCallURL     string   `json:"vk_call_url"`
	PrivateKey    string   `json:"private_key"`
	PeerPublicKey string   `json:"peer_public_key"`
	Address       string   `json:"address"`
	DNS           []string `json:"dns"`
	MTU           int      `json:"mtu"`
}

var callIDPattern = regexp.MustCompile(`^[A-Za-z0-9_-]{10,256}$`)

func parseProfile(raw string) (profile, error) {
	var p profile
	if len(raw) == 0 || len(raw) > 65536 {
		return p, errors.New("invalid_profile")
	}
	dec := json.NewDecoder(strings.NewReader(raw))
	dec.DisallowUnknownFields()
	if dec.Decode(&p) != nil {
		return p, errors.New("invalid_profile")
	}
	var trailing any
	if dec.Decode(&trailing) != io.EOF {
		return p, errors.New("invalid_profile")
	}
	if p.Version != 1 || p.MTU != 1280 {
		return p, errors.New("invalid_profile")
	}
	server, err := netip.ParseAddrPort(p.Server)
	if err != nil || !publicIPv4(server.Addr()) || server.Port() == 0 {
		return p, errors.New("invalid_server")
	}
	u, err := url.Parse(p.VKCallURL)
	if err != nil || u.Scheme != "https" || u.Host != "vk.ru" || u.User != nil || u.RawQuery != "" || u.Fragment != "" || u.RawPath != "" || !strings.HasPrefix(u.Path, "/call/join/") || !callIDPattern.MatchString(strings.TrimPrefix(u.Path, "/call/join/")) {
		return p, errors.New("invalid_call_url")
	}
	key, err := base64.StdEncoding.Strict().DecodeString(p.PrivateKey)
	if err != nil || len(key) != 32 || bytes.Equal(key, make([]byte, 32)) {
		return p, errors.New("invalid_key")
	}
	peer, err := base64.StdEncoding.Strict().DecodeString(p.PeerPublicKey)
	if err != nil || len(peer) != 32 || bytes.Equal(peer, make([]byte, 32)) {
		return p, errors.New("invalid_key")
	}
	prefix, err := netip.ParsePrefix(p.Address)
	allowed := netip.MustParsePrefix("10.77.77.0/24")
	if err != nil || prefix.Bits() != 32 || !allowed.Contains(prefix.Addr()) || prefix.Addr().As4()[3] < 2 || prefix.Addr().As4()[3] > 254 {
		return p, errors.New("invalid_address")
	}
	if len(p.DNS) < 1 || len(p.DNS) > 2 {
		return p, errors.New("invalid_dns")
	}
	for _, s := range p.DNS {
		addr, err := netip.ParseAddr(s)
		if err != nil || !publicIPv4(addr) {
			return p, errors.New("invalid_dns")
		}
	}
	return p, nil
}

func publicIPv4(ip netip.Addr) bool {
	if !ip.Is4() || !ip.IsGlobalUnicast() || ip.IsPrivate() {
		return false
	}
	for _, block := range []string{"0.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "224.0.0.0/3"} {
		if netip.MustParsePrefix(block).Contains(ip) {
			return false
		}
	}
	return true
}

func generateKeys() string {
	key, err := ecdh.X25519().GenerateKey(rand.Reader)
	if err != nil {
		return `{}`
	}
	b, _ := json.Marshal(map[string]string{"private_key": base64.StdEncoding.EncodeToString(key.Bytes()), "public_key": base64.StdEncoding.EncodeToString(key.PublicKey().Bytes())})
	return string(b)
}
