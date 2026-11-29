#!/usr/bin/env bash
set -euo pipefail

# Builds a self-contained KZ VPN.app (with macos-kz, sing-box, kz-vk-full-transport inside)
# and packages it into both KZ-VPN-macOS.dmg and KZ-VPN-macOS.pkg on macOS.

SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"
APP_DIR="$SCRIPT_DIR/App"
DIST_DIR="$SCRIPT_DIR/dist"
BUILD_DIR="$SCRIPT_DIR/.xcode-build"
HOST_ONLY=0

for arg in "$@"; do
  case "$arg" in
    --host-only) HOST_ONLY=1 ;;
    *)
      echo "Unknown option: $arg" >&2
      echo "Usage: $0 [--host-only]" >&2
      exit 1
      ;;
  esac
done

if [[ "$(uname -s)" != "Darwin" ]]; then
  echo "error: macOS installer (.app / .dmg / .pkg) must be built on macOS (Xcode + hdiutil + pkgbuild)." >&2
  exit 1
fi

for tool in go xcodebuild xcodegen hdiutil pkgbuild shasum; do
  if ! command -v "$tool" >/dev/null 2>&1; then
    echo "error: missing required tool '$tool'. Install Xcode + 'brew install xcodegen go'." >&2
    exit 1
  fi
done

if [[ "$HOST_ONLY" -eq 1 ]]; then
  make -C "$SCRIPT_DIR" vendor-host
else
  make -C "$SCRIPT_DIR" build
fi

cd "$APP_DIR"
xcodegen generate

rm -rf "$BUILD_DIR"
XCODE_ARGS=(
  -project "$APP_DIR/KZVpnMac.xcodeproj"
  -scheme KZVpnMac
  -configuration Release
  -derivedDataPath "$BUILD_DIR"
)
if [[ -n "${DEVELOPMENT_TEAM:-}" ]]; then
  XCODE_ARGS+=("DEVELOPMENT_TEAM=$DEVELOPMENT_TEAM")
else
  XCODE_ARGS+=("CODE_SIGN_IDENTITY=-" "CODE_SIGNING_REQUIRED=NO")
fi

xcodebuild "${XCODE_ARGS[@]}" build

BUILT_APP="$BUILD_DIR/Build/Products/Release/KZVpnMac.app"
if [[ ! -d "$BUILT_APP" ]]; then
  echo "error: expected built app at $BUILT_APP" >&2
  exit 1
fi

for bin in KZVpnMac macos-kz sing-box kz-vk-full-transport; do
  if [[ ! -x "$BUILT_APP/Contents/MacOS/$bin" ]]; then
    echo "error: missing bundled executable Contents/MacOS/$bin inside app" >&2
    exit 1
  fi
done

rm -rf "$DIST_DIR"
STAGE_DIR="$DIST_DIR/stage"
mkdir -p "$STAGE_DIR"
cp -R "$BUILT_APP" "$STAGE_DIR/KZ VPN.app"
ln -s /Applications "$STAGE_DIR/Applications"

DMG_PATH="$DIST_DIR/KZ-VPN-macOS.dmg"
PKG_PATH="$DIST_DIR/KZ-VPN-macOS.pkg"

hdiutil create \
  -volname "KZ VPN" \
  -srcfolder "$STAGE_DIR" \
  -ov \
  -format UDZO \
  "$DMG_PATH"

pkgbuild \
  --component "$STAGE_DIR/KZ VPN.app" \
  --install-location /Applications \
  "$PKG_PATH"

rm -rf "$STAGE_DIR"

echo "Built macOS installers:"
shasum -a 256 "$DMG_PATH" "$PKG_PATH"
