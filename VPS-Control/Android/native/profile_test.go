// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"encoding/base64"
	"encoding/json"
	"strings"
	"testing"
)

func exampleProfile(t *testing.T) string {
	t.Helper()
	raw := generateKeys()
	var keys map[string]string
	if json.Unmarshal([]byte(raw), &keys) != nil {
		t.Fatal("key generation failed")
	}
	p := profile{Version: 1, Server: "8.8.8.8:56001", VKCallURL: "https://vk.ru/call/join/SyntheticTest12345", PrivateKey: keys["private_key"], PeerPublicKey: keys["public_key"], Address: "10.77.77.3/32", DNS: []string{"1.1.1.1"}, MTU: 1280}
	b, _ := json.Marshal(p)
	return string(b)
}

func TestProfileValidation(t *testing.T) {
	good := exampleProfile(t)
	if _, err := parseProfile(good); err != nil {
		t.Fatal(err)
	}
	cases := []string{
		"", strings.Repeat(" ", 65537), good + "{}",
		strings.Replace(good, `"version":1`, `"version":2`, 1),
		strings.Replace(good, "8.8.8.8:56001", "127.0.0.1:56001", 1),
		strings.Replace(good, "8.8.8.8:56001", "10.1.2.3:56001", 1),
		strings.Replace(good, "8.8.8.8:56001", "198.51.100.5:56001", 1),
		strings.Replace(good, "https://vk.ru/", "http://vk.ru/", 1),
		strings.Replace(good, "vk.ru/", "vk.ru.evil.invalid/", 1),
		strings.Replace(good, "SyntheticTest12345", "SyntheticTest12345?token=no", 1),
		strings.Replace(good, "10.77.77.3/32", "10.77.77.1/32", 1),
		strings.Replace(good, "10.77.77.3/32", "10.77.77.3/24", 1),
		strings.Replace(good, "10.77.77.3/32", "::1/32", 1),
		strings.Replace(good, "1.1.1.1", "192.168.1.1", 1),
		strings.Replace(good, `"mtu":1280`, `"mtu":1500`, 1),
		strings.Replace(good, `"version":1`, `"unknown":"secret","version":1`, 1),
	}
	for i, raw := range cases {
		if _, err := parseProfile(raw); err == nil {
			t.Errorf("invalid case %d accepted", i)
		}
	}
}

func TestGeneratedKeysAreDistinctAndWireGuardCompatible(t *testing.T) {
	seen := map[string]bool{}
	for i := 0; i < 8; i++ {
		var keys map[string]string
		if json.Unmarshal([]byte(generateKeys()), &keys) != nil {
			t.Fatal("keygen JSON")
		}
		for _, name := range []string{"private_key", "public_key"} {
			b, err := base64.StdEncoding.Strict().DecodeString(keys[name])
			if err != nil || len(b) != 32 {
				t.Fatal("invalid key length")
			}
		}
		if seen[keys["public_key"]] {
			t.Fatal("duplicate generated identity")
		}
		seen[keys["public_key"]] = true
	}
}
