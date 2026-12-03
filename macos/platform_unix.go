//go:build unix

package main

import (
	"os"
	"syscall"

	"golang.org/x/sys/unix"
)

type fileLock struct{ file *os.File }

// acquireLock takes an exclusive, non-blocking flock. The kernel drops it when
// the process dies, so a killed client never leaves a stale lock behind.
func acquireLock(path string) (*fileLock, error) {
	file, err := os.OpenFile(path, os.O_CREATE|os.O_RDWR, 0o600)
	if err != nil {
		return nil, err
	}
	if err := syscall.Flock(int(file.Fd()), syscall.LOCK_EX|syscall.LOCK_NB); err != nil {
		file.Close()
		return nil, err
	}
	return &fileLock{file: file}, nil
}

func (l *fileLock) release() {
	_ = syscall.Flock(int(l.file.Fd()), syscall.LOCK_UN)
	_ = l.file.Close()
}

func fileOwner(info os.FileInfo) (int, bool) {
	stat, ok := info.Sys().(*syscall.Stat_t)
	if !ok {
		return -1, false
	}
	return int(stat.Uid), true
}

// redirectOutput points stdout and stderr (and with them the core's log) at f.
func redirectOutput(f *os.File) {
	_ = unix.Dup2(int(f.Fd()), 1)
	_ = unix.Dup2(int(f.Fd()), 2)
}

func setUmask(mask int) int { return unix.Umask(mask) }
