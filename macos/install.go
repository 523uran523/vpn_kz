package main

import (
	"encoding/xml"
	"errors"
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"time"
)

// One-time install as a launchd daemon. The binary is copied to a root-owned
// folder: launchd must never run a file the user can replace, otherwise any
// program running as the user could get root through it.

var plistPath = "/Library/LaunchDaemons/" + serviceLabel + ".plist"

const launchctl = "/bin/launchctl"

func installedBinary() string { return filepath.Join(stateDir, "macos-kz") }

func servicePlist(binary string, ownerUID int) []byte {
	escape := func(value string) string {
		var out strings.Builder
		_ = xml.EscapeText(&out, []byte(value))
		return out.String()
	}
	return []byte(fmt.Sprintf(`<?xml version="1.0" encoding="UTF-8"?>
<!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
<plist version="1.0">
<dict>
	<key>Label</key>
	<string>%s</string>
	<key>ProgramArguments</key>
	<array>
		<string>%s</string>
		<string>-service</string>
		<string>-owner-uid</string>
		<string>%d</string>
	</array>
	<key>RunAtLoad</key>
	<true/>
	<key>KeepAlive</key>
	<true/>
	<key>ProcessType</key>
	<string>Interactive</string>
	<key>StandardOutPath</key>
	<string>%s</string>
	<key>StandardErrorPath</key>
	<string>%s</string>
</dict>
</plist>
`, serviceLabel, escape(binary), ownerUID, escape(serviceLogPath), escape(serviceLogPath)))
}

type serviceInstaller struct {
	run       commandRunner
	plistPath string
	binary    string
	wait      func() error
	pause     time.Duration
}

func (in serviceInstaller) install(src string, ownerUID int) error {
	if err := ensurePrivateDir(filepath.Dir(in.binary)); err != nil {
		return err
	}
	if err := os.MkdirAll(filepath.Dir(serviceLogPath), 0o755); err != nil {
		return err
	}
	if err := copyExecutable(src, in.binary); err != nil {
		return fmt.Errorf("copy the service binary: %w", err)
	}
	// A running older service stops here; on SIGTERM it disconnects and
	// restores the DNS.
	_, _ = in.run.Run(launchctl, "bootout", "system/"+serviceLabel)
	if err := writeFileAtomic(in.plistPath, servicePlist(in.binary, ownerUID), 0o644); err != nil {
		return fmt.Errorf("write %s: %w", in.plistPath, err)
	}
	var out []byte
	var err error
	for attempt := 0; attempt < 6; attempt++ {
		if out, err = in.run.Run(launchctl, "bootstrap", "system", in.plistPath); err == nil {
			break
		}
		time.Sleep(in.pause) // bootout may still be finishing
	}
	if err != nil {
		return fmt.Errorf("launchctl bootstrap: %v: %s", err, strings.TrimSpace(string(out)))
	}
	if in.wait != nil {
		return in.wait()
	}
	return nil
}

func (in serviceInstaller) uninstall() error {
	_, _ = in.run.Run(launchctl, "bootout", "system/"+serviceLabel) // not loaded is fine
	var errs []error
	for _, path := range []string{in.plistPath, in.binary} {
		if err := os.Remove(path); err != nil && !errors.Is(err, os.ErrNotExist) {
			errs = append(errs, err)
		}
	}
	return errors.Join(errs...)
}

func copyExecutable(src, dst string) error {
	if same, err := filepath.EvalSymlinks(dst); err == nil && same == src {
		return nil // reinstalling from the installed copy
	}
	data, err := os.ReadFile(src)
	if err != nil {
		return err
	}
	return writeFileAtomic(dst, data, 0o755)
}

func waitForService() error {
	deadline := time.Now().Add(15 * time.Second)
	var last error
	for time.Now().Before(deadline) {
		response, err := callService("status", 3*time.Second)
		if err == nil && response.Status != nil && response.Status.Version == appVersion {
			return nil
		}
		last = err
		time.Sleep(300 * time.Millisecond)
	}
	if last == nil {
		last = errors.New("an older service still answers")
	}
	return fmt.Errorf("the service did not start: %v (see %s)", last, serviceLogPath)
}

func newInstaller() serviceInstaller {
	return serviceInstaller{run: execRunner{}, plistPath: plistPath, binary: installedBinary(), wait: waitForService, pause: 500 * time.Millisecond}
}

func cmdInstallService(ownerUID int) int {
	if os.Geteuid() != 0 {
		return errorf("installing the service needs root: run with sudo (the app asks for the password itself)")
	}
	if ownerUID <= 0 {
		ownerUID, _ = strconv.Atoi(os.Getenv("SUDO_UID"))
	}
	if _, err := ownerHome(ownerUID); err != nil {
		return errorf("pass -owner-uid of the user who will use the app: %v", err)
	}
	src, err := os.Executable()
	if err == nil {
		src, err = filepath.EvalSymlinks(src)
	}
	if err != nil {
		return errorf("%v", err)
	}
	if err := newInstaller().install(src, ownerUID); err != nil {
		return errorf("%v", err)
	}
	fmt.Printf("service %s %s installed for uid %d\n", serviceLabel, appVersion, ownerUID)
	return 0
}

func cmdUninstallService() int {
	if os.Geteuid() != 0 {
		return errorf("removing the service needs root: run with sudo")
	}
	if err := newInstaller().uninstall(); err != nil {
		return errorf("%v", err)
	}
	fmt.Println("service removed")
	return 0
}
