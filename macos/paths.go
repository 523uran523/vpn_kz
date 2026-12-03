package main

import (
	"errors"
	"fmt"
	"os"
	"os/user"
	"path/filepath"
)

// stateDir holds what only the root wrapper touches: the lock, the DNS backup
// and the runtime config. It survives reboots on purpose — a DNS override
// stored by networksetup survives them too.
var stateDir = "/Library/Application Support/KZVPN"

// userHome is the home of the person who ran the wrapper, also under sudo.
// Profiles live in the user's Library, not root's.
func userHome() (string, error) {
	if os.Geteuid() == 0 {
		if name := os.Getenv("SUDO_USER"); name != "" && name != "root" {
			if account, err := user.Lookup(name); err == nil && account.HomeDir != "" {
				return account.HomeDir, nil
			}
		}
	}
	return os.UserHomeDir()
}

func userSupportDir() (string, error) {
	home, err := userHome()
	if err != nil {
		return "", err
	}
	return filepath.Join(home, "Library", "Application Support", "KZVPN"), nil
}

func ensurePrivateDir(dir string) error {
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return err
	}
	info, err := os.Stat(dir)
	if err != nil {
		return err
	}
	if !info.IsDir() {
		return fmt.Errorf("%s is not a directory", dir)
	}
	if info.Mode().Perm()&0o077 != 0 {
		return os.Chmod(dir, 0o700)
	}
	return nil
}

// writePrivateFile writes atomically with mode 0600 in a 0700 directory.
func writePrivateFile(path string, data []byte) error {
	if err := ensurePrivateDir(filepath.Dir(path)); err != nil {
		return err
	}
	return writeFileAtomic(path, data, 0o600)
}

// writeFileAtomic writes a temporary file next to path and renames it over.
func writeFileAtomic(path string, data []byte, perm os.FileMode) error {
	dir := filepath.Dir(path)
	tmp, err := os.CreateTemp(dir, "."+filepath.Base(path)+".*")
	if err != nil {
		return err
	}
	name := tmp.Name()
	fail := func(err error) error {
		tmp.Close()
		_ = os.Remove(name)
		return err
	}
	if err := tmp.Chmod(perm); err != nil {
		return fail(err)
	}
	if _, err := tmp.Write(data); err != nil {
		return fail(err)
	}
	if err := tmp.Sync(); err != nil {
		return fail(err)
	}
	if err := tmp.Close(); err != nil {
		_ = os.Remove(name)
		return err
	}
	if err := os.Rename(name, path); err != nil {
		_ = os.Remove(name)
		return err
	}
	return nil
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

func resolveConfig(explicit string) (string, error) {
	if explicit != "" {
		return explicit, ensureFile(explicit)
	}
	candidates := []string{
		"kz-config.json",
		filepath.Join("config", "kz-config.json"),
	}
	if dir, err := userSupportDir(); err == nil {
		candidates = append(candidates, filepath.Join(dir, "config.json"))
	}
	if home, err := userHome(); err == nil {
		candidates = append(candidates, filepath.Join(home, ".config", "kzvpn", "config.json"))
	}
	for _, candidate := range candidates {
		if err := ensureFile(candidate); err == nil {
			return candidate, nil
		}
	}
	return "", errors.New("KZ config not found; activate a key with -activate or pass -config /path/to/kz-config.json")
}
