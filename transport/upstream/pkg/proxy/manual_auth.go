package proxy

// Local safety adapter. Upstream transport and GPL-3.0 notices are retained.
// This file does not access browser storage or solve authentication challenges.

import (
	"context"
	"errors"
	"fmt"
	"net"
	"strconv"
	"strings"
)

// CredentialFetcher supplies credentials for a pool slot. It can be called
// concurrently, must honor ctx, and must not return a mutable shared value.
// Supplying it to Config makes it the exclusive source: no network fallback.
type CredentialFetcher func(ctx context.Context, slot int) (*TURNCreds, error)

// ManualAuthenticationRequiredError asks the user to authenticate themselves.
// ChallengeURL may contain a session token: keep it local, never log it.
type ManualAuthenticationRequiredError struct {
	Reason       string
	ChallengeURL string
}

func (e *ManualAuthenticationRequiredError) Error() string {
	return "manual authentication required: complete verification yourself in VK, then retry; automatic challenge solving is disabled"
}

func (p *Proxy) authenticationError() string {
	if manualErr := p.manualAuthErr.Load(); manualErr != nil {
		return manualErr.Error()
	}
	if p.config.CredentialFetcher != nil || p.config.DisableAutoCaptcha {
		return ""
	}
	return CookieAuthFatalError()
}

func (p *Proxy) fetchExternalCreds(slot int) (string, *TURNCreds, error) {
	if err := p.ctx.Err(); err != nil {
		return "", nil, err
	}
	creds, err := p.config.CredentialFetcher(p.ctx, slot)
	if err != nil {
		return "", nil, err // exclusive provider: never fall back to VK
	}
	return p.acceptExternalCreds(creds)
}

// acceptExternalCreds validates and copies before the pool mutates a value.
// External credentials are used verbatim: overrides must not redirect a
// manually supplied username/password to another TURN server.
func (p *Proxy) acceptExternalCreds(creds *TURNCreds) (string, *TURNCreds, error) {
	if creds == nil || creds.Username == "" || creds.Password == "" {
		return "", nil, &ManualAuthenticationRequiredError{Reason: "missing TURN credentials"}
	}
	copyCreds := *creds
	copyCreds.Addresses = append([]string(nil), creds.Addresses...)
	if len(copyCreds.Addresses) == 0 && creds.Address != "" {
		copyCreds.Addresses = []string{creds.Address}
	}
	if len(copyCreds.Addresses) == 0 {
		return "", nil, &ManualAuthenticationRequiredError{Reason: "missing TURN address"}
	}
	for _, address := range copyCreds.Addresses {
		host, port, err := net.SplitHostPort(address)
		portNumber, portErr := strconv.Atoi(port)
		if err != nil || strings.TrimSpace(host) == "" || portErr != nil || portNumber < 1 || portNumber > 65535 || strings.ContainsAny(host, "\r\n\t /\\") {
			return "", nil, &ManualAuthenticationRequiredError{Reason: "invalid TURN address"}
		}
	}
	copyCreds.Address = copyCreds.Addresses[0]
	host, _, _ := net.SplitHostPort(copyCreds.Address)
	p.turnServerIP.Store(host)
	return copyCreds.Address, &copyCreds, nil
}

// No fallback is intentional: even a novel/unrecognized security response
// cannot lead into legacy authentication or automated PoW/slider solvers.
func getVKCredsManualOnly(linkID string) (*TURNCreds, error) {
	return getVKCredsManualOnlyWithRequest(linkID, vkCallsPost)
}

func getVKCredsManualOnlyWithRequest(linkID string, request func(string, string) (map[string]interface{}, error)) (*TURNCreds, error) {
	if cookieAuthEnabled.Load() {
		return nil, &ManualAuthenticationRequiredError{Reason: "cookie authentication must be disabled"}
	}
	if strings.TrimSpace(linkID) == "" {
		return nil, &ManualAuthenticationRequiredError{Reason: "missing call link"}
	}
	creds, err := getVKCredsViaVKCallsPathWithRequest(linkID, request, true)
	if err == nil {
		return creds, nil
	}
	var manual *ManualAuthenticationRequiredError
	if errors.As(err, &manual) {
		return nil, manual
	}
	var unavailable *CallUnavailableError
	if errors.As(err, &unavailable) {
		return nil, unavailable
	}
	// Do not embed the upstream error: it can contain response bodies/tokens.
	var dns *net.DNSError
	if errors.As(err, &dns) {
		return nil, &ManualAuthenticationRequiredError{Reason: "bootstrap_dns_failed"}
	}
	var network net.Error
	if errors.As(err, &network) {
		if network.Timeout() {
			return nil, &ManualAuthenticationRequiredError{Reason: "bootstrap_network_timeout"}
		}
		return nil, &ManualAuthenticationRequiredError{Reason: "bootstrap_network_failed"}
	}
	return nil, &ManualAuthenticationRequiredError{Reason: "anonymous call authentication did not complete"}
}

func ManualBootstrapCode(err error) string {
	var manual *ManualAuthenticationRequiredError
	if !errors.As(err, &manual) {
		return "bootstrap_failed"
	}
	switch manual.Reason {
	case "bootstrap_dns_failed", "bootstrap_network_timeout", "bootstrap_network_failed":
		return manual.Reason
	case "anonymous call authentication did not complete":
		return "bootstrap_api_failed"
	default:
		return "manual_authentication_required"
	}
}

func manualChallengeError(response map[string]interface{}) error {
	var scan func(interface{}) (bool, string)
	scan = func(value interface{}) (bool, string) {
		switch v := value.(type) {
		case map[string]interface{}:
			for key, item := range v {
				lower := strings.ToLower(key)
				switch lower {
				case "captcha_sid", "captcha_img", "captcha_url", "redirect_uri", "validation_url", "challenge_url", "security_check", "validation_required", "captcha_required", "error":
					if item != nil && item != false && item != "" {
						url, _ := item.(string)
						if !strings.HasPrefix(url, "https://") {
							url = ""
						}
						return true, url
					}
				case "error_code":
					if fmt.Sprint(item) == "14" || fmt.Sprint(item) == "17" {
						return true, ""
					}
				}
				if found, url := scan(item); found {
					return true, url
				}
			}
		case []interface{}:
			for _, item := range v {
				if found, url := scan(item); found {
					return true, url
				}
			}
		}
		return false, ""
	}
	if found, url := scan(response); found {
		return &ManualAuthenticationRequiredError{Reason: "VK security challenge", ChallengeURL: url}
	}
	return nil
}
