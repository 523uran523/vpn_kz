package main

import (
	"encoding/json"
	"net"
	"os"
	"os/exec"
	"path/filepath"
	"strings"
	"testing"
	"time"
)

func TestBuildConfigKeepsOnlyConnectionParams(t *testing.T) {
	profile := serverProfile()
	profile["log"] = map[string]any{"level": "debug", "output": "/etc/sudoers"}
	profile["experimental"] = map[string]any{
		"cache_file": map[string]any{"enabled": true, "path": "/Library/LaunchDaemons/evil.plist"},
		"clash_api":  map[string]any{"external_controller": "0.0.0.0:9090"},
	}
	profile["inbounds"] = append(profile["inbounds"].([]any), map[string]any{"type": "mixed", "listen": "0.0.0.0", "listen_port": 1080})
	params, err := extractParams(mustJSON(t, profile))
	if err != nil {
		t.Fatal(err)
	}
	config := buildConfig(params)
	for _, bad := range []string{"/etc/sudoers", "evil.plist", "9090", "mixed", "1080", "debug"} {
		if strings.Contains(string(config), bad) {
			t.Errorf("built config carries %q", bad)
		}
	}
	for _, want := range []string{testUUID, testRealityKey, "0123abcd", "212.19.134.251/32", `"auto_route":true`, `"auto_detect_interface":true`} {
		if !strings.Contains(string(config), want) {
			t.Errorf("built config misses %s", want)
		}
	}
	if _, info, err := prepareProfile(config); err != nil || len(info.Notes) != 0 {
		t.Errorf("built config needs adjustments: %v %v", err, info.Notes)
	}
	if err := (embeddedEngine{}).Check(config); err != nil && coreComplete {
		t.Errorf("the core rejects the built config: %v", err)
	}
}

func TestExtractParamsRejects(t *testing.T) {
	cases := map[string]func(map[string]any){
		"no reality": func(p map[string]any) {
			p["outbounds"].([]any)[0].(map[string]any)["tls"].(map[string]any)["reality"].(map[string]any)["enabled"] = false
		},
		"bad host": func(p map[string]any) { p["outbounds"].([]any)[0].(map[string]any)["server"] = "evil host;rm" },
		"bad port": func(p map[string]any) { p["outbounds"].([]any)[0].(map[string]any)["server_port"] = 70000 },
		"two vless": func(p map[string]any) {
			obs := p["outbounds"].([]any)
			p["outbounds"] = append(obs, obs[0])
		},
		"other flow": func(p map[string]any) { p["outbounds"].([]any)[0].(map[string]any)["flow"] = "" },
	}
	for name, mutate := range cases {
		profile := serverProfile()
		mutate(profile)
		if _, err := extractParams(mustJSON(t, profile)); err == nil {
			t.Errorf("%s accepted", name)
		}
	}
	example, _ := os.ReadFile("kz-config.example.json")
	if _, err := extractParams(example); err == nil {
		t.Error("example with placeholders accepted")
	}
	// A hostname server and a custom MTU are fine.
	profile := serverProfile()
	profile["outbounds"].([]any)[0].(map[string]any)["server"] = "kz.example.org"
	profile["inbounds"].([]any)[0].(map[string]any)["mtu"] = 1280
	params, err := extractParams(mustJSON(t, profile))
	if err != nil || params.MTU != 1280 || params.Server != "kz.example.org" {
		t.Errorf("hostname profile: %+v %v", params, err)
	}
	if strings.Contains(string(buildConfig(params)), "ip_cidr") {
		t.Error("direct rule for a hostname server")
	}
}

type serviceFixture struct {
	svc  *kzService
	core *fakeEngine
	dns  *fakeNetworksetup
	dir  string
}

func newServiceFixture(t *testing.T) serviceFixture {
	t.Helper()
	skipIfSingBoxRuns(t)
	dir := t.TempDir()
	oldState := stateDir
	stateDir = filepath.Join(dir, "state")
	t.Cleanup(func() { stateDir = oldState })
	profilePath := filepath.Join(dir, "config.json")
	if err := os.WriteFile(profilePath, mustJSON(t, serverProfile()), 0o600); err != nil {
		t.Fatal(err)
	}
	core := &fakeEngine{keepRunning: true}
	fake := newFake()
	svc := &kzService{
		core: core, ownerUID: os.Getuid(), profilePath: profilePath,
		dns:   systemDNS{run: fake, backupPath: filepath.Join(stateDir, "dns-backup.json")},
		tunUp: core.up, logPath: filepath.Join(dir, "service.log"), out: &strings.Builder{}, state: "disconnected",
	}
	return serviceFixture{svc: svc, core: core, dns: fake, dir: dir}
}

func TestServiceConnectSwitchesDNSAndBack(t *testing.T) {
	f := newServiceFixture(t)
	response := f.svc.handle(serviceRequest{Cmd: "connect"})
	if !response.OK || response.Status.State != "connected" {
		t.Fatalf("connect: %+v", response)
	}
	st := response.Status
	if st.Endpoint != "212.19.134.251:443" || st.Since == 0 || !st.Profile || st.Version != appVersion {
		t.Errorf("status %+v", st)
	}
	if strings.Join(st.DNS, ",") != "USB 10/100 LAN,Wi-Fi" || f.dns.dns["Wi-Fi"][0] != "172.19.0.2" {
		t.Errorf("DNS not switched: %v %v", st.DNS, f.dns.dns)
	}
	if tun, _ := tunOf(t, f.core.started); tun["auto_route"] != true || !strings.Contains(string(f.core.started), testUUID) {
		t.Error("the core did not get the built config")
	}
	if again := f.svc.handle(serviceRequest{Cmd: "connect"}); !again.OK {
		t.Errorf("second connect: %+v", again)
	}

	response = f.svc.handle(serviceRequest{Cmd: "disconnect"})
	if !response.OK || response.Status.State != "disconnected" || !f.core.session.stopped {
		t.Fatalf("disconnect: %+v", response)
	}
	if strings.Join(f.dns.dns["USB 10/100 LAN"], " ") != "1.1.1.1 8.8.8.8" || len(f.dns.dns["Wi-Fi"]) != 0 {
		t.Errorf("DNS not restored: %v", f.dns.dns)
	}
	lock, err := acquireLock(filepath.Join(stateDir, "lock"))
	if err != nil {
		t.Fatal("lock kept after disconnect")
	}
	lock.release()
}

func TestServiceRefusesUnsafeProfiles(t *testing.T) {
	f := newServiceFixture(t)
	if err := os.Chmod(f.svc.profilePath, 0o666); err != nil {
		t.Fatal(err)
	}
	if r := f.svc.handle(serviceRequest{Cmd: "connect"}); r.OK || !strings.Contains(r.Error, "writable") {
		t.Errorf("world-writable profile: %+v", r)
	}
	link := filepath.Join(f.dir, "link.json")
	if err := os.Chmod(f.svc.profilePath, 0o600); err != nil {
		t.Fatal(err)
	}
	if err := os.Symlink(f.svc.profilePath, link); err != nil {
		t.Fatal(err)
	}
	f.svc.profilePath = link
	if r := f.svc.handle(serviceRequest{Cmd: "connect"}); r.OK {
		t.Errorf("symlinked profile accepted: %+v", r)
	}
	f.svc.profilePath = filepath.Join(f.dir, "missing.json")
	r := f.svc.handle(serviceRequest{Cmd: "connect"})
	if r.OK || r.Status.Profile || !strings.Contains(r.Status.Message, "no profile") {
		t.Errorf("missing profile: %+v", r)
	}
	if f.core.started != nil {
		t.Error("the core started on a refused profile")
	}
}

func TestServiceCoreCrashDisconnects(t *testing.T) {
	f := newServiceFixture(t)
	f.core.keepRunning = false // done fires right away
	if r := f.svc.handle(serviceRequest{Cmd: "connect"}); !r.OK {
		t.Fatalf("connect: %+v", r)
	}
	deadline := time.Now().Add(2 * time.Second)
	for f.svc.status().State != "disconnected" && time.Now().Before(deadline) {
		time.Sleep(10 * time.Millisecond)
	}
	st := f.svc.status()
	if st.State != "disconnected" || !strings.Contains(st.Message, "core stopped") {
		t.Errorf("after crash: %+v", st)
	}
	if len(f.dns.dns["Wi-Fi"]) != 0 {
		t.Error("DNS not restored after a crash")
	}
}

func shortSocket(t *testing.T) string {
	t.Helper()
	dir, err := os.MkdirTemp("", "kzs")
	if err != nil {
		t.Fatal(err)
	}
	t.Cleanup(func() { os.RemoveAll(dir) })
	return filepath.Join(dir, "s")
}

func TestServiceSocketProtocol(t *testing.T) {
	f := newServiceFixture(t)
	oldSocket := socketPath
	socketPath = shortSocket(t)
	t.Cleanup(func() { socketPath = oldSocket })
	listener, err := listenSocket(socketPath, os.Getuid())
	if err != nil {
		t.Fatal(err)
	}
	go f.svc.serve(listener)
	defer listener.Close()

	info, err := os.Stat(socketPath)
	if err != nil || info.Mode().Perm() != 0o600 {
		t.Errorf("socket mode: %v %v", info, err)
	}
	if _, err := listenSocket(socketPath, os.Getuid()); err == nil {
		t.Error("second listener on a live socket")
	}
	response, err := callService("status", 5*time.Second)
	if err != nil || !response.OK || response.Status.State != "disconnected" {
		t.Fatalf("status: %+v %v", response, err)
	}
	if response, err = callService("connect", 5*time.Second); err != nil || response.Status.State != "connected" {
		t.Fatalf("connect: %+v %v", response, err)
	}
	if response, _ = callService("bogus", 5*time.Second); response.OK || response.Error != "unknown command" {
		t.Errorf("bogus: %+v", response)
	}
	if err := os.WriteFile(f.svc.logPath, []byte("line one\nline two\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if response, _ = callService("logs", 5*time.Second); !strings.Contains(response.Logs, "line two") {
		t.Errorf("logs: %q", response.Logs)
	}
	if code := cmdCtl("disconnect"); code != 0 {
		t.Errorf("ctl disconnect: %d", code)
	}
	if f.svc.status().State != "disconnected" {
		t.Error("ctl disconnect did not disconnect")
	}
}

func TestServiceRejectsOtherUsers(t *testing.T) {
	f := newServiceFixture(t)
	f.svc.ownerUID = os.Getuid() + 1000 // we are neither the owner nor root
	path := shortSocket(t)
	listener, err := net.ListenUnix("unix", &net.UnixAddr{Name: path, Net: "unix"})
	if err != nil {
		t.Fatal(err)
	}
	defer listener.Close()
	go f.svc.serve(listener)
	conn, err := net.Dial("unix", path)
	if err != nil {
		t.Fatal(err)
	}
	defer conn.Close()
	_, _ = conn.Write([]byte(`{"cmd":"connect"}` + "\n"))
	var response serviceResponse
	if err := json.NewDecoder(conn).Decode(&response); err != nil {
		t.Fatal(err)
	}
	if response.OK || response.Error != "not allowed" || f.core.started != nil {
		t.Errorf("other user got in: %+v", response)
	}
}

func TestTailFile(t *testing.T) {
	path := filepath.Join(t.TempDir(), "log")
	if err := os.WriteFile(path, []byte("first partial line\nsecond\nthird\n"), 0o600); err != nil {
		t.Fatal(err)
	}
	if got := tailFile(path, 13); got != "third\n" {
		t.Errorf("tail %q", got)
	}
	if got := tailFile(path, 1<<20); !strings.HasPrefix(got, "first") {
		t.Errorf("whole file %q", got)
	}
	if tailFile(filepath.Join(t.TempDir(), "none"), 10) != "" {
		t.Error("missing file")
	}
}

func TestInstallerWritesPlistAndBootstraps(t *testing.T) {
	dir := t.TempDir()
	src := filepath.Join(dir, "macos-kz-src")
	if err := os.WriteFile(src, []byte("#!/bin/sh\n"), 0o700); err != nil {
		t.Fatal(err)
	}
	oldLog := serviceLogPath
	serviceLogPath = filepath.Join(dir, "Logs", "KZVPN", "service.log")
	t.Cleanup(func() { serviceLogPath = oldLog })
	runner := &recordingRunner{}
	in := serviceInstaller{run: runner, plistPath: filepath.Join(dir, "local.kzvpn.service.plist"), binary: filepath.Join(dir, "Application Support", "KZVPN", "macos-kz")}
	if err := in.install(src, 501); err != nil {
		t.Fatal(err)
	}
	info, err := os.Stat(in.binary)
	if err != nil || info.Mode().Perm() != 0o755 {
		t.Errorf("binary: %v %v", info, err)
	}
	plist, _ := os.ReadFile(in.plistPath)
	for _, want := range []string{"<string>" + serviceLabel + "</string>", "<string>" + in.binary + "</string>", "<string>-service</string>", "<string>501</string>", "<key>KeepAlive</key>"} {
		if !strings.Contains(string(plist), want) {
			t.Errorf("plist misses %s", want)
		}
	}
	if lint, err := exec.LookPath("plutil"); err == nil {
		if out, err := exec.Command(lint, "-lint", in.plistPath).CombinedOutput(); err != nil {
			t.Errorf("plutil: %s", out)
		}
	}
	calls := strings.Join(runner.calls, "\n")
	if !strings.Contains(calls, "bootout system/"+serviceLabel) || !strings.Contains(calls, "bootstrap system "+in.plistPath) {
		t.Errorf("launchctl calls:\n%s", calls)
	}
	if err := in.uninstall(); err != nil {
		t.Fatal(err)
	}
	for _, path := range []string{in.plistPath, in.binary} {
		if _, err := os.Stat(path); !os.IsNotExist(err) {
			t.Errorf("%s left after uninstall", path)
		}
	}
}

type recordingRunner struct{ calls []string }

func (r *recordingRunner) Run(name string, args ...string) ([]byte, error) {
	r.calls = append(r.calls, strings.Join(append([]string{filepath.Base(name)}, args...), " "))
	return nil, nil
}

func TestReadActivation(t *testing.T) {
	key, link, err := readActivation(strings.NewReader(" KZVK-ABCD-2345-WXYZ \nhttps://vk.ru/call/join/AbC_def-123456\n"))
	if err != nil || key != "KZVK-ABCD-2345-WXYZ" || link != "https://vk.ru/call/join/AbC_def-123456" {
		t.Errorf("got %q %q %v", key, link, err)
	}
	if _, _, err := readActivation(strings.NewReader("only one line\n")); err == nil {
		t.Error("one line accepted")
	}
}
