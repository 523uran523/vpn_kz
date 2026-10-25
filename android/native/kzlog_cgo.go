//go:build android && cgo

// SPDX-License-Identifier: GPL-3.0-or-later
package main

/*
#cgo LDFLAGS: -llog
#include <android/log.h>
#include <stdlib.h>
static void kz_log_error(const char *message) {
	__android_log_write(ANDROID_LOG_ERROR, "kzvk-native", message);
}
*/
import "C"

import "unsafe"

func logNativeError(message string) {
	cMessage := C.CString(message)
	defer C.free(unsafe.Pointer(cMessage))
	C.kz_log_error(cMessage)
}
