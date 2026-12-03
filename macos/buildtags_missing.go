//go:build !with_utls || !with_gvisor

package main

// Built without -tags with_gvisor,with_utls: Reality would fail at connect.
const coreComplete = false
