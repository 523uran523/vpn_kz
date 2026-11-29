//go:build darwin && cgo

// SPDX-License-Identifier: GPL-3.0-or-later
package main

/*
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>

#ifndef SYSPROTO_CONTROL
#define SYSPROTO_CONTROL 2
#endif
#ifndef UTUN_OPT_IFNAME
#define UTUN_OPT_IFNAME 2
#endif

// Set GODEBUG=asyncpreemptoff=1 before the Go runtime initializes so iOS/macOS
// NetworkExtension threads without sigaltstack do not abort the process.
__attribute__((constructor))
static void kz_disable_async_preempt(void) {
	setenv("GODEBUG", "asyncpreemptoff=1", 1);
}

static int32_t kz_find_utun_fd(void) {
	char ifname[32];
	for (int fd = 3; fd <= 1024; fd++) {
		socklen_t len = sizeof(ifname);
		memset(ifname, 0, sizeof(ifname));
		if (getsockopt(fd, SYSPROTO_CONTROL, UTUN_OPT_IFNAME, ifname, &len) == 0) {
			if (strncmp(ifname, "utun", 4) == 0) {
				return (int32_t)fd;
			}
		}
	}
	return -1;
}

typedef void (*kz_packet_writer_fn)(const void *data, int32_t len, int32_t family);
static kz_packet_writer_fn g_packet_writer = NULL;

static void kz_set_packet_writer(kz_packet_writer_fn fn) {
	g_packet_writer = fn;
}

static void kz_emit_packet(const void *data, int32_t len, int32_t family) {
	if (g_packet_writer && data && len > 0) {
		g_packet_writer(data, len, family);
	}
}
*/
import "C"

import "unsafe"

func findAppleUtunFd() int {
	return int(C.kz_find_utun_fd())
}

func emitPacketToApple(pkt []byte, family int32) {
	if len(pkt) == 0 {
		return
	}
	C.kz_emit_packet(unsafe.Pointer(&pkt[0]), C.int32_t(len(pkt)), C.int32_t(family))
}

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

//export KZFindUtunFd
func KZFindUtunFd() C.int32_t {
	return C.kz_find_utun_fd()
}

//export KZSetPacketWriter
func KZSetPacketWriter(fn C.kz_packet_writer_fn) {
	C.kz_set_packet_writer(fn)
}

//export KZPushPacket
func KZPushPacket(data unsafe.Pointer, length C.int32_t) {
	if data == nil || length <= 0 || length > 65535 {
		return
	}
	buf := C.GoBytes(data, length)
	pushApplePacket(buf)
}

//export KZStartIos
func KZStartIos(raw *C.char, mode *C.char) C.int {
	return C.int(startTunnelIos(-1, C.GoString(raw), C.GoString(mode)))
}

//export KZStartIosWithFd
func KZStartIosWithFd(fd C.int32_t, raw *C.char, mode *C.char) C.int {
	return C.int(startTunnelIos(int(fd), C.GoString(raw), C.GoString(mode)))
}

//export KZStop
func KZStop() { stopTunnelIos() }

//export KZStatus
func KZStatus() *C.char { return C.CString(tunnelStatusIos()) }

//export KZPathChanged
func KZPathChanged() { pathChangedIos() }

//export KZFree
func KZFree(p *C.char) {
	if p != nil {
		C.free(unsafe.Pointer(p))
	}
}
