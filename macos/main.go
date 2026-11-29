package main

import (
	"context"
	"encoding/json"
	"flag"
	"fmt"
	"net/http"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"runtime"
	"strings"
	"sync"
	"syscall"
	"time"
)

type kzConfig struct {
	Log       map[string]any   `json:"log"`
	DNS       map[string]any   `json:"dns"`
	Inbounds  []map[string]any `json:"inbounds"`
	Outbounds []map[string]any `json:"outbounds"`
	Route     map[string]any   `json:"route"`
}

type daemonStatus struct {
	State   string `json:"state"`
	Mode    string `json:"mode"`
	RxBytes int64  `json:"rx_bytes"`
	TxBytes int64  `json:"tx_bytes"`
	RxBps   int64  `json:"rx_bps"`
	TxBps   int64  `json:"tx_bps"`
	Code    string `json:"code,omitempty"`
}

var (
	statusMu     sync.Mutex
	sharedStatus = daemonStatus{State: "idle", Mode: "KZ"}
	activeStopFn func()
)

func setStatus(state, mode, code string) {
	statusMu.Lock()
	sharedStatus.State = state
	if mode != "" {
		sharedStatus.Mode = mode
	}
	sharedStatus.Code = code
	statusMu.Unlock()
}

func main() {
	mode := flag.String("mode", "kz", "tunnel mode: kz or vk")
	configPath := flag.String("config", "", "path to KZ sing-box JSON config or VK profile JSON")
	singBoxPath := flag.String("sing-box", "", "path to the sing-box executable")
	vkTransportPath := flag.String("vk-transport", "", "path to kz-vk-full-transport executable for VK mode")
	statusAddr := flag.String("status-addr", "", "optional local HTTP status address (e.g. 127.0.0.1:18443)")
	checkOnly := flag.Bool("check", false, "validate and sanitize config and exit")
	flag.Parse()

	if runtime.GOOS != "darwin" {
		fmt.Fprintln(os.Stderr, "warning: this wrapper is intended for macOS; current OS:", runtime.GOOS)
	}

	normalizedMode := strings.ToUpper(strings.TrimSpace(*mode))
	if normalizedMode != "VK" {
		normalizedMode = "KZ"
	}

	if *statusAddr != "" {
		go serveStatus(*statusAddr)
	}

	if normalizedMode == "VK" {
		runVKMode(*configPath, *vkTransportPath, *checkOnly)
		return
	}

	runKZMode(*configPath, *singBoxPath, *checkOnly, *statusAddr != "")
}

func runKZMode(explicitConfig, explicitSingBox string, checkOnly, withTraffic bool) {
	path, err := resolveConfig(explicitConfig, "kz")
	if err != nil {
		setStatus("error", "KZ", "config_not_found")
		fail(err)
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		setStatus("error", "KZ", "config_read_failed")
		fail(err)
	}
	var clashAddr string
	if withTraffic && !checkOnly {
		clashAddr, _ = allocateLoopbackAddr()
	}
	sanitized, trafficURL, err := sanitizeKZConfig(raw, clashAddr)
	if err != nil {
		setStatus("error", "KZ", "invalid_config")
		fail(err)
	}

	var cfg kzConfig
	if err := json.Unmarshal(sanitized, &cfg); err != nil {
		setStatus("error", "KZ", "invalid_config")
		fail(err)
	}

	fmt.Printf("config: %s\n", path)
	fmt.Printf("outbounds: %d, inbounds: %d\n", len(cfg.Outbounds), len(cfg.Inbounds))
	if ep := primaryEndpoint(cfg); ep != "" {
		fmt.Printf("kz endpoint: %s\n", ep)
	}

	tmpFile, err := os.CreateTemp("", "kzvpn-kz-*.json")
	if err != nil {
		fail(err)
	}
	tmpPath := tmpFile.Name()
	if _, err := tmpFile.Write(sanitized); err != nil {
		tmpFile.Close()
		os.Remove(tmpPath)
		fail(err)
	}
	tmpFile.Close()
	defer os.Remove(tmpPath)

	bin := resolveExecutable(explicitSingBox, "sing-box", []string{
		"/opt/homebrew/bin/sing-box",
		"/usr/local/bin/sing-box",
	})
	if bin != "" {
		checkCmd := exec.Command(bin, "check", "-c", tmpPath)
		if out, err := checkCmd.CombinedOutput(); err != nil {
			setStatus("error", "KZ", "sing_box_check_failed")
			fail(fmt.Errorf("sing-box check failed: %s", strings.TrimSpace(string(out))))
		}
	}

	if checkOnly {
		fmt.Println("config OK")
		return
	}

	if bin == "" {
		setStatus("error", "KZ", "sing_box_missing")
		fmt.Fprintln(os.Stderr, "sing-box executable not found")
		fmt.Fprintln(os.Stderr, "place sing-box in PATH or pass -sing-box /path/to/sing-box")
		os.Exit(2)
	}
	if os.Geteuid() != 0 {
		fmt.Fprintln(os.Stderr, "warning: sing-box TUN mode usually needs root; run with sudo if connect fails")
	}

	setStatus("connecting", "KZ", "")
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()

	cmd := exec.CommandContext(ctx, bin, "run", "-c", tmpPath)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	if err := cmd.Start(); err != nil {
		setStatus("error", "KZ", "sing_box_start_failed")
		fail(err)
	}
	stopChild := func() {
		cancel()
		if cmd.Process != nil {
			_ = cmd.Process.Signal(os.Interrupt)
		}
	}
	statusMu.Lock()
	activeStopFn = stopChild
	statusMu.Unlock()
	defer func() {
		statusMu.Lock()
		activeStopFn = nil
		statusMu.Unlock()
	}()
	setStatus("connected", "KZ", "")
	fmt.Println("started KZ connection; press Ctrl+C to stop")

	if trafficURL != "" {
		go pollTraffic(ctx, trafficURL)
	}

	signals := make(chan os.Signal, 1)
	signal.Notify(signals, os.Interrupt, syscall.SIGTERM)
	defer signal.Stop(signals)
	go func() {
		select {
		case <-signals:
			stopChild()
		case <-ctx.Done():
		}
	}()
	if err := cmd.Wait(); err != nil && ctx.Err() == nil {
		setStatus("error", "KZ", "sing_box_exited")
		fail(err)
	}
	setStatus("idle", "KZ", "")
}

func runVKMode(explicitConfig, explicitTransport string, checkOnly bool) {
	path, err := resolveConfig(explicitConfig, "vk")
	if err != nil {
		setStatus("error", "VK", "vk_config_not_found")
		fail(err)
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		setStatus("error", "VK", "vk_config_read_failed")
		fail(err)
	}
	transportCfg, err := buildVKTransportConfig(raw, 4)
	if err != nil {
		setStatus("error", "VK", "vk_invalid_config")
		fail(err)
	}

	tmpFile, err := os.CreateTemp("", "kzvpn-vk-*.json")
	if err != nil {
		setStatus("error", "VK", "vk_temp_failed")
		fail(err)
	}
	tmpPath, absErr := filepath.Abs(tmpFile.Name())
	if absErr != nil {
		tmpPath = tmpFile.Name()
	}
	if _, err := tmpFile.Write(transportCfg); err != nil {
		tmpFile.Close()
		os.Remove(tmpPath)
		fail(err)
	}
	tmpFile.Close()
	defer os.Remove(tmpPath)

	bin := resolveExecutable(explicitTransport, "kz-vk-full-transport", []string{
		"/opt/homebrew/bin/kz-vk-full-transport",
		"/usr/local/bin/kz-vk-full-transport",
		filepath.Join(".", "bin", "kz-vk-full-transport"),
	})
	if bin != "" {
		checkCmd := exec.Command(bin, "check", "-config", tmpPath)
		if out, err := checkCmd.CombinedOutput(); err != nil {
			setStatus("error", "VK", "vk_check_failed")
			fail(fmt.Errorf("kz-vk-full-transport check failed: %s", strings.TrimSpace(string(out))))
		}
	}
	if checkOnly {
		fmt.Println("VK config OK")
		return
	}
	if bin == "" {
		setStatus("error", "VK", "vk_transport_missing")
		fmt.Fprintln(os.Stderr, "kz-vk-full-transport executable not found")
		os.Exit(2)
	}

	setStatus("connecting", "VK", "")
	ctx, cancel := context.WithCancel(context.Background())
	defer cancel()

	cmd := exec.CommandContext(ctx, bin, "run", "-config", tmpPath)
	stdout, err := cmd.StdoutPipe()
	if err != nil {
		setStatus("error", "VK", "vk_pipe_failed")
		fail(err)
	}
	cmd.Stderr = os.Stderr
	if err := cmd.Start(); err != nil {
		setStatus("error", "VK", "vk_start_failed")
		fail(err)
	}
	stopChild := func() {
		cancel()
		if cmd.Process != nil {
			_ = cmd.Process.Signal(os.Interrupt)
		}
	}
	statusMu.Lock()
	activeStopFn = stopChild
	statusMu.Unlock()
	defer func() {
		statusMu.Lock()
		activeStopFn = nil
		statusMu.Unlock()
	}()
	fmt.Println("started VK connection; press Ctrl+C to stop")

	go watchVKTransportEvents(ctx, stdout)

	signals := make(chan os.Signal, 1)
	signal.Notify(signals, os.Interrupt, syscall.SIGTERM)
	defer signal.Stop(signals)
	go func() {
		select {
		case <-signals:
			stopChild()
		case <-ctx.Done():
		}
	}()
	if err := cmd.Wait(); err != nil && ctx.Err() == nil {
		setStatus("error", "VK", "vk_exited")
		fail(err)
	}
	setStatus("idle", "VK", "")
}

func watchVKTransportEvents(ctx context.Context, r interface{ Read([]byte) (int, error) }) {
	type transportEvent struct {
		State       string `json:"state"`
		Code        string `json:"code"`
		ActiveConns int32  `json:"active_conns"`
		TxBytes     uint64 `json:"tx_bytes"`
		RxBytes     uint64 `json:"rx_bytes"`
	}
	dec := json.NewDecoder(r)
	var prevTx, prevRx uint64
	prevAt := time.Now()
	for ctx.Err() == nil {
		var ev transportEvent
		if err := dec.Decode(&ev); err != nil {
			return
		}
		now := time.Now()
		dt := now.Sub(prevAt).Seconds()
		var txBps, rxBps int64
		if dt >= 0.2 {
			if ev.TxBytes >= prevTx {
				txBps = int64(float64(ev.TxBytes-prevTx) / dt)
			}
			if ev.RxBytes >= prevRx {
				rxBps = int64(float64(ev.RxBytes-prevRx) / dt)
			}
			prevTx, prevRx = ev.TxBytes, ev.RxBytes
			prevAt = now
		}
		statusMu.Lock()
		switch ev.State {
		case "ready", "connected", "running":
			sharedStatus.State = "connected"
			sharedStatus.Code = ""
		case "error":
			sharedStatus.State = "error"
			sharedStatus.Code = ev.Code
		case "connecting", "reconnecting":
			sharedStatus.State = "connecting"
		}
		sharedStatus.TxBytes = int64(ev.TxBytes)
		sharedStatus.RxBytes = int64(ev.RxBytes)
		sharedStatus.TxBps = txBps
		sharedStatus.RxBps = rxBps
		statusMu.Unlock()
	}
}

func pollTraffic(ctx context.Context, url string) {
	transport := &http.Transport{MaxIdleConns: 2, IdleConnTimeout: 30 * time.Second}
	defer transport.CloseIdleConnections()
	client := &http.Client{Timeout: 0, Transport: transport}

	for {
		if ctx.Err() != nil {
			return
		}
		req, err := http.NewRequestWithContext(ctx, http.MethodGet, url, nil)
		if err != nil {
			return
		}
		resp, err := client.Do(req)
		if err != nil {
			select {
			case <-ctx.Done():
				return
			case <-time.After(700 * time.Millisecond):
				continue
			}
		}
		decoder := json.NewDecoder(resp.Body)
		for {
			var sample struct {
				Up   int64 `json:"up"`
				Down int64 `json:"down"`
			}
			if err := decoder.Decode(&sample); err != nil {
				break
			}
			statusMu.Lock()
			sharedStatus.TxBps = sample.Up
			sharedStatus.RxBps = sample.Down
			sharedStatus.TxBytes += sample.Up
			sharedStatus.RxBytes += sample.Down
			statusMu.Unlock()
		}
		resp.Body.Close()
		select {
		case <-ctx.Done():
			return
		case <-time.After(300 * time.Millisecond):
		}
	}
}

func serveStatus(addr string) {
	if !strings.HasPrefix(addr, "127.0.0.1:") && !strings.HasPrefix(addr, "localhost:") && !strings.HasPrefix(addr, "[::1]:") {
		fmt.Fprintln(os.Stderr, "refusing non-loopback status listener:", addr)
		return
	}
	mux := http.NewServeMux()
	mux.HandleFunc("/status", func(w http.ResponseWriter, r *http.Request) {
		statusMu.Lock()
		snap := sharedStatus
		statusMu.Unlock()
		w.Header().Set("Content-Type", "application/json")
		_ = json.NewEncoder(w).Encode(snap)
	})
	mux.HandleFunc("/stop", func(w http.ResponseWriter, r *http.Request) {
		if r.Method != http.MethodPost {
			w.WriteHeader(http.StatusMethodNotAllowed)
			return
		}
		statusMu.Lock()
		stopFn := activeStopFn
		sharedStatus.State = "idle"
		statusMu.Unlock()
		if stopFn != nil {
			go stopFn()
		}
		w.Header().Set("Content-Type", "application/json")
		_, _ = w.Write([]byte(`{"stopping":true}`))
	})
	_ = http.ListenAndServe(addr, mux)
}

func resolveConfig(explicit string, mode string) (string, error) {
	if explicit != "" {
		return explicit, ensureFile(explicit)
	}
	var candidates []string
	if mode == "vk" {
		candidates = []string{
			"vk-profile.json",
			filepath.Join("config", "vk-profile.json"),
		}
		if home, err := os.UserHomeDir(); err == nil {
			candidates = append(candidates,
				filepath.Join(home, "Library", "Application Support", "KZVPN", "vk-profile.json"),
				filepath.Join(home, ".config", "kzvpn", "vk-profile.json"),
			)
		}
	} else {
		candidates = []string{
			"kz-config.json",
			filepath.Join("config", "kz-config.json"),
		}
		if home, err := os.UserHomeDir(); err == nil {
			candidates = append(candidates,
				filepath.Join(home, "Library", "Application Support", "KZVPN", "config.json"),
				filepath.Join(home, ".config", "kzvpn", "config.json"),
			)
		}
	}
	for _, candidate := range candidates {
		if err := ensureFile(candidate); err == nil {
			return candidate, nil
		}
	}
	return "", fmt.Errorf("%s config not found", strings.ToUpper(mode))
}

func ensureFile(path string) error {
	info, err := os.Stat(path)
	if err != nil {
		return err
	}
	if info.IsDir() {
		return fmt.Errorf("%s is a directory", path)
	}
	return nil
}

func primaryEndpoint(cfg kzConfig) string {
	for _, ob := range cfg.Outbounds {
		if server, ok := ob["server"].(string); ok {
			port := ""
			if value, ok := ob["server_port"].(float64); ok {
				port = fmt.Sprintf(":%.0f", value)
			}
			tag, _ := ob["tag"].(string)
			if tag != "" {
				return tag + " -> " + server + port
			}
			return server + port
		}
	}
	return ""
}

func resolveExecutable(explicit, name string, extra []string) string {
	if explicit != "" {
		if isExecutable(explicit) {
			return explicit
		}
		return ""
	}
	if exePath, err := os.Executable(); err == nil {
		exeDir := filepath.Dir(exePath)
		for _, adjacent := range []string{
			filepath.Join(exeDir, name),
			filepath.Join(exeDir, "bin", name),
		} {
			if isExecutable(adjacent) {
				return adjacent
			}
		}
	}
	if path, err := exec.LookPath(name); err == nil {
		return path
	}
	home, _ := os.UserHomeDir()
	candidates := append([]string{}, extra...)
	if home != "" {
		candidates = append(candidates, filepath.Join(home, "bin", name))
	}
	for _, candidate := range candidates {
		if isExecutable(candidate) {
			return candidate
		}
	}
	return ""
}

func isExecutable(path string) bool {
	info, err := os.Stat(path)
	if err != nil || info.IsDir() {
		return false
	}
	return info.Mode().Perm()&0111 != 0
}

func fail(err error) {
	if err == nil {
		return
	}
	fmt.Fprintln(os.Stderr, "error:", err)
	os.Exit(1)
}
