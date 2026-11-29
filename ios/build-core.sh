#!/usr/bin/env bash
set -euo pipefail

ROOT_DIR="$(cd "$(dirname "$0")/.." && pwd)"
NATIVE_DIR="$ROOT_DIR/android/native"
BRIDGE_DIR="$ROOT_DIR/ios/Bridge"

SDK_PATH="$(xcrun --sdk iphoneos --show-sdk-path)"
CC="$(xcrun --sdk iphoneos --find clang)"
ARCH_FLAGS="-arch arm64 -isysroot $SDK_PATH -miphoneos-version-min=15.0"

mkdir -p "$BRIDGE_DIR"
cd "$NATIVE_DIR"

CGO_ENABLED=1 \
GOOS=ios \
GOARCH=arm64 \
CC="$CC $ARCH_FLAGS" \
CGO_CFLAGS="$ARCH_FLAGS" \
CGO_LDFLAGS="$ARCH_FLAGS" \
go build -mod=mod -tags "with_gvisor,with_clash_api,with_utls" -trimpath -ldflags="-s -w" -buildmode=c-archive -o "$BRIDGE_DIR/libvkcore.a" .

echo "Built $BRIDGE_DIR/libvkcore.a"
