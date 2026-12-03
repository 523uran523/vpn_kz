//go:build with_utls && with_gvisor

package main

// coreComplete reports whether the core was built with the features the KZ
// profile needs: uTLS for Reality and gVisor for the tun stack.
const coreComplete = true
