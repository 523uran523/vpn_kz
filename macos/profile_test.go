package main

import (
	"encoding/base64"
	"encoding/json"
	"net/netip"
	"os"
	"strings"
	"testing"
)

const testUUID = "11111111-2222-4333-8444-555555555555"

var testRealityKey = base64.RawURLEncoding.EncodeToString([]byte(strings.Repeat("k", 32)))

// serverProfile has the shape of kz_profile() in server/enrollment/kzvk_enroll.py,
// with fake secrets.
func serverProfile() map[string]any {
	return map[string]any{
		"log": map[string]any{"level": "warn", "timestamp": false},
		"dns": map[string]any{
			"servers": []any{map[string]any{
				"type": "https", "tag": "remote-dns", "server": "1.1.1.1", "server_port": 443,
				"path": "/dns-query", "tls": map[string]any{"enabled": true, "server_name": "cloudflare-dns.com"},
				"detour": "proxy",
			}},
			"final": "remote-dns", "strategy": "ipv4_only",
		},
		"inbounds": []any{map[string]any{
			"type": "tun", "tag": "tun-in", "address": []any{"172.19.0.1/30", "fdfe:dcba:9876::1/126"}, "mtu": 1400,
			"dns_mode": "hijack", "dns_address": []any{"172.19.0.2", "fdfe:dcba:9876::2"},
		}},
		"outbounds": []any{
			map[string]any{
				"type": "vless", "tag": "proxy", "server": serverHost, "server_port": 443,
				"uuid": testUUID, "flow": "xtls-rprx-vision",
				"tls": map[string]any{
					"enabled": true, "server_name": "www.microsoft.com",
					"utls":    map[string]any{"enabled": true, "fingerprint": "chrome"},
					"reality": map[string]any{"enabled": true, "public_key": testRealityKey, "short_id": "0123abcd"},
				},
			},
			map[string]any{"type": "direct", "tag": "direct"},
		},
		"route": map[string]any{
			"rules": []any{
				map[string]any{"action": "sniff"},
				map[string]any{"protocol": "dns", "action": "hijack-dns"},
				map[string]any{"ip_cidr": []any{serverHost + "/32"}, "action": "route", "outbound": "direct"},
				map[string]any{"ip_is_private": true, "action": "route", "outbound": "direct"},
			},
			"final": "proxy",
		},
	}
}

func mustJSON(t *testing.T, value any) []byte {
	t.Helper()
	data, err := json.Marshal(value)
	if err != nil {
		t.Fatal(err)
	}
	return data
}

func tunOf(t *testing.T, prepared []byte) (map[string]any, map[string]any) {
	t.Helper()
	var doc map[string]any
	if err := json.Unmarshal(prepared, &doc); err != nil {
		t.Fatalf("prepared config is not JSON: %v", err)
	}
	tun := doc["inbounds"].([]any)[0].(map[string]any)
	return tun, doc["route"].(map[string]any)
}

func TestPrepareServerProfileAddsMacRouting(t *testing.T) {
	prepared, info, err := prepareProfile(mustJSON(t, serverProfile()))
	if err != nil {
		t.Fatal(err)
	}
	tun, route := tunOf(t, prepared)
	if tun["auto_route"] != true {
		t.Error("auto_route not enabled")
	}
	if route["auto_detect_interface"] != true {
		t.Error("auto_detect_interface not enabled")
	}
	if tun["dns_mode"] != "hijack" || tun["mtu"] != float64(1400) {
		t.Errorf("existing tun fields changed: %v", tun)
	}
	if info.Endpoint != "proxy -> 212.19.134.251:443" {
		t.Errorf("endpoint %q", info.Endpoint)
	}
	if info.TunAddr4 != netip.MustParseAddr("172.19.0.1") || info.TunDNS4 != netip.MustParseAddr("172.19.0.2") {
		t.Errorf("tun addresses %v %v", info.TunAddr4, info.TunDNS4)
	}
	if len(info.Notes) != 2 {
		t.Errorf("notes %v", info.Notes)
	}
	if strings.Contains(strings.Join(info.Notes, " "), testUUID) {
		t.Error("notes leak the UUID")
	}
	// Preparing again changes nothing.
	again, info2, err := prepareProfile(prepared)
	if err != nil || len(info2.Notes) != 0 || string(again) != string(prepared) {
		t.Errorf("not idempotent: err=%v notes=%v", err, info2.Notes)
	}
}

func TestPrepareWindowsProfileDropsInterfaceName(t *testing.T) {
	profile := serverProfile()
	tun := profile["inbounds"].([]any)[0].(map[string]any)
	delete(tun, "dns_mode")
	tun["auto_route"] = true
	tun["strict_route"] = true
	tun["interface_name"] = "KZ-VPN"
	prepared, info, err := prepareProfile(mustJSON(t, profile))
	if err != nil {
		t.Fatal(err)
	}
	got, _ := tunOf(t, prepared)
	if _, ok := got["interface_name"]; ok {
		t.Error("Windows interface_name kept")
	}
	if got["strict_route"] != true {
		t.Error("strict_route dropped")
	}
	if len(info.Notes) != 2 { // interface_name + auto_detect_interface
		t.Errorf("notes %v", info.Notes)
	}
}

func TestPrepareKeepsTunDNSRouted(t *testing.T) {
	profile := serverProfile()
	tun := profile["inbounds"].([]any)[0].(map[string]any)
	tun["route_exclude_address"] = []any{"10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"}
	prepared, _, err := prepareProfile(mustJSON(t, profile))
	if err != nil {
		t.Fatal(err)
	}
	got, _ := tunOf(t, prepared)
	excludes := got["route_exclude_address"].([]any)
	joined := ""
	for _, item := range excludes {
		joined += item.(string) + " "
	}
	if strings.Contains(joined, "172.16.0.0/12") {
		t.Errorf("tun DNS still excluded: %s", joined)
	}
	for _, want := range []string{"10.0.0.0/8", "192.168.0.0/16", "fc00::/7"} {
		if !strings.Contains(joined, want) {
			t.Errorf("%s dropped: %s", want, joined)
		}
	}
}

func TestPrepareDefaultsTunDNSToNextAddress(t *testing.T) {
	profile := serverProfile()
	tun := profile["inbounds"].([]any)[0].(map[string]any)
	delete(tun, "dns_address")
	tun["address"] = []any{"10.9.0.1/30"}
	_, info, err := prepareProfile(mustJSON(t, profile))
	if err != nil {
		t.Fatal(err)
	}
	if info.TunDNS4 != netip.MustParseAddr("10.9.0.2") {
		t.Errorf("tun DNS %v", info.TunDNS4)
	}
}

func TestPrepareRejectsBrokenProfiles(t *testing.T) {
	example, err := os.ReadFile("kz-config.example.json")
	if err != nil {
		t.Fatal(err)
	}
	if _, _, err := prepareProfile(example); err == nil || !strings.Contains(err.Error(), "placeholder") {
		t.Errorf("example config accepted: %v", err)
	}

	cases := map[string]func(map[string]any){
		"zero uuid": func(p map[string]any) {
			p["outbounds"].([]any)[0].(map[string]any)["uuid"] = zeroUUID
		},
		"no outbounds": func(p map[string]any) { p["outbounds"] = []any{} },
		"no tun": func(p map[string]any) {
			p["inbounds"] = []any{map[string]any{"type": "mixed", "tag": "mixed-in"}}
		},
		"two tuns": func(p map[string]any) {
			tun := p["inbounds"].([]any)[0]
			p["inbounds"] = []any{tun, tun}
		},
		"no ipv4": func(p map[string]any) {
			p["inbounds"].([]any)[0].(map[string]any)["address"] = []any{"fdfe:dcba:9876::1/126"}
		},
	}
	for name, mutate := range cases {
		profile := serverProfile()
		mutate(profile)
		if _, _, err := prepareProfile(mustJSON(t, profile)); err == nil {
			t.Errorf("%s: accepted", name)
		}
	}
	for _, raw := range []string{"", "[]", "null", "{", `{"outbounds":[]} {}`} {
		if _, _, err := prepareProfile([]byte(raw)); err == nil {
			t.Errorf("%q accepted", raw)
		}
	}
}
