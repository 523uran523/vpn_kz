//go:build android && cgo

// SPDX-License-Identifier: GPL-3.0-or-later
package main

/*
#include <stdlib.h>
*/
import "C"

//export kzValidate
func kzValidate(raw *C.char) *C.char {
	_, err := parseProfile(C.GoString(raw))
	if err != nil {
		return C.CString(err.Error())
	}
	return C.CString("")
}

//export kzValidateKZ
func kzValidateKZ(raw *C.char) *C.char {
	if err := validateKZ(C.GoString(raw)); err != nil {
		return C.CString(err.Error())
	}
	return C.CString("")
}

//export kzGenerate
func kzGenerate() *C.char { return C.CString(generateKeys()) }

//export kzStart
func kzStart(fd C.int, raw *C.char, mode *C.char) C.int { return C.int(startTunnel(int(fd), C.GoString(raw), C.GoString(mode))) }

//export kzStop
func kzStop() { stopTunnel() }

//export kzStatus
func kzStatus() *C.char { return C.CString(tunnelStatus()) }

//export kzPathChanged
func kzPathChanged() { pathChanged() }
