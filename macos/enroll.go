package main

import (
	"bytes"
	"context"
	"crypto/ecdh"
	"crypto/rand"
	"encoding/base64"
	"encoding/json"
	"errors"
	"fmt"
	"io"
	"net"
	"net/http"
	"os"
	"path/filepath"
	"regexp"
	"strings"
	"time"
)

// Registration through the owner's kzvk-enroll service, same contract as the
// Windows client (windows/EnrollClient.cs): one KZVK key registers one device
// and returns an ordinary (KZ) profile plus a VK profile. Nothing from the
// answer is printed.

const (
	enrollBase     = "https://kzvk.212-19-134-251.sslip.io:8443"
	serverHost     = "212.19.134.251"
	canonicalJoin  = "https://vk.ru/call/join/"
	answerLimit    = 1 << 20
	requestTimeout = 150 * time.Second // activation restarts server units
)

var (
	joinPrefixes = []string{"https://vk.ru/call/join/", "https://vk.com/call/join/", "https://www.vk.com/call/join/", "https://m.vk.com/call/join/", "https://vk.me/call/join/"}
	callID       = regexp.MustCompile(`^[A-Za-z0-9_-]{10,256}$`)
	keyPattern   = regexp.MustCompile(`^KZVK-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$`)
	uuidPattern  = regexp.MustCompile(`^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$`)
	hexPattern   = regexp.MustCompile(`^([0-9a-fA-F]{2}){1,8}$`)
	namePattern  = regexp.MustCompile(`[^\w .:+-]`)
)

type enrollFailure struct{ Code string }

func (e *enrollFailure) Error() string { return enrollMessage(e.Code) }

func normalizeKey(value string) (string, bool) {
	key := strings.ToUpper(strings.TrimSpace(value))
	return key, keyPattern.MatchString(key)
}

// normalizeCallURL accepts the forms VK copies (vk.com, vk.me, m.vk.com or the
// bare call id) and returns the canonical vk.ru link the server expects.
func normalizeCallURL(value string) (string, bool) {
	text := strings.TrimSpace(value)
	lower := strings.ToLower(text)
	for _, prefix := range joinPrefixes {
		if strings.HasPrefix(lower, prefix) {
			text = canonicalJoin + text[len(prefix):]
			break
		}
	}
	if !strings.Contains(text, "://") && !strings.Contains(text, "/") {
		text = canonicalJoin + text
	}
	if !strings.HasPrefix(text, canonicalJoin) || !callID.MatchString(text[len(canonicalJoin):]) {
		return "", false
	}
	return text, true
}

// loadDeviceKey returns the base64 X25519 public key of this Mac, creating
// the key pair on first use. The private half stays in device.key (0600).
func loadDeviceKey(dir string) (string, error) {
	path := filepath.Join(dir, "device.key")
	curve := ecdh.X25519()
	data, err := os.ReadFile(path)
	if err == nil {
		raw, decodeErr := base64.StdEncoding.DecodeString(strings.TrimSpace(string(data)))
		if decodeErr != nil || len(raw) != 32 {
			return "", fmt.Errorf("%s is damaged; delete it and activate a new key", path)
		}
		private, keyErr := curve.NewPrivateKey(raw)
		if keyErr != nil {
			return "", fmt.Errorf("%s is damaged: %v", path, keyErr)
		}
		return base64.StdEncoding.EncodeToString(private.PublicKey().Bytes()), nil
	}
	if !errors.Is(err, os.ErrNotExist) {
		return "", err
	}
	private, err := curve.GenerateKey(rand.Reader)
	if err != nil {
		return "", err
	}
	if err := writePrivateFile(path, []byte(base64.StdEncoding.EncodeToString(private.Bytes())+"\n")); err != nil {
		return "", err
	}
	return base64.StdEncoding.EncodeToString(private.PublicKey().Bytes()), nil
}

func deviceName() string {
	host, _ := os.Hostname()
	host = strings.TrimSuffix(strings.TrimSuffix(host, ".local"), ".lan")
	name := namePattern.ReplaceAllString("macos "+host, "")
	if len(name) > 48 {
		name = name[:48]
	}
	return strings.TrimSpace(name)
}

type enrollResult struct {
	KZ        json.RawMessage
	VK        json.RawMessage
	Recovered bool
}

type enrollClient struct {
	base   string
	client *http.Client
}

func newEnrollClient() enrollClient {
	transport := http.DefaultTransport.(*http.Transport).Clone()
	transport.DialContext = (&net.Dialer{Timeout: 30 * time.Second}).DialContext
	return enrollClient{base: enrollBase, client: &http.Client{
		Timeout:   requestTimeout,
		Transport: transport,
		CheckRedirect: func(*http.Request, []*http.Request) error {
			return http.ErrUseLastResponse
		},
	}}
}

// activate sends the key once and, if the answer was lost on the wire, once
// more: the server returns the same profiles to the same device key.
func (c enrollClient) activate(ctx context.Context, key, link, devicePublic, name string) (enrollResult, error) {
	body, err := json.Marshal(map[string]string{
		"key": key, "vk_call_url": link, "device_public_key": devicePublic, "device_name": name,
	})
	if err != nil {
		return enrollResult{}, err
	}
	result, err := c.once(ctx, body)
	var failure *enrollFailure
	if errors.As(err, &failure) && failure.Code == "network_error" {
		result, err = c.once(ctx, body)
		if errors.As(err, &failure) && failure.Code == "key_already_used" {
			return enrollResult{}, &enrollFailure{Code: "answer_lost"}
		}
	}
	return result, err
}

func (c enrollClient) once(ctx context.Context, body []byte) (enrollResult, error) {
	request, err := http.NewRequestWithContext(ctx, http.MethodPost, c.base+"/api/activate", bytes.NewReader(body))
	if err != nil {
		return enrollResult{}, err
	}
	request.Header.Set("Content-Type", "application/json; charset=utf-8")
	request.Header.Set("User-Agent", "KZ-VPN-macOS")
	response, err := c.client.Do(request)
	if err != nil {
		return enrollResult{}, &enrollFailure{Code: "network_error"}
	}
	defer response.Body.Close()
	data, err := io.ReadAll(io.LimitReader(response.Body, answerLimit+1))
	if err != nil {
		return enrollResult{}, &enrollFailure{Code: "network_error"}
	}
	if len(data) > answerLimit {
		return enrollResult{}, &enrollFailure{Code: "invalid_answer"}
	}
	var answer struct {
		Error     string          `json:"error"`
		KZ        json.RawMessage `json:"kz_profile"`
		VK        json.RawMessage `json:"vk_profile"`
		Recovered bool            `json:"recovered"`
	}
	parseErr := json.Unmarshal(data, &answer)
	if response.StatusCode != http.StatusOK {
		if parseErr == nil && answer.Error != "" {
			return enrollResult{}, &enrollFailure{Code: answer.Error}
		}
		if response.StatusCode >= 500 {
			return enrollResult{}, &enrollFailure{Code: "server_error"}
		}
		return enrollResult{}, &enrollFailure{Code: "forbidden"}
	}
	if parseErr != nil || len(answer.KZ) == 0 || len(answer.VK) == 0 {
		return enrollResult{}, &enrollFailure{Code: "invalid_answer"}
	}
	return enrollResult{KZ: answer.KZ, VK: answer.VK, Recovered: answer.Recovered}, nil
}

// validateKZProfile applies the checks of windows/EnrollmentSetup.BuildOrdinary
// so an unexpected answer never replaces a working profile.
func validateKZProfile(raw []byte) error {
	bad := &enrollFailure{Code: "invalid_kz_profile"}
	var doc struct {
		Inbounds []struct {
			Type    string   `json:"type"`
			Tag     string   `json:"tag"`
			Address []string `json:"address"`
		} `json:"inbounds"`
		Outbounds []struct {
			Type       string `json:"type"`
			Tag        string `json:"tag"`
			Server     string `json:"server"`
			ServerPort int    `json:"server_port"`
			UUID       string `json:"uuid"`
			Flow       string `json:"flow"`
			TLS        *struct {
				Enabled    bool   `json:"enabled"`
				ServerName string `json:"server_name"`
				UTLS       struct {
					Enabled     bool   `json:"enabled"`
					Fingerprint string `json:"fingerprint"`
				} `json:"utls"`
				Reality struct {
					Enabled   bool   `json:"enabled"`
					PublicKey string `json:"public_key"`
					ShortID   string `json:"short_id"`
				} `json:"reality"`
			} `json:"tls"`
		} `json:"outbounds"`
		Route struct {
			Final string `json:"final"`
			Rules []any  `json:"rules"`
		} `json:"route"`
	}
	if err := json.Unmarshal(raw, &doc); err != nil {
		return bad
	}
	if len(doc.Inbounds) != 1 || doc.Inbounds[0].Type != "tun" || doc.Inbounds[0].Tag != "tun-in" {
		return bad
	}
	if len(doc.Outbounds) != 2 {
		return bad
	}
	proxy, direct := doc.Outbounds[0], doc.Outbounds[1]
	if proxy.Type != "vless" || proxy.Tag != "proxy" || proxy.Server != serverHost || proxy.ServerPort != 443 {
		return bad
	}
	if proxy.Flow != "xtls-rprx-vision" || !uuidPattern.MatchString(proxy.UUID) || proxy.UUID == zeroUUID {
		return bad
	}
	if direct.Type != "direct" || direct.Tag != "direct" {
		return bad
	}
	tls := proxy.TLS
	if tls == nil || !tls.Enabled || tls.ServerName == "" || !tls.UTLS.Enabled || tls.UTLS.Fingerprint != "chrome" || !tls.Reality.Enabled {
		return bad
	}
	if key, err := base64.RawURLEncoding.DecodeString(tls.Reality.PublicKey); err != nil || len(key) != 32 {
		return bad
	}
	if !hexPattern.MatchString(tls.Reality.ShortID) {
		return bad
	}
	if doc.Route.Final != "proxy" || len(doc.Route.Rules) == 0 {
		return bad
	}
	if _, _, err := prepareProfile(raw); err != nil {
		return bad
	}
	return nil
}

// validateVKProfile is a light check: the Mac client does not run the VK mode
// yet, the profile is kept so a future VK mode does not need another key.
func validateVKProfile(raw []byte) error {
	var doc struct {
		Version  int    `json:"version"`
		Server   string `json:"server"`
		PeerKey  string `json:"peer_public_key"`
		Address  string `json:"address"`
		CallLink string `json:"vk_call_url"`
	}
	if err := json.Unmarshal(raw, &doc); err != nil || doc.Version != 1 || doc.PeerKey == "" || doc.Address == "" ||
		!strings.HasPrefix(doc.Server, serverHost+":") || !strings.HasPrefix(doc.CallLink, canonicalJoin) {
		return &enrollFailure{Code: "invalid_vk_profile"}
	}
	return nil
}

// saveProfiles stores both profiles. The previous config.json is kept as
// config.json.prev so a bad activation never leaves the Mac without a profile.
func saveProfiles(dir string, result enrollResult) (string, error) {
	kz, err := indentJSON(result.KZ)
	if err != nil {
		return "", &enrollFailure{Code: "invalid_kz_profile"}
	}
	vk, err := indentJSON(result.VK)
	if err != nil {
		return "", &enrollFailure{Code: "invalid_vk_profile"}
	}
	config := filepath.Join(dir, "config.json")
	if old, err := os.ReadFile(config); err == nil {
		if err := writePrivateFile(config+".prev", old); err != nil {
			return "", err
		}
	}
	if err := writePrivateFile(filepath.Join(dir, "vk-profile.json"), vk); err != nil {
		return "", err
	}
	if err := writePrivateFile(config, kz); err != nil {
		return "", err
	}
	return config, nil
}

func indentJSON(raw []byte) ([]byte, error) {
	var out bytes.Buffer
	if err := json.Indent(&out, raw, "", "  "); err != nil {
		return nil, err
	}
	out.WriteByte('\n')
	return out.Bytes(), nil
}

func enrollMessage(code string) string {
	switch code {
	case "unknown_key":
		return "key not found; check the input"
	case "key_already_used":
		return "this key has already been used; get a new one"
	case "answer_lost":
		return "the server accepted the key but the answer was lost; this Mac is registered — get a new key and activate again, the address and settings are kept"
	case "key_expired":
		return "the key has expired; get a new one"
	case "invalid_call_url":
		return "the VK call link looks wrong"
	case "invalid_device_key":
		return "the device key was rejected"
	case "too_many_devices":
		return "the server's device limit is reached"
	case "too_many_attempts":
		return "too many attempts; wait 5 minutes"
	case "address_pool_exhausted":
		return "the server has no free addresses left"
	case "invalid_answer":
		return "the server returned an incomplete answer"
	case "invalid_kz_profile":
		return "the server returned an unexpected KZ profile; local profiles were not changed"
	case "invalid_vk_profile":
		return "the server returned an unexpected VK profile; local profiles were not changed"
	case "network_error":
		return "no connection to the registration server"
	case "forbidden":
		return "the server rejected the request"
	case "server_error":
		return "the registration server did not respond"
	}
	if code == "" {
		code = "server_error"
	}
	return "registration failed: " + code
}
