//go:build !darwin

package main

import (
	"errors"
	"net"
)

func peerUID(*net.UnixConn) (int, error) {
	return -1, errors.New("peer credentials are only checked on macOS")
}
