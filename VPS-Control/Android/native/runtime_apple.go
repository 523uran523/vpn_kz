//go:build darwin

// SPDX-License-Identifier: GPL-3.0-or-later
package main

import (
	"io"
	"log"
)

// TODO(darwin-on-mac): портировать runtime.go на iOS:
//   - VK: userspace WireGuard (golang.zx2c4.com/wireguard) поверх пакетного
//     потока NEPacketTunnelProvider вместо fd;
//   - VK: turn-proxy (pkg/proxy, pkg/turnbind) без Android-зависимостей;
//   - статус и остановка как в android-версии (publicStatus JSON).
// Заглушки ниже позволяют собрать c-archive и слинковать приложение
// до завершения порта.

func startTunnelIos(raw string, mode string) int { return 1 }

func stopTunnelIos() {}

func tunnelStatusIos() string {
	return `{"state":"stopped","active_connections":0,"tx_bytes":0,"rx_bytes":0,"handshake_age_seconds":-1}`
}

func init() { log.SetOutput(io.Discard) }

func main() {}
