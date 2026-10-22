// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"encoding/json"
	"errors"
	"io"
	"net"
	"net/netip"
	"net/url"
	"os"
	"path/filepath"
	"regexp"
	"strconv"
	"strings"
	"time"

	"github.com/cacggghp/vk-turn-proxy/pkg/proxy"
)

const localListen = "127.0.0.1:19090"
const localClient = "127.0.0.1:19091"
const maxJSONBytes = 65536

type config struct {
	// Runtime-only options. Never rewrite or extend the private credential file.
	UseUDP             bool   `json:"-"`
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

// Validation messages are fixed strings: never echo links, paths or credentials.
func (c config) validate() error {
	if c.Version != 1 {
		return errors.New("version must be 1")
	}
	if c.Listen != localListen || c.Client != localClient {
		return errors.New("fixed loopback endpoints are required")
	}
	host, port, err := net.SplitHostPort(c.Server)
	ip, ipErr := netip.ParseAddr(host)
	if err != nil || ipErr != nil || !publicIPv4(ip) || port != "56001" {
		return errors.New("server must be a public IPv4 address on port 56001")
	}
	u, err := url.Parse(c.VKCallURL)
	if err != nil || u.Scheme != "https" || u.Host != "vk.ru" || u.User != nil || u.RawQuery != "" || u.Fragment != "" || u.RawPath != "" || !strings.HasPrefix(u.Path, "/call/join/") || !callID.MatchString(strings.TrimPrefix(u.Path, "/call/join/")) {
		return errors.New("a plain HTTPS VK call invitation URL is required")
	}
	if c.NumConns < 1 || c.NumConns > 10 {
		return errors.New("num_conns must be between 1 and 10")
	}
	switch c.CredentialMode {
	case "manual-file":
		if !localAbsolutePath(c.CredentialsFile) || c.AllowAnonymousLink {
			return errors.New("manual-file requires an absolute local credential path and no anonymous permission")
		}
	case "anonymous-link":
		if !c.AllowAnonymousLink || c.CredentialsFile != "" {
			return errors.New("anonymous-link requires explicit permission and no credential file")
		}
	default:
		return errors.New("credential_mode must be manual-file or anonymous-link")
	}
	return nil
}

var callID = regexp.MustCompile(`^[A-Za-z0-9_-]{10,256}$`)

// IsGlobalUnicast alone includes private and documentation ranges.
func publicIPv4(ip netip.Addr) bool {
	if !ip.Is4() || !ip.IsGlobalUnicast() || ip.IsPrivate() {
		return false
	}
	for _, cidr := range []string{"0.0.0.0/8", "100.64.0.0/10", "127.0.0.0/8", "169.254.0.0/16", "192.0.0.0/24", "192.0.2.0/24", "192.88.99.0/24", "198.18.0.0/15", "198.51.100.0/24", "203.0.113.0/24", "240.0.0.0/4"} {
		if netip.MustParsePrefix(cidr).Contains(ip) {
			return false
		}
	}
	return true
}

func localAbsolutePath(path string) bool {
	return filepath.IsAbs(path) && !strings.HasPrefix(path, `\\`) && !strings.HasPrefix(path, "//") && !strings.ContainsAny(path, "\r\n\x00") && !strings.Contains(strings.TrimPrefix(filepath.Clean(path), filepath.VolumeName(path)), ":")
}

func readJSON(path string, destination any) error {
	if !localAbsolutePath(path) {
		return errors.New("an absolute local file path is required")
	}
	info, err := os.Lstat(path)
	if err != nil || !info.Mode().IsRegular() || info.Size() > maxJSONBytes {
		return errors.New("cannot read a regular JSON file within the size limit")
	}
	f, err := os.Open(path)
	if err != nil {
		return errors.New("cannot open JSON file")
	}
	defer f.Close()
	d := json.NewDecoder(io.LimitReader(f, maxJSONBytes+1))
	d.DisallowUnknownFields()
	if err := d.Decode(destination); err != nil {
		return errors.New("invalid JSON schema")
	}
	var extra any
	if d.Decode(&extra) != io.EOF {
		return errors.New("unexpected trailing JSON data")
	}
	return nil
}

func loadConfig(path string) (config, error) {
	var c config
	if err := readJSON(path, &c); err != nil {
		return c, err
	}
	return c, c.validate()
}

type manualCredentials struct {
	Username  string `json:"username"`
	Password  string `json:"password"`
	Address   string `json:"address"`
	ExpiresAt string `json:"expires_at"`
}

func loadManualCredentials(path string, now time.Time) (*proxy.TURNCreds, error) {
	var c manualCredentials
	if err := readJSON(path, &c); err != nil {
		return nil, errors.New("manual credentials file is unavailable or invalid")
	}
	if c.Username == "" || c.Password == "" || len(c.Username) > 4096 || len(c.Password) > 4096 || strings.ContainsAny(c.Username+c.Password, "\r\n\x00") {
		return nil, errors.New("manual credentials have invalid fields")
	}
	host, port, err := net.SplitHostPort(c.Address)
	p, perr := strconv.Atoi(port)
	// Numeric public IPv4 only: no DNS resolution or private relay surprise.
	ip, iperr := netip.ParseAddr(host)
	if err != nil || perr != nil || p < 1 || p > 65535 || iperr != nil || !publicIPv4(ip) {
		return nil, errors.New("manual TURN address must be a public IPv4 address and port")
	}
	expires, err := time.Parse(time.RFC3339, c.ExpiresAt)
	if err != nil || !expires.After(now.Add(time.Minute)) {
		return nil, errors.New("manual credentials are expired or need renewal")
	}
	return &proxy.TURNCreds{Username: c.Username, Password: c.Password, Address: c.Address, Addresses: []string{c.Address}}, nil
}
