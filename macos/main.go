package main

import (
	"bufio"
	"bytes"
	"context"
	"errors"
	"flag"
	"fmt"
	"io"
	"net"
	"net/netip"
	"os"
	"os/exec"
	"os/signal"
	"path/filepath"
	"runtime"
	"strings"
	"syscall"
)

const appVersion = "2026.11.28.3"

func main() {
	os.Exit(run(os.Args[1:]))
}

func run(args []string) int {
	fs := flag.NewFlagSet("macos-kz", flag.ContinueOnError)
	configPath := fs.String("config", "", "path to the KZ sing-box profile")
	checkOnly := fs.Bool("check", false, "validate the profile with the built-in core, then exit (no root, no network changes)")
	activateKey := fs.String("activate", "", "one-time key KZVK-XXXX-XXXX-XXXX: register this Mac and save its profile (run without sudo)")
	vkLink := fs.String("vk-link", "", "VK call link, required with -activate")
	noDNS := fs.Bool("no-system-dns", false, "leave the system DNS alone (DNS then bypasses the tunnel)")
	restoreDNS := fs.Bool("restore-dns", false, "restore the system DNS saved by an interrupted session, then exit")
	showVersion := fs.Bool("version", false, "print the version and exit")
	activateStdin := fs.Bool("activate-stdin", false, "like -activate, reading the key and the VK link as two lines from stdin (used by the app)")
	serviceMode := fs.Bool("service", false, "run as the launchd service (root); used by -install-service")
	ownerUID := fs.Int("owner-uid", 0, "with -service/-install-service: the user allowed to control the service (default: the sudo user)")
	installService := fs.Bool("install-service", false, "install the background service for the menu bar app (root)")
	uninstallService := fs.Bool("uninstall-service", false, "remove the background service (root)")
	ctl := fs.String("ctl", "", "send a command to the service: status, connect, disconnect, logs")
	if err := fs.Parse(args); err != nil {
		return 2
	}
	if fs.NArg() > 0 {
		fmt.Fprintln(os.Stderr, "unexpected arguments:", strings.Join(fs.Args(), " "))
		return 2
	}
	if !coreComplete && !*showVersion {
		return errorf("this binary was built without the VPN core features; build it with: make universal (go build -tags with_gvisor,with_utls)")
	}
	switch {
	case *showVersion:
		fmt.Printf("macos-kz %s, %s\n", appVersion, embeddedEngine{}.Name())
		return 0
	case *restoreDNS:
		return cmdRestoreDNS()
	case *serviceMode:
		return cmdService(*ownerUID)
	case *installService:
		return cmdInstallService(*ownerUID)
	case *uninstallService:
		return cmdUninstallService()
	case *ctl != "":
		return cmdCtl(*ctl)
	case *activateStdin:
		key, link, err := readActivation(os.Stdin)
		if err != nil {
			return errorf("%v", err)
		}
		return cmdActivate(key, link)
	case *activateKey != "" || *vkLink != "":
		return cmdActivate(*activateKey, *vkLink)
	}
	return cmdConnect(embeddedEngine{}, *configPath, *checkOnly, *noDNS)
}

func errorf(format string, args ...any) int {
	fmt.Fprintf(os.Stderr, "error: "+format+"\n", args...)
	return 1
}

func cmdActivate(key, link string) int {
	if os.Geteuid() == 0 {
		return errorf("run -activate without sudo: the profile and device key belong to your user")
	}
	key, ok := normalizeKey(key)
	if !ok {
		return errorf("the key must look like KZVK-XXXX-XXXX-XXXX")
	}
	link, ok = normalizeCallURL(link)
	if !ok {
		return errorf("pass the VK call link with -vk-link (https://vk.ru/call/join/...)")
	}
	dir, err := userSupportDir()
	if err != nil {
		return errorf("%v", err)
	}
	devicePublic, err := loadDeviceKey(dir)
	if err != nil {
		return errorf("device key: %v", err)
	}
	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	fmt.Println("activating the key; the server restarts its services, this can take up to two minutes...")
	result, err := newEnrollClient().activate(ctx, key, link, devicePublic, deviceName())
	if err != nil {
		return errorf("%v", err)
	}
	if err := validateKZProfile(result.KZ); err != nil {
		return errorf("%v", err)
	}
	if err := validateVKProfile(result.VK); err != nil {
		return errorf("%v", err)
	}
	path, err := saveProfiles(dir, result)
	if err != nil {
		return errorf("save profiles: %v", err)
	}
	if result.Recovered {
		fmt.Println("the server re-sent the profiles already issued to this Mac")
	}
	fmt.Println("profile saved:", path)
	fmt.Println("connect with: sudo", executableName())
	return 0
}

// readActivation reads "KEY\nLINK\n": secrets on the command line are
// visible to every local user in ps.
func readActivation(r io.Reader) (string, string, error) {
	scanner := bufio.NewScanner(io.LimitReader(r, 4096))
	var lines []string
	for scanner.Scan() && len(lines) < 2 {
		lines = append(lines, strings.TrimSpace(scanner.Text()))
	}
	if len(lines) != 2 {
		return "", "", errors.New("-activate-stdin expects the key and the VK link on two lines")
	}
	return lines[0], lines[1], nil
}

func cmdRestoreDNS() int {
	if os.Geteuid() != 0 {
		return errorf("changing the system DNS needs root: run with sudo")
	}
	if err := ensurePrivateDir(stateDir); err != nil {
		return errorf("%v", err)
	}
	lock, err := acquireLock(filepath.Join(stateDir, "lock"))
	if err != nil {
		return errorf("a KZ session is running and owns the DNS switch; disconnect it first")
	}
	defer lock.release()
	dns := systemDNS{run: execRunner{}, backupPath: dnsBackupPath()}
	restored, err := dns.restore()
	if err != nil {
		return errorf("restore DNS: %v", err)
	}
	if restored {
		fmt.Println("system DNS restored")
	} else {
		fmt.Println("nothing to restore: no DNS backup found")
	}
	return 0
}

func cmdConnect(core engine, configFlag string, checkOnly, noDNS bool) int {
	path, err := resolveConfig(configFlag)
	if err != nil {
		return errorf("%v", err)
	}
	raw, err := os.ReadFile(path)
	if err != nil {
		return errorf("%v", err)
	}
	prepared, info, err := prepareProfile(raw)
	if err != nil {
		return errorf("%s: %v", path, err)
	}
	if stat, err := os.Stat(path); err == nil && stat.Mode().Perm()&0o077 != 0 {
		fmt.Fprintf(os.Stderr, "warning: %s is readable by other users (it holds your UUID); run: chmod 600 %q\n", path, path)
	}
	fmt.Printf("config: %s\n", path)
	fmt.Printf("outbounds: %d, inbounds: %d\n", info.Outbound, info.Inbounds)
	fmt.Printf("kz endpoint: %s\n", info.Endpoint)
	for _, note := range info.Notes {
		fmt.Println("macOS:", note)
	}
	fmt.Println("core:", core.Name())

	if checkOnly {
		if err := core.Check(prepared); err != nil {
			return errorf("the core rejected the config: %v", err)
		}
		fmt.Println("config OK")
		return 0
	}
	if runtime.GOOS != "darwin" {
		return errorf("this client runs on macOS; current OS: %s", runtime.GOOS)
	}
	if os.Geteuid() != 0 {
		return errorf("the tunnel needs root to create the utun and routes: run with sudo")
	}
	return connect(core, prepared, info, noDNS)
}

func connect(core engine, prepared []byte, info profileInfo, noDNS bool) int {
	signals := make(chan os.Signal, 2)
	signal.Notify(signals, os.Interrupt, syscall.SIGTERM, syscall.SIGHUP)
	defer signal.Stop(signals)

	fmt.Println("connecting...")
	t, err := openTunnel(core, prepared, info, tunnelOptions{
		noDNS: noDNS,
		dns:   systemDNS{run: execRunner{}, backupPath: dnsBackupPath()},
		logf:  func(format string, args ...any) { fmt.Printf(format+"\n", args...) },
		warnf: func(format string, args ...any) { fmt.Fprintf(os.Stderr, "warning: "+format+"\n", args...) },
	})
	if err != nil {
		return errorf("%v", err)
	}
	fmt.Println("KZ connection is up; press Ctrl+C to stop")

	code := 0
	select {
	case err := <-t.session.Done():
		code = errorf("the core stopped: %v", err)
	case <-signals:
	}
	fmt.Println("stopping...")
	if err := t.close(signals); err != nil {
		fmt.Fprintf(os.Stderr, "warning: %v\n", err)
	}
	fmt.Println("stopped")
	return code
}

// runningSingBox finds a separately installed sing-box (Homebrew service,
// another VPN app): two auto_route tunnels fight over the default route.
func runningSingBox() []string {
	out, err := exec.Command("/usr/bin/pgrep", "-x", "sing-box").Output()
	if err != nil {
		return nil // exit status 1: no match
	}
	return strings.Fields(string(bytes.TrimSpace(out)))
}

func interfaceHas(addr netip.Addr) bool {
	interfaces, err := net.Interfaces()
	if err != nil {
		return false
	}
	for _, iface := range interfaces {
		if iface.Flags&net.FlagUp == 0 {
			continue
		}
		addrs, err := iface.Addrs()
		if err != nil {
			continue
		}
		for _, item := range addrs {
			if ipNet, ok := item.(*net.IPNet); ok {
				if ip, ok := netip.AddrFromSlice(ipNet.IP); ok && ip.Unmap() == addr {
					return true
				}
			}
		}
	}
	return false
}

func executableName() string {
	if self, err := os.Executable(); err == nil {
		return self
	}
	return "macos-kz"
}
