package main

import (
	"errors"
	"net/netip"
	"os"
	"path/filepath"
	"strings"
	"testing"
)

// fakeEngine stands in for the built-in core: nothing touches the network.
type fakeEngine struct {
	checkErr    error
	startErr    error
	keepRunning bool // otherwise the core "crashes" right after start
	started     []byte
	session     *fakeSession
}

type fakeSession struct {
	done    chan error
	stopped bool
}

func (f *fakeEngine) Name() string { return "fake core" }

func (f *fakeEngine) Check(config []byte) error {
	if !strings.Contains(string(config), "auto_detect_interface") {
		return errors.New("unprepared config")
	}
	return f.checkErr
}

func (f *fakeEngine) Start(config []byte) (engineSession, error) {
	if f.startErr != nil {
		return nil, f.startErr
	}
	f.started = config
	f.session = &fakeSession{done: make(chan error, 1)}
	if !f.keepRunning {
		f.session.done <- errors.New("test exit") // the core stops by itself
	}
	return f.session, nil
}

func (s *fakeSession) Stop() error { s.stopped = true; return nil }

// up reports a utun only while a started session is running.
func (f *fakeEngine) up(netip.Addr) bool  { return f.session != nil && !f.session.stopped }
func (s *fakeSession) Done() <-chan error { return s.done }

func setupConnect(t *testing.T) ([]byte, profileInfo) {
	t.Helper()
	oldState := stateDir
	stateDir = filepath.Join(t.TempDir(), "state")
	t.Cleanup(func() { stateDir = oldState })
	prepared, info, err := prepareProfile(mustJSON(t, serverProfile()))
	if err != nil {
		t.Fatal(err)
	}
	// An address no interface has, so the run never touches the system DNS.
	info.TunAddr4 = netip.MustParseAddr("192.0.2.77")
	return prepared, info
}

func skipIfSingBoxRuns(t *testing.T) {
	if len(runningSingBox()) > 0 {
		t.Skip("a separate sing-box is running on this machine")
	}
}

func TestConnectLifecycleCleansUp(t *testing.T) {
	skipIfSingBoxRuns(t)
	prepared, info := setupConnect(t)
	core := &fakeEngine{}
	if code := connect(core, prepared, info, false); code != 1 {
		t.Fatalf("exit code %d after the core stopped by itself", code)
	}
	if string(core.started) != string(prepared) {
		t.Error("the core did not get the prepared config")
	}
	if !core.session.stopped {
		t.Error("the session was not stopped")
	}
	entries, _ := os.ReadDir(stateDir)
	for _, entry := range entries {
		if entry.Name() != "lock" {
			t.Errorf("left in the state folder: %s (the config must stay in memory)", entry.Name())
		}
	}
	if info, err := os.Stat(stateDir); err != nil || info.Mode().Perm() != 0o700 {
		t.Errorf("state folder: %v %v", info, err)
	}
	lock, err := acquireLock(filepath.Join(stateDir, "lock"))
	if err != nil {
		t.Fatal("lock not released")
	}
	lock.release()
}

func TestConnectStopsWhenCheckOrStartFails(t *testing.T) {
	skipIfSingBoxRuns(t)
	prepared, info := setupConnect(t)
	core := &fakeEngine{checkErr: errors.New("rejected")}
	if code := connect(core, prepared, info, true); code != 1 || core.started != nil {
		t.Errorf("check failure: code %d, started %v", code, core.started != nil)
	}
	core = &fakeEngine{startErr: errors.New("no utun")}
	if code := connect(core, prepared, info, true); code != 1 {
		t.Errorf("start failure: code %d", code)
	}
}

func TestConnectRefusesSecondInstance(t *testing.T) {
	prepared, info := setupConnect(t)
	if err := ensurePrivateDir(stateDir); err != nil {
		t.Fatal(err)
	}
	lock, err := acquireLock(filepath.Join(stateDir, "lock"))
	if err != nil {
		t.Fatal(err)
	}
	defer lock.release()
	core := &fakeEngine{}
	if code := connect(core, prepared, info, true); code != 1 || core.started != nil {
		t.Fatalf("second instance: exit code %d", code)
	}
}

func TestCheckModeUsesCore(t *testing.T) {
	dir := t.TempDir()
	path := filepath.Join(dir, "config.json")
	if err := os.WriteFile(path, mustJSON(t, serverProfile()), 0o600); err != nil {
		t.Fatal(err)
	}
	if code := cmdConnect(&fakeEngine{}, path, true, false); code != 0 {
		t.Errorf("check passed config: %d", code)
	}
	if code := cmdConnect(&fakeEngine{checkErr: errors.New("bad")}, path, true, false); code != 1 {
		t.Errorf("check rejected config: %d", code)
	}
}

func TestPrepareDNSModeDisabledSkipsSystemDNS(t *testing.T) {
	profile := serverProfile()
	profile["inbounds"].([]any)[0].(map[string]any)["dns_mode"] = "disabled"
	_, info, err := prepareProfile(mustJSON(t, profile))
	if err != nil {
		t.Fatal(err)
	}
	if info.TunDNS4.IsValid() {
		t.Errorf("tun DNS %v with dns_mode disabled", info.TunDNS4)
	}
}
