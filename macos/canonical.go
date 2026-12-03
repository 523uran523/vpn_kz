package main

import (
	"encoding/base64"
	"encoding/json"
	"errors"
	"net/netip"
	"regexp"
	"strconv"
)

// The service runs as root but reads the profile from the user's Library.
// A sing-box config can make root write files (log.output, cache_file,
// rule-set paths) or open control ports, so the service never runs the user's
// JSON as it is: it takes only the connection parameters of the VLESS Reality
// outbound and builds the config from the fixed template of the enrollment
// service (server/enrollment/kzvk_enroll.py kz_profile) with the macOS
// routing switches.

type kzParams struct {
	Server     string
	Port       int
	UUID       string
	ServerName string
	PublicKey  string
	ShortID    string
	MTU        int
}

var hostPattern = regexp.MustCompile(`^(?i)[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?)+$`)

var errUnsafeProfile = errors.New("the profile is not a KZ VLESS Reality profile (activate a key in the app)")

func validHost(value string) bool {
	if _, err := netip.ParseAddr(value); err == nil {
		return true
	}
	return len(value) <= 253 && hostPattern.MatchString(value)
}

func extractParams(raw []byte) (kzParams, error) {
	var doc struct {
		Inbounds []struct {
			Type string `json:"type"`
			MTU  int    `json:"mtu"`
		} `json:"inbounds"`
		Outbounds []struct {
			Type       string `json:"type"`
			Server     string `json:"server"`
			ServerPort int    `json:"server_port"`
			UUID       string `json:"uuid"`
			Flow       string `json:"flow"`
			TLS        struct {
				Enabled    bool   `json:"enabled"`
				ServerName string `json:"server_name"`
				Reality    struct {
					Enabled   bool   `json:"enabled"`
					PublicKey string `json:"public_key"`
					ShortID   string `json:"short_id"`
				} `json:"reality"`
			} `json:"tls"`
		} `json:"outbounds"`
	}
	if err := json.Unmarshal(raw, &doc); err != nil {
		return kzParams{}, errUnsafeProfile
	}
	if err := rejectPlaceholders(mustDecode(raw)); err != nil {
		return kzParams{}, err
	}
	var params kzParams
	found := 0
	for _, ob := range doc.Outbounds {
		if ob.Type != "vless" || !ob.TLS.Reality.Enabled {
			continue
		}
		found++
		params = kzParams{
			Server: ob.Server, Port: ob.ServerPort, UUID: ob.UUID, ServerName: ob.TLS.ServerName,
			PublicKey: ob.TLS.Reality.PublicKey, ShortID: ob.TLS.Reality.ShortID,
		}
		if ob.Flow != "xtls-rprx-vision" || !ob.TLS.Enabled {
			return kzParams{}, errUnsafeProfile
		}
	}
	if found != 1 {
		return kzParams{}, errUnsafeProfile
	}
	if !validHost(params.Server) || params.Port < 1 || params.Port > 65535 || !validHost(params.ServerName) {
		return kzParams{}, errUnsafeProfile
	}
	if !uuidPattern.MatchString(params.UUID) || params.UUID == zeroUUID || !hexPattern.MatchString(params.ShortID) {
		return kzParams{}, errUnsafeProfile
	}
	if key, err := base64.RawURLEncoding.DecodeString(params.PublicKey); err != nil || len(key) != 32 {
		return kzParams{}, errUnsafeProfile
	}
	params.MTU = 1400
	for _, in := range doc.Inbounds {
		if in.Type == "tun" && in.MTU >= 1000 && in.MTU <= 1500 {
			params.MTU = in.MTU
		}
	}
	return params, nil
}

func mustDecode(raw []byte) any {
	var value any
	_ = json.Unmarshal(raw, &value)
	return value
}

// buildConfig returns the only config the service ever runs.
func buildConfig(p kzParams) []byte {
	rules := []any{
		map[string]any{"action": "sniff"},
		map[string]any{"protocol": "dns", "action": "hijack-dns"},
	}
	if addr, err := netip.ParseAddr(p.Server); err == nil {
		bits := 32
		if addr.Is6() {
			bits = 128
		}
		rules = append(rules, map[string]any{
			"ip_cidr": []any{addr.String() + "/" + strconv.Itoa(bits)}, "action": "route", "outbound": "direct",
		})
	}
	rules = append(rules, map[string]any{"ip_is_private": true, "action": "route", "outbound": "direct"})

	config := map[string]any{
		"log": map[string]any{"level": "warn", "timestamp": true},
		"dns": map[string]any{
			"servers": []any{map[string]any{
				"type": "https", "tag": "remote-dns", "server": "1.1.1.1", "server_port": 443,
				"path": "/dns-query", "tls": map[string]any{"enabled": true, "server_name": "cloudflare-dns.com"},
				"detour": "proxy",
			}},
			"final": "remote-dns", "strategy": "ipv4_only",
		},
		"inbounds": []any{map[string]any{
			"type": "tun", "tag": "tun-in", "address": []any{"172.19.0.1/30", "fdfe:dcba:9876::1/126"},
			"mtu": p.MTU, "dns_mode": "hijack", "dns_address": []any{"172.19.0.2", "fdfe:dcba:9876::2"},
			"auto_route": true,
		}},
		"outbounds": []any{
			map[string]any{
				"type": "vless", "tag": "proxy", "server": p.Server, "server_port": p.Port,
				"uuid": p.UUID, "flow": "xtls-rprx-vision",
				"tls": map[string]any{
					"enabled": true, "server_name": p.ServerName,
					"utls":    map[string]any{"enabled": true, "fingerprint": "chrome"},
					"reality": map[string]any{"enabled": true, "public_key": p.PublicKey, "short_id": p.ShortID},
				},
			},
			map[string]any{"type": "direct", "tag": "direct"},
		},
		"route": map[string]any{"rules": rules, "final": "proxy", "auto_detect_interface": true},
	}
	data, _ := json.Marshal(config)
	return data
}
