package proxy

import (
	"context"
	"errors"
	"fmt"
	"go/ast"
	"go/parser"
	"go/token"
	"net"
	"net/url"
	"os"
	"strings"
	"sync/atomic"
	"testing"
	"time"
)

func TestLocalManualAuthDiagnosticCodes(t *testing.T) {
	forbidManualTestNetwork(t)
	SetVKCookieAuth(false, "", nil)
	SetForceLegacyCaptcha(false)
	t.Setenv("VK_SKIP_VKCALLS", "")
	for _, test := range []struct { err error; code string }{
		{&net.DNSError{Err: "secret-response", Name: "private.invalid"}, "bootstrap_dns_failed"},
		{&net.OpError{Op: "dial", Err: context.DeadlineExceeded}, "bootstrap_network_timeout"},
		{errors.New("private-response"), "bootstrap_api_failed"},
		{&ManualAuthenticationRequiredError{Reason: "VK security challenge"}, "manual_authentication_required"},
	} {
		calls := 0
		_, err := getVKCredsManualOnlyWithRequest("offline-invite", func(string, string) (map[string]interface{}, error) { calls++; return nil, test.err })
		if calls != 1 || ManualBootstrapCode(err) != test.code { t.Fatalf("wrong bounded classification: %s", ManualBootstrapCode(err)) }
		if strings.Contains(err.Error(), "private") || strings.Contains(err.Error(), "secret-response") { t.Fatal("raw diagnostic leaked") }
	}
}

// Every test below is offline: authentication requests are an in-memory
// function, and transport dials are forbidden. No Proxy.Start is called.
func forbidManualTestNetwork(t *testing.T) *atomic.Int32 {
	t.Helper()
	var calls atomic.Int32
	SetDialHook(func(_, _ string) error {
		calls.Add(1)
		return errors.New("offline test forbids network")
	})
	t.Cleanup(func() {
		SetDialHook(nil)
		if calls.Load() != 0 {
			t.Errorf("unexpected network dial attempt: %d", calls.Load())
		}
	})
	return &calls
}

func localManualTestCreds() *TURNCreds {
	return &TURNCreds{
		Username: fmt.Sprintf("%d:test", time.Now().Add(8*time.Hour).Unix()),
		Password: "offline-test-password", Address: "127.0.0.1:3478",
		Addresses: []string{"127.0.0.1:3478"},
	}
}

func TestLocalManualAuthProviderExclusive(t *testing.T) {
	forbidManualTestNetwork(t)
	// Even an accidentally enabled global cookie setting must be bypassed.
	SetVKCookieAuth(true, "", nil)
	t.Cleanup(func() { SetVKCookieAuth(false, "", nil) })
	var calls atomic.Int32
	provided := localManualTestCreds()
	p := NewProxy(Config{
		NumConns: 1, CredPoolSize: 1,
		VKLink:        "invalid-test-link",
		CredCachePath: "must-not-be-read-or-written.json",
		SeededTURN:    &TURNCreds{Username: "do-not-use-seed"},
		TurnServer:    "must-not-override.invalid", TurnPort: "12345",
		CredentialFetcher: func(ctx context.Context, slot int) (*TURNCreds, error) {
			if ctx.Err() != nil || slot != 0 {
				t.Fatal("incorrect provider context/slot")
			}
			calls.Add(1)
			return provided, nil
		},
	})
	t.Cleanup(p.cancel)
	if p.config.CredCachePath != "" || p.config.SeededTURN != nil {
		t.Fatal("external provider imported a disk cache or seed")
	}
	address, result, _, err := p.resolveTURNAddr(0, false)
	if err != nil || address != provided.Address || result == nil || calls.Load() != 1 {
		t.Fatalf("pool did not exclusively use provider: address=%q calls=%d err=%v", address, calls.Load(), err)
	}
	result.Addresses[0] = "127.0.0.1:9999"
	if provided.Addresses[0] != "127.0.0.1:3478" {
		t.Fatal("provider value was mutated")
	}
	if p.RefreshCaptchaURL() != "" {
		t.Fatal("external provider refreshed CAPTCHA")
	}
}

func TestLocalManualAuthProviderFailureNoFallback(t *testing.T) {
	forbidManualTestNetwork(t)
	expected := errors.New("manual credentials not provided")
	p := NewProxy(Config{CredentialFetcher: func(context.Context, int) (*TURNCreds, error) { return nil, expected }})
	t.Cleanup(p.cancel)
	for _, block := range []bool{false, true} {
		_, _, err := p.fetchFreshCreds(block, 0)
		if !errors.Is(err, expected) {
			t.Fatalf("provider error replaced: %v", err)
		}
	}
	p.cancel()
	_, _, err := p.fetchFreshCreds(false, 0)
	if !errors.Is(err, context.Canceled) {
		t.Fatalf("cancelled provider called: %v", err)
	}
}

func TestLocalManualAuthProviderValidates(t *testing.T) {
	forbidManualTestNetwork(t)
	p := &Proxy{}
	for _, value := range []*TURNCreds{
		nil, {}, {Username: "u", Password: "p"},
		{Username: "u", Password: "p", Address: "bad"},
		{Username: "u", Password: "p", Address: "127.0.0.1:0"},
		{Username: "u", Password: "p", Address: "127.0.0.1:65536"},
	} {
		_, _, err := p.acceptExternalCreds(value)
		var manual *ManualAuthenticationRequiredError
		if !errors.As(err, &manual) {
			t.Fatalf("invalid credential not rejected: %v", err)
		}
	}
}

func manualSuccessResponse(step int) map[string]interface{} {
	switch step {
	case 1:
		return map[string]interface{}{"response": map[string]interface{}{"token": "offline-anonym"}}
	case 2:
		return map[string]interface{}{"response": map[string]interface{}{"user_id": float64(1), "secret": "offline-secret"}}
	case 3:
		return map[string]interface{}{"response": map[string]interface{}{"token": "offline-call"}}
	case 4:
		return map[string]interface{}{"session_key": "offline-session"}
	case 5:
		return map[string]interface{}{"turn_server": map[string]interface{}{"username": "offline-user", "credential": "offline-password", "urls": []interface{}{"turn:127.0.0.1:3478?transport=udp"}}}
	default:
		panic("unexpected authentication step")
	}
}

func TestLocalManualAuthStopsAtEveryChallengeStep(t *testing.T) {
	forbidManualTestNetwork(t)
	SetVKCookieAuth(false, "", nil)
	SetForceLegacyCaptcha(false)
	t.Setenv("VK_SKIP_VKCALLS", "")
	for challengeStep := 1; challengeStep <= 5; challengeStep++ {
		t.Run(fmt.Sprint(challengeStep), func(t *testing.T) {
			calls := 0
			_, err := getVKCredsManualOnlyWithRequest("offline-invite", func(requestURL, _ string) (map[string]interface{}, error) {
				calls++
				parsed, _ := url.Parse(requestURL)
				if strings.Contains(parsed.Path, "captcha") {
					t.Fatal("automatic CAPTCHA endpoint reached")
				}
				if calls == challengeStep {
					return map[string]interface{}{"error": map[string]interface{}{"error_code": float64(14), "redirect_uri": "https://example.invalid/verify?secret=do-not-log"}}, nil
				}
				return manualSuccessResponse(calls), nil
			})
			var manual *ManualAuthenticationRequiredError
			if !errors.As(err, &manual) || calls != challengeStep {
				t.Fatalf("challenge did not stop immediately: calls=%d err=%v", calls, err)
			}
			if strings.Contains(err.Error(), "do-not-log") {
				t.Fatal("challenge URL leaked in error")
			}
		})
	}
}

func TestLocalManualAuthNoFallbackOnUnknownResponse(t *testing.T) {
	forbidManualTestNetwork(t)
	SetVKCookieAuth(false, "", nil)
	SetForceLegacyCaptcha(false)
	t.Setenv("VK_SKIP_VKCALLS", "")
	for _, reply := range []map[string]interface{}{
		{"error": map[string]interface{}{"error_msg": "new security mechanism"}},
		{"response": map[string]interface{}{"validation_required": true}},
	} {
		calls := 0
		_, err := getVKCredsManualOnlyWithRequest("offline-invite", func(string, string) (map[string]interface{}, error) { calls++; return reply, nil })
		var manual *ManualAuthenticationRequiredError
		if !errors.As(err, &manual) || calls != 1 {
			t.Fatalf("unknown response retried: %d %v", calls, err)
		}
	}
}

func TestLocalManualAuthSuccessUsesOnlyFiveMockedRequests(t *testing.T) {
	forbidManualTestNetwork(t)
	SetVKCookieAuth(false, "", nil)
	SetForceLegacyCaptcha(false)
	t.Setenv("VK_SKIP_VKCALLS", "")
	calls := 0
	creds, err := getVKCredsManualOnlyWithRequest("offline-invite", func(string, string) (map[string]interface{}, error) {
		calls++
		return manualSuccessResponse(calls), nil
	})
	if err != nil || calls != 5 || creds.Address != "127.0.0.1:3478" {
		t.Fatalf("mock flow failed: calls=%d err=%v", calls, err)
	}
}

func TestLocalManualAuthGuardRejectsCookiesAndLatchedRetry(t *testing.T) {
	forbidManualTestNetwork(t)
	SetVKCookieAuth(true, "", nil)
	t.Cleanup(func() { SetVKCookieAuth(false, "", nil) })
	p := NewProxy(Config{DisableAutoCaptcha: true, VKLink: "offline-invite"})
	t.Cleanup(p.cancel)
	_, _, err := p.fetchFreshCreds(false, 0)
	var manual *ManualAuthenticationRequiredError
	if !errors.As(err, &manual) {
		t.Fatalf("cookie guard failed: %v", err)
	}
	SetVKCookieAuth(false, "", nil)
	_, _, second := p.fetchFreshCreds(true, 0)
	if second != manual || p.GetStats().AuthError == "" {
		t.Fatal("manual challenge not latched")
	}
	if p.RefreshCaptchaURL() != "" {
		t.Fatal("guarded proxy refreshed CAPTCHA")
	}
}

// Structural coverage supplements mock tests: no solver/fallback can be
// reached directly from the safe adapter; the only VK entry uses the
// request-injected path with manualOnly=true.
func TestLocalManualAuthAdapterHasNoAutoSolverCalls(t *testing.T) {
	data, err := os.ReadFile("manual_auth.go")
	if err != nil {
		t.Fatal(err)
	}
	file, err := parser.ParseFile(token.NewFileSet(), "manual_auth.go", data, 0)
	if err != nil {
		t.Fatal(err)
	}
	forbidden := map[string]bool{"GetVKCreds": true, "getVKCredsWithClientID": true, "solveCaptchaPoW": true, "callCaptchaNotRobotAPI": true, "GetVKCredsViaCookies": true, "cookieCredForSlot": true}
	ast.Inspect(file, func(n ast.Node) bool {
		call, ok := n.(*ast.CallExpr)
		if !ok {
			return true
		}
		name, ok := call.Fun.(*ast.Ident)
		if !ok {
			return true
		}
		if forbidden[name.Name] {
			t.Errorf("unsafe fallback call: %s", name.Name)
		}
		if name.Name == "getVKCredsViaVKCallsPathWithRequest" {
			last, ok := call.Args[len(call.Args)-1].(*ast.Ident)
			if !ok || last.Name != "true" {
				t.Error("request path is not guarded")
			}
		}
		return true
	})
}
