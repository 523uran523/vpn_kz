package main

import (
	"bytes"
	"encoding/json"
	"errors"
	"fmt"
	"net/netip"
	"strings"
)

// profileInfo describes what the wrapper needs to know about a prepared
// profile. It never carries the UUID or Reality keys.
type profileInfo struct {
	Endpoint string       // "proxy -> 212.19.134.251:443"
	TunAddr4 netip.Addr   // 172.19.0.1 — used to detect that the utun is up
	TunDNS4  netip.Addr   // 172.19.0.2 — the system DNS points here while connected
	Notes    []string     // adjustments made for macOS, printed to the user
	Inbounds int          // for the summary line
	Outbound int          // for the summary line
	Excluded []netip.Addr // tun addresses that must stay routed into the tunnel
}

const zeroUUID = "00000000-0000-0000-0000-000000000000"

// prepareProfile turns a KZ sing-box profile into the configuration sing-box
// runs on macOS. The enrollment service returns the profile without routing
// switches (Android's VpnService and the Windows client supply them), so on a
// Mac sing-box would create a utun that no traffic goes through. Here the
// wrapper adds them:
//   - tun.auto_route: default routes into the utun;
//   - route.auto_detect_interface: outbound sockets bind to the physical
//     interface, otherwise the connection to the server loops into the tunnel;
//   - a non-utun interface_name (the Windows profile uses "KZ-VPN") is dropped,
//     macOS only accepts utunN;
//   - route_exclude_address entries that cover the tun's own DNS address are
//     dropped, otherwise the system DNS pointed at the tunnel goes nowhere.
//
// Unknown fields are preserved as they are.
func prepareProfile(raw []byte) ([]byte, profileInfo, error) {
	var info profileInfo
	doc, err := decodeObject(raw)
	if err != nil {
		return nil, info, fmt.Errorf("config is not valid JSON: %w", err)
	}
	if err := rejectPlaceholders(doc); err != nil {
		return nil, info, err
	}

	outbounds, _ := doc["outbounds"].([]any)
	if len(outbounds) == 0 {
		return nil, info, errors.New("config has no outbounds")
	}
	info.Outbound = len(outbounds)
	info.Endpoint = primaryEndpoint(outbounds)
	if info.Endpoint == "" {
		return nil, info, errors.New("config has no outbound with a server address")
	}

	inbounds, _ := doc["inbounds"].([]any)
	info.Inbounds = len(inbounds)
	var tun map[string]any
	for _, item := range inbounds {
		inbound, ok := item.(map[string]any)
		if !ok {
			continue
		}
		if kind, _ := inbound["type"].(string); kind == "tun" {
			if tun != nil {
				return nil, info, errors.New("config has more than one tun inbound")
			}
			tun = inbound
		}
	}
	if tun == nil {
		return nil, info, errors.New("config has no tun inbound")
	}

	addr4, err := tunIPv4(tun)
	if err != nil {
		return nil, info, err
	}
	info.TunAddr4 = addr4.Addr()
	info.TunDNS4 = tunDNS4(tun, addr4)
	info.Excluded = []netip.Addr{info.TunAddr4, info.TunDNS4}
	if mode, _ := tun["dns_mode"].(string); mode == "disabled" {
		// Nothing answers on the tun DNS address; leave the system DNS alone.
		info.TunDNS4 = netip.Addr{}
	}

	if on, _ := tun["auto_route"].(bool); !on {
		tun["auto_route"] = true
		info.Notes = append(info.Notes, "tun.auto_route enabled (the profile had no routes for macOS)")
	}
	if name, ok := tun["interface_name"].(string); ok && !strings.HasPrefix(name, "utun") {
		delete(tun, "interface_name")
		info.Notes = append(info.Notes, fmt.Sprintf("tun.interface_name %q dropped (macOS only allows utunN)", name))
	}
	if dropped := filterExcludes(tun, info.Excluded); len(dropped) > 0 {
		info.Notes = append(info.Notes, "route_exclude_address no longer excludes "+strings.Join(dropped, ", ")+" (covers the tun DNS)")
	}

	route, _ := doc["route"].(map[string]any)
	if route == nil {
		route = map[string]any{}
		doc["route"] = route
	}
	if on, _ := route["auto_detect_interface"].(bool); !on {
		route["auto_detect_interface"] = true
		info.Notes = append(info.Notes, "route.auto_detect_interface enabled (prevents a routing loop to the server)")
	}

	var out bytes.Buffer
	encoder := json.NewEncoder(&out)
	encoder.SetEscapeHTML(false)
	encoder.SetIndent("", "  ")
	if err := encoder.Encode(doc); err != nil {
		return nil, info, err
	}
	return out.Bytes(), info, nil
}

func decodeObject(raw []byte) (map[string]any, error) {
	decoder := json.NewDecoder(bytes.NewReader(raw))
	decoder.UseNumber()
	var doc map[string]any
	if err := decoder.Decode(&doc); err != nil {
		return nil, err
	}
	if doc == nil {
		return nil, errors.New("top level is not an object")
	}
	if decoder.More() {
		return nil, errors.New("trailing data after the JSON object")
	}
	return doc, nil
}

// rejectPlaceholders catches kz-config.example.json copied without filling it
// in. sing-box would only say "invalid public_key" or connect with a zero UUID.
func rejectPlaceholders(value any) error {
	switch v := value.(type) {
	case map[string]any:
		for key, item := range v {
			if key == "uuid" {
				if text, _ := item.(string); text == zeroUUID {
					return errors.New("config still has the placeholder UUID from kz-config.example.json; activate a key or use your own profile")
				}
			}
			if err := rejectPlaceholders(item); err != nil {
				return err
			}
		}
	case []any:
		for _, item := range v {
			if err := rejectPlaceholders(item); err != nil {
				return err
			}
		}
	case string:
		if strings.Contains(v, "REPLACE_WITH") {
			return errors.New("config still has REPLACE_WITH_... placeholders from kz-config.example.json")
		}
	}
	return nil
}

func primaryEndpoint(outbounds []any) string {
	for _, item := range outbounds {
		ob, ok := item.(map[string]any)
		if !ok {
			continue
		}
		server, ok := ob["server"].(string)
		if !ok || server == "" {
			continue
		}
		port := ""
		if value, ok := ob["server_port"].(json.Number); ok {
			port = ":" + value.String()
		}
		if tag, _ := ob["tag"].(string); tag != "" {
			return tag + " -> " + server + port
		}
		return server + port
	}
	return ""
}

func stringList(value any) []string {
	switch v := value.(type) {
	case string:
		return []string{v}
	case []any:
		out := make([]string, 0, len(v))
		for _, item := range v {
			if text, ok := item.(string); ok {
				out = append(out, text)
			}
		}
		return out
	}
	return nil
}

func tunIPv4(tun map[string]any) (netip.Prefix, error) {
	candidates := append(stringList(tun["address"]), stringList(tun["inet4_address"])...)
	for _, text := range candidates {
		prefix, err := netip.ParsePrefix(text)
		if err == nil && prefix.Addr().Is4() {
			return prefix, nil
		}
	}
	return netip.Prefix{}, errors.New("tun inbound has no IPv4 address")
}

// tunDNS4 mirrors sing-tun: dns_address when given, otherwise the address
// right after the tun's own one (172.19.0.1/30 -> 172.19.0.2).
func tunDNS4(tun map[string]any, addr4 netip.Prefix) netip.Addr {
	for _, text := range stringList(tun["dns_address"]) {
		if addr, err := netip.ParseAddr(text); err == nil && addr.Is4() {
			return addr
		}
	}
	return addr4.Addr().Next()
}

func filterExcludes(tun map[string]any, keep []netip.Addr) []string {
	var dropped []string
	for _, key := range []string{"route_exclude_address", "inet4_route_exclude_address"} {
		list, ok := tun[key].([]any)
		if !ok {
			continue
		}
		kept := make([]any, 0, len(list))
		for _, item := range list {
			text, _ := item.(string)
			prefix, err := netip.ParsePrefix(text)
			if err == nil && coversAny(prefix, keep) {
				dropped = append(dropped, text)
				continue
			}
			kept = append(kept, item)
		}
		if len(kept) == 0 {
			delete(tun, key)
		} else {
			tun[key] = kept
		}
	}
	return dropped
}

func coversAny(prefix netip.Prefix, addrs []netip.Addr) bool {
	for _, addr := range addrs {
		if addr.IsValid() && prefix.Contains(addr) {
			return true
		}
	}
	return false
}
