package main

import (
	"encoding/json"
	"testing"
)

func TestSanitizeKZConfigStripsLegacyTunFields(t *testing.T) {
	input := `{
		"inbounds": [
			{
				"type": "tun",
				"tag": "tun-in",
				"dns_mode": "hijack",
				"dns_address": ["172.19.0.2"]
			}
		],
		"outbounds": [
			{ "type": "vless", "tag": "proxy", "server": "212.19.134.251", "server_port": 443 }
		],
		"route": {
			"rules": [
				{ "protocol": "dns" }
			]
		}
	}`

	out, trafficURL, err := sanitizeKZConfig([]byte(input), "127.0.0.1:18443")
	if err != nil {
		t.Fatalf("sanitize failed: %v", err)
	}
	if trafficURL != "http://127.0.0.1:18443/traffic" {
		t.Fatalf("unexpected traffic URL: %s", trafficURL)
	}

	var doc map[string]any
	if err := json.Unmarshal(out, &doc); err != nil {
		t.Fatalf("unmarshal sanitized failed: %v", err)
	}

	inbounds := doc["inbounds"].([]any)
	tun := inbounds[0].(map[string]any)
	if _, exists := tun["dns_mode"]; exists {
		t.Fatal("dns_mode must be removed from tun inbound")
	}
	if _, exists := tun["dns_address"]; exists {
		t.Fatal("dns_address must be removed from tun inbound")
	}
	if tun["stack"] != "system" {
		t.Fatalf("expected default stack system, got %v", tun["stack"])
	}

	dns := doc["dns"].(map[string]any)
	servers := dns["servers"].([]any)
	if len(servers) == 0 {
		t.Fatal("expected fallback DoH server")
	}
}

func TestBuildVKTransportConfigNormalizesProfileAndURL(t *testing.T) {
	rawProfile := `{
		"server": "212.19.134.251",
		"vk_call_url": "https://vk.com/call/join/ExampleCallIdentifier12345?from=app",
		"mtu": 1280
	}`

	out, err := buildVKTransportConfig([]byte(rawProfile), 4)
	if err != nil {
		t.Fatalf("buildVKTransportConfig failed: %v", err)
	}

	var cfg vkTransportConfig
	if err := json.Unmarshal(out, &cfg); err != nil {
		t.Fatalf("unmarshal transport config failed: %v", err)
	}
	if cfg.Version != 1 {
		t.Fatalf("expected version 1, got %d", cfg.Version)
	}
	if cfg.Listen != "127.0.0.1:19090" || cfg.Client != "127.0.0.1:19091" {
		t.Fatalf("unexpected loopback pair: %s / %s", cfg.Listen, cfg.Client)
	}
	if cfg.Server != "212.19.134.251:56001" {
		t.Fatalf("expected normalized port 56001, got %s", cfg.Server)
	}
	if cfg.VKCallURL != "https://vk.ru/call/join/ExampleCallIdentifier12345" {
		t.Fatalf("unexpected normalized URL: %s", cfg.VKCallURL)
	}
	if cfg.CredentialMode != "anonymous-link" || !cfg.AllowAnonymousLink {
		t.Fatalf("unexpected credential mode: %+v", cfg)
	}
}

func TestBuildVKTransportConfigRejectsInvalidHost(t *testing.T) {
	_, err := buildVKTransportConfig([]byte(`{"server":"212.19.134.251","vk_call_url":"https://evil.example/call/join/1234567890"}`), 4)
	if err == nil {
		t.Fatal("expected invalid vk_call_url host to fail")
	}
}
