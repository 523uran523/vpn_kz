package main

import (
	"context"
	"encoding/base64"
	"encoding/json"
	"errors"
	"net/http"
	"net/http/httptest"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
)

func TestNormalizeKey(t *testing.T) {
	if key, ok := normalizeKey("  kzvk-abcd-2345-wxyz "); !ok || key != "KZVK-ABCD-2345-WXYZ" {
		t.Errorf("got %q %v", key, ok)
	}
	for _, bad := range []string{"", "KZVK-ABCD-2345", "KZVK-ABC1-2345-WXYZ", "KZVK-ABCD-2345-WXYZ-1", "XXXX-ABCD-2345-WXYZ"} {
		if _, ok := normalizeKey(bad); ok {
			t.Errorf("%q accepted", bad)
		}
	}
}

func TestNormalizeCallURL(t *testing.T) {
	want := "https://vk.ru/call/join/AbC_def-123456"
	for _, input := range []string{
		want, " https://vk.com/call/join/AbC_def-123456 ", "https://vk.me/call/join/AbC_def-123456",
		"https://m.vk.com/call/join/AbC_def-123456", "AbC_def-123456",
	} {
		if got, ok := normalizeCallURL(input); !ok || got != want {
			t.Errorf("%q -> %q %v", input, got, ok)
		}
	}
	for _, bad := range []string{"", "https://vk.ru/call/join/short", "https://example.com/call/join/AbC_def-123456", "https://vk.ru/call/join/AbC def-123456", "vk.ru/call/join/AbC_def-123456"} {
		if _, ok := normalizeCallURL(bad); ok {
			t.Errorf("%q accepted", bad)
		}
	}
}

func TestDeviceKeyIsStableAndPrivate(t *testing.T) {
	dir := filepath.Join(t.TempDir(), "KZVPN")
	first, err := loadDeviceKey(dir)
	if err != nil {
		t.Fatal(err)
	}
	if raw, err := base64.StdEncoding.DecodeString(first); err != nil || len(raw) != 32 {
		t.Fatalf("public key %q", first)
	}
	second, err := loadDeviceKey(dir)
	if err != nil || second != first {
		t.Errorf("key changed: %v", err)
	}
	info, err := os.Stat(filepath.Join(dir, "device.key"))
	if err != nil || info.Mode().Perm() != 0o600 {
		t.Errorf("device.key mode: %v %v", info, err)
	}
	if dirInfo, _ := os.Stat(dir); dirInfo.Mode().Perm() != 0o700 {
		t.Errorf("folder mode %v", dirInfo.Mode().Perm())
	}
	if err := os.WriteFile(filepath.Join(dir, "device.key"), []byte("garbage"), 0o600); err != nil {
		t.Fatal(err)
	}
	if _, err := loadDeviceKey(dir); err == nil {
		t.Error("damaged device.key accepted")
	}
}

func vkProfile() map[string]any {
	return map[string]any{
		"version": 1, "server": serverHost + ":56001", "vk_call_url": "https://vk.ru/call/join/AbC_def-123456",
		"peer_public_key": base64.StdEncoding.EncodeToString(make([]byte, 32)), "address": "10.77.77.8/32",
		"dns": []any{"1.1.1.1", "1.0.0.1"}, "mtu": 1280,
	}
}

func testClient(server *httptest.Server) enrollClient {
	return enrollClient{base: server.URL, client: server.Client()}
}

func TestActivateSavesValidatedProfiles(t *testing.T) {
	var got map[string]string
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost || r.URL.Path != "/api/activate" {
			http.NotFound(w, r)
			return
		}
		_ = json.NewDecoder(r.Body).Decode(&got)
		_ = json.NewEncoder(w).Encode(map[string]any{
			"ok": true, "address": "10.77.77.8/32", "kz_uuid": testUUID,
			"kz_profile": serverProfile(), "vk_profile": vkProfile(),
		})
	}))
	defer server.Close()

	dir := filepath.Join(t.TempDir(), "KZVPN")
	if err := ensurePrivateDir(dir); err != nil {
		t.Fatal(err)
	}
	if err := os.WriteFile(filepath.Join(dir, "config.json"), []byte(`{"old":true}`), 0o600); err != nil {
		t.Fatal(err)
	}
	result, err := testClient(server).activate(context.Background(), "KZVK-ABCD-2345-WXYZ", "https://vk.ru/call/join/AbC_def-123456", "cHVibGlj", "macos test")
	if err != nil {
		t.Fatal(err)
	}
	if got["key"] != "KZVK-ABCD-2345-WXYZ" || got["device_public_key"] != "cHVibGlj" || got["device_name"] != "macos test" || !strings.HasPrefix(got["vk_call_url"], canonicalJoin) {
		t.Errorf("request body %v", got)
	}
	if err := validateKZProfile(result.KZ); err != nil {
		t.Fatal(err)
	}
	if err := validateVKProfile(result.VK); err != nil {
		t.Fatal(err)
	}
	path, err := saveProfiles(dir, result)
	if err != nil {
		t.Fatal(err)
	}
	for _, name := range []string{"config.json", "config.json.prev", "vk-profile.json"} {
		info, err := os.Stat(filepath.Join(dir, name))
		if err != nil || info.Mode().Perm() != 0o600 {
			t.Errorf("%s: %v %v", name, info, err)
		}
	}
	if prev, _ := os.ReadFile(path + ".prev"); string(prev) != `{"old":true}` {
		t.Errorf("previous profile not kept: %s", prev)
	}
	saved, _ := os.ReadFile(path)
	if _, _, err := prepareProfile(saved); err != nil {
		t.Errorf("saved profile does not prepare: %v", err)
	}
}

func TestActivateReportsServerErrors(t *testing.T) {
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		w.WriteHeader(http.StatusForbidden)
		_, _ = w.Write([]byte(`{"error":"key_expired"}`))
	}))
	defer server.Close()
	_, err := testClient(server).activate(context.Background(), "KZVK-ABCD-2345-WXYZ", canonicalJoin+"AbC_def-123456", "cHVibGlj", "m")
	var failure *enrollFailure
	if !errors.As(err, &failure) || failure.Code != "key_expired" {
		t.Errorf("got %v", err)
	}
}

func TestActivateRetriesLostAnswer(t *testing.T) {
	var calls atomic.Int32
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if calls.Add(1) == 1 {
			// The key is spent, then the connection drops while units restart.
			conn, _, err := w.(http.Hijacker).Hijack()
			if err == nil {
				conn.Close()
			}
			return
		}
		w.WriteHeader(http.StatusForbidden)
		_, _ = w.Write([]byte(`{"error":"key_already_used"}`))
	}))
	defer server.Close()
	_, err := testClient(server).activate(context.Background(), "KZVK-ABCD-2345-WXYZ", canonicalJoin+"AbC_def-123456", "cHVibGlj", "m")
	var failure *enrollFailure
	if !errors.As(err, &failure) || failure.Code != "answer_lost" || calls.Load() != 2 {
		t.Errorf("got %v after %d calls", err, calls.Load())
	}
}

func TestActivateRecoveredAnswerOnRetry(t *testing.T) {
	var calls atomic.Int32
	server := httptest.NewTLSServer(http.HandlerFunc(func(w http.ResponseWriter, r *http.Request) {
		if calls.Add(1) == 1 {
			conn, _, err := w.(http.Hijacker).Hijack()
			if err == nil {
				conn.Close()
			}
			return
		}
		_ = json.NewEncoder(w).Encode(map[string]any{"ok": true, "recovered": true, "kz_profile": serverProfile(), "vk_profile": vkProfile()})
	}))
	defer server.Close()
	result, err := testClient(server).activate(context.Background(), "KZVK-ABCD-2345-WXYZ", canonicalJoin+"AbC_def-123456", "cHVibGlj", "m")
	if err != nil || !result.Recovered {
		t.Errorf("got %v recovered=%v", err, result.Recovered)
	}
}

func TestValidateKZProfileRejectsUnexpected(t *testing.T) {
	cases := map[string]func(map[string]any){
		"other server": func(p map[string]any) { p["outbounds"].([]any)[0].(map[string]any)["server"] = "203.0.113.5" },
		"zero uuid":    func(p map[string]any) { p["outbounds"].([]any)[0].(map[string]any)["uuid"] = zeroUUID },
		"bad key": func(p map[string]any) {
			p["outbounds"].([]any)[0].(map[string]any)["tls"].(map[string]any)["reality"].(map[string]any)["public_key"] = "short"
		},
		"odd short id": func(p map[string]any) {
			p["outbounds"].([]any)[0].(map[string]any)["tls"].(map[string]any)["reality"].(map[string]any)["short_id"] = "abc"
		},
		"no tun": func(p map[string]any) { p["inbounds"] = []any{} },
		"final":  func(p map[string]any) { p["route"].(map[string]any)["final"] = "direct" },
	}
	for name, mutate := range cases {
		profile := serverProfile()
		mutate(profile)
		if err := validateKZProfile(mustJSON(t, profile)); err == nil {
			t.Errorf("%s accepted", name)
		}
	}
	if err := validateVKProfile([]byte(`{"version":1}`)); err == nil {
		t.Error("incomplete VK profile accepted")
	}
}

func TestDeviceNameIsSafe(t *testing.T) {
	name := deviceName()
	if name == "" || len(name) > 48 || namePattern.MatchString(name) {
		t.Errorf("device name %q", name)
	}
}

func TestRunFlags(t *testing.T) {
	if code := run([]string{"-version"}); code != 0 {
		t.Errorf("-version: %d", code)
	}
	if code := run([]string{"-config", "kz-config.example.json", "-check"}); code != 1 {
		t.Errorf("example config passed -check: %d", code)
	}
	if code := run([]string{"stray"}); code != 2 {
		t.Errorf("stray argument: %d", code)
	}
	if code := run([]string{"-activate", "bad"}); code != 1 {
		t.Errorf("bad key: %d", code)
	}
}
