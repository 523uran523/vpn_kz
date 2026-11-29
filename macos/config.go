package main

import (
	"encoding/json"
	"fmt"
	"net"
	"net/netip"
	"net/url"
	"strings"
)

type vkTransportConfig struct {
	Version            int    `json:"version"`
	Listen             string `json:"listen"`
	Client             string `json:"client"`
	Server             string `json:"server"`
	VKCallURL          string `json:"vk_call_url"`
	NumConns           int    `json:"num_conns"`
	CredentialMode     string `json:"credential_mode"`
	CredentialsFile    string `json:"credentials_file,omitempty"`
	AllowAnonymousLink bool   `json:"allow_anonymous_link,omitempty"`
}

func sanitizeKZConfig(raw []byte, clashAddr string) ([]byte, string, error) {
	var doc map[string]any
	if err := json.Unmarshal(raw, &doc); err != nil {
		return nil, "", fmt.Errorf("invalid config JSON: %w", err)
	}
	outbounds, _ := doc["outbounds"].([]any)
	if len(outbounds) == 0 {
		return nil, "", fmt.Errorf("config has no outbounds")
	}
	inbounds, _ := doc["inbounds"].([]any)
	for _, entry := range inbounds {
		inbound, ok := entry.(map[string]any)
		if !ok {
			continue
		}
		if typ, _ := inbound["type"].(string); typ == "tun" {
			// sing-box 1.14+ rejects dns_mode and dns_address inside tun inbound.
			delete(inbound, "dns_mode")
			delete(inbound, "dns_address")
			if _, hasStack := inbound["stack"]; !hasStack {
				inbound["stack"] = "system"
			}
			if mtu, hasMtu := inbound["mtu"].(float64); !hasMtu || mtu <= 0 {
				inbound["mtu"] = 1400
			}
		}
	}

	dnsCfg, _ := doc["dns"].(map[string]any)
	if dnsCfg == nil {
		dnsCfg = map[string]any{}
		doc["dns"] = dnsCfg
	}
	servers, _ := dnsCfg["servers"].([]any)
	if len(servers) == 0 {
		dnsCfg["servers"] = []any{
			map[string]any{
				"type":        "https",
				"tag":         "remote-dns",
				"server":      "1.1.1.1",
				"server_port": 443,
				"path":        "/dns-query",
				"tls": map[string]any{
					"enabled":     true,
					"server_name": "cloudflare-dns.com",
				},
				"detour": "proxy",
			},
		}
		dnsCfg["final"] = "remote-dns"
		dnsCfg["strategy"] = "ipv4_only"
	}

	if route, ok := doc["route"].(map[string]any); ok {
		if rules, hasRules := route["rules"].([]any); hasRules {
			hasSniff := false
			for i, item := range rules {
				rule, isRule := item.(map[string]any)
				if !isRule {
					continue
				}
				if action, _ := rule["action"].(string); action == "sniff" {
					hasSniff = true
				}
				if proto, _ := rule["protocol"].(string); proto == "dns" {
					if action, _ := rule["action"].(string); action == "" {
						rules[i] = map[string]any{"protocol": "dns", "action": "hijack-dns"}
					}
				}
			}
			if !hasSniff {
				route["rules"] = append([]any{map[string]any{"action": "sniff"}}, rules...)
			}
		}
	}

	var trafficURL string
	if clashAddr != "" {
		exp, _ := doc["experimental"].(map[string]any)
		if exp == nil {
			exp = map[string]any{}
			doc["experimental"] = exp
		}
		clash, _ := exp["clash_api"].(map[string]any)
		if clash == nil {
			clash = map[string]any{}
			exp["clash_api"] = clash
		}
		if existing, ok := clash["external_controller"].(string); ok && existing != "" {
			trafficURL = "http://" + existing + "/traffic"
		} else {
			clash["external_controller"] = clashAddr
			trafficURL = "http://" + clashAddr + "/traffic"
		}
	}

	encoded, err := json.MarshalIndent(doc, "", "  ")
	if err != nil {
		return nil, "", err
	}
	return encoded, trafficURL, nil
}

func buildVKTransportConfig(raw []byte, defaultNumConns int) ([]byte, error) {
	if defaultNumConns < 1 || defaultNumConns > 10 {
		defaultNumConns = 4
	}
	var doc map[string]any
	if err := json.Unmarshal(raw, &doc); err != nil {
		return nil, fmt.Errorf("invalid VK config JSON: %w", err)
	}

	rawURL, _ := doc["vk_call_url"].(string)
	if rawURL == "" {
		if nested, ok := doc["vk"].(map[string]any); ok {
			rawURL, _ = nested["vk_call_url"].(string)
		}
	}
	normalizedURL, err := normalizeVKCallURL(rawURL)
	if err != nil {
		return nil, err
	}

	rawServer, _ := doc["server"].(string)
	if rawServer == "" {
		if nested, ok := doc["vk"].(map[string]any); ok {
			rawServer, _ = nested["server"].(string)
		}
	}
	serverAddr, err := normalizeVKServerAddr(rawServer)
	if err != nil {
		return nil, err
	}

	cfg := vkTransportConfig{
		Version:            1,
		Listen:             "127.0.0.1:19090",
		Client:             "127.0.0.1:19091",
		Server:             serverAddr,
		VKCallURL:          normalizedURL,
		NumConns:           defaultNumConns,
		CredentialMode:     "anonymous-link",
		AllowAnonymousLink: true,
	}

	if v, ok := doc["num_conns"].(float64); ok && int(v) >= 1 && int(v) <= 10 {
		cfg.NumConns = int(v)
	}
	if mode, ok := doc["credential_mode"].(string); ok && mode == "manual-file" {
		if credFile, ok := doc["credentials_file"].(string); ok && credFile != "" {
			cfg.CredentialMode = "manual-file"
			cfg.CredentialsFile = credFile
			cfg.AllowAnonymousLink = false
		}
	}

	return json.MarshalIndent(cfg, "", "  ")
}

func normalizeVKCallURL(raw string) (string, error) {
	trimmed := strings.TrimSpace(raw)
	if trimmed == "" {
		return "", fmt.Errorf("VK config missing vk_call_url")
	}
	u, err := url.Parse(trimmed)
	if err != nil || u.Scheme != "https" {
		return "", fmt.Errorf("invalid vk_call_url scheme")
	}
	host := strings.ToLower(u.Hostname())
	switch host {
	case "vk.ru", "vk.com", "m.vk.com", "vk.me", "www.vk.com", "www.vk.ru":
		u.Host = "vk.ru"
	default:
		return "", fmt.Errorf("unsupported vk_call_url host")
	}
	u.RawQuery = ""
	u.Fragment = ""
	if !strings.HasPrefix(u.Path, "/call/join/") || len(strings.TrimPrefix(u.Path, "/call/join/")) < 10 {
		return "", fmt.Errorf("vk_call_url must use /call/join/<id>")
	}
	return u.String(), nil
}

func normalizeVKServerAddr(raw string) (string, error) {
	trimmed := strings.TrimSpace(raw)
	if trimmed == "" {
		return "", fmt.Errorf("VK config missing server address")
	}
	host := trimmed
	port := "56001"
	if strings.Contains(trimmed, ":") {
		h, p, err := net.SplitHostPort(trimmed)
		if err != nil {
			return "", fmt.Errorf("invalid VK server address: %w", err)
		}
		host = h
		if p != "" {
			port = p
		}
	}
	ip, err := netip.ParseAddr(host)
	if err != nil || !ip.Is4() {
		return "", fmt.Errorf("VK server must be an IPv4 address")
	}
	return net.JoinHostPort(ip.String(), port), nil
}

func allocateLoopbackAddr() (string, error) {
	ln, err := net.Listen("tcp", "127.0.0.1:0")
	if err != nil {
		return "", err
	}
	defer ln.Close()
	return ln.Addr().String(), nil
}
