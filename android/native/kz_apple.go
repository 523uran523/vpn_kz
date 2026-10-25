//go:build darwin

// SPDX-License-Identifier: GPL-3.0-or-later
package main

import "errors"

// TODO(darwin-on-mac): портировать kz.go (sing-box VLESS Reality) на iOS:
//   - убрать зависимость от unix fd, работать поверх tun, который принимает
//     пакетный поток NEPacketTunnelProvider;
//   - проверить сборку sing-box под iOS (CGO_ENABLED=1, GOOS=ios).

func validateKZ(raw string) error {
	if raw == "" {
		return errors.New("empty config")
	}
	return errors.New("kz: not implemented on darwin yet")
}
