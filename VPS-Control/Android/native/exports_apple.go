//go:build darwin && cgo

// SPDX-License-Identifier: GPL-3.0-or-later
package main

/*
#include <stdlib.h>
*/
import "C"

import "unsafe"

//export KZGenerate
func KZGenerate() *C.char { return C.CString(generateKeys()) }

//export KZValidate
func KZValidate(raw *C.char) C.int {
	if _, err := parseProfile(C.GoString(raw)); err != nil {
		return C.int(1)
	}
	return C.int(0)
}

//export KZValidateKZ
func KZValidateKZ(raw *C.char) C.int {
	if err := validateKZ(C.GoString(raw)); err != nil {
		return C.int(1)
	}
	return C.int(0)
}

//export KZStartIos
func KZStartIos(raw *C.char, mode *C.char) C.int {
	return C.int(startTunnelIos(C.GoString(raw), C.GoString(mode)))
}

//export KZStop
func KZStop() { stopTunnelIos() }

//export KZStatus
func KZStatus() *C.char { return C.CString(tunnelStatusIos()) }

//export KZFree
func KZFree(p *C.char) {
	if p != nil {
		C.free(unsafe.Pointer(p))
	}
}
