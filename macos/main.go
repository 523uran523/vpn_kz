package main

import (
	"encoding/json"
	"flag"
	"fmt"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"runtime"
	"syscall"
)

type kzConfig struct {
	Log      map[string]any `json:"log"`
	DNS      map[string]any `json:"dns"`
	Inbounds []map[string]any `json:"inbounds"`
	Outbounds []map[string]any `json:"outbounds"`
	Route    map[string]any `json:"route"`
}

func main() {
	configPath := flag.String("config", "", "path to KZ sing-box JSON config")
	singBoxPath := flag.String("sing-box", "", "path to the sing-box executable")
	checkOnly := flag.Bool("check", false, "validate config and exit")
	flag.Parse()

	if runtime.GOOS != "darwin" {
		fmt.Fprintln(os.Stderr, "warning: this wrapper is intended for macOS; current OS:", runtime.GOOS)
	}

	path, err := resolveConfig(*configPath)
	if err != nil {
		fail(err)
	}
	cfg, err := readConfig(path)
	if err != nil {
		fail(err)
	}
	fmt.Printf("config: %s\n", path)
	fmt.Printf("outbounds: %d, inbounds: %d\n", len(cfg.Outbounds), len(cfg.Inbounds))
	if ep := primaryEndpoint(cfg); ep != "" {
		fmt.Printf("kz endpoint: %s\n", ep)
	}

	if *checkOnly {
		fmt.Println("config OK")
		return
	}

	bin := resolveSingBox(*singBoxPath)
	if bin == "" {
		fmt.Fprintln(os.Stderr, "sing-box executable not found")
		fmt.Fprintln(os.Stderr, "place sing-box in PATH or pass -sing-box /path/to/sing-box")
		os.Exit(2)
	}
	if os.Geteuid() != 0 {
		fmt.Fprintln(os.Stderr, "warning: sing-box TUN mode usually needs root; run with sudo if connect fails")
	}

	cmd := exec.Command(bin, "run", "-c", path)
	cmd.Stdout = os.Stdout
	cmd.Stderr = os.Stderr
	if err := cmd.Start(); err != nil {
		fail(err)
	}
	fmt.Println("started KZ connection; press Ctrl+C to stop")

	signals := make(chan os.Signal, 1)
	signal.Notify(signals, os.Interrupt, syscall.SIGTERM)
	go func() {
		<-signals
		if cmd.Process != nil {
			_ = cmd.Process.Signal(os.Interrupt)
		}
	}()
	if err := cmd.Wait(); err != nil {
		fail(err)
	}
}

func resolveConfig(explicit string) (string, error) {
	if explicit != "" {
		return explicit, ensureFile(explicit)
	}
	candidates := []string{
		"kz-config.json",
		filepath.Join("config", "kz-config.json"),
	}
	if home, err := os.UserHomeDir(); err == nil {
		candidates = append(candidates,
			filepath.Join(home, "Library", "Application Support", "KZVPN", "config.json"),
			filepath.Join(home, ".config", "kzvpn", "config.json"),
		)
	}
	for _, candidate := range candidates {
		if err := ensureFile(candidate); err == nil {
			return candidate, nil
		}
	}
	return "", fmt.Errorf("KZ config not found; pass -config /path/to/kz-config.json")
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

func readConfig(path string) (kzConfig, error) {
	data, err := os.ReadFile(path)
	if err != nil {
		return kzConfig{}, err
	}
	var cfg kzConfig
	if err := json.Unmarshal(data, &cfg); err != nil {
		return kzConfig{}, err
	}
	if len(cfg.Outbounds) == 0 {
		return kzConfig{}, fmt.Errorf("config has no outbounds")
	}
	return cfg, nil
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

func resolveSingBox(explicit string) string {
	if explicit != "" {
		if isExecutable(explicit) {
			return explicit
		}
		return ""
	}
	if path, err := exec.LookPath("sing-box"); err == nil {
		return path
	}
	home, _ := os.UserHomeDir()
	common := []string{
		"/opt/homebrew/bin/sing-box",
		"/usr/local/bin/sing-box",
		filepath.Join(home, "bin", "sing-box"),
	}
	for _, candidate := range common {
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
