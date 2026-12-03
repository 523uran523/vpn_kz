APP := macos-kz
PKG := .
VERSION := $(shell sed -n 's/^const appVersion = "\(.*\)"/\1/p' main.go)
# with_utls: Reality needs uTLS; with_gvisor: the default "mixed" tun stack.
TAGS := with_gvisor,with_utls
LDFLAGS := -s -w -checklinkname=0 -extldflags=-Wl,-no_warn_duplicate_libraries
FLAGS := -trimpath -tags $(TAGS) -ldflags="$(LDFLAGS)"

APP_BUNDLE := bin/KZ VPN.app
DMG := bin/KZ-VPN-$(VERSION).dmg
SWIFT_SOURCES := $(wildcard app/*.swift)
SWIFTFLAGS := -O -parse-as-library -swift-version 5
ICON_SRC := app/AppIcon.png

# Signing: ad-hoc by default (runs on the Mac that built it). For other Macs:
#   SIGN_ID="Developer ID Application: Name (TEAMID)" NOTARY_PROFILE=kzvpn make dist
# NOTARY_PROFILE is a keychain profile made once with
#   xcrun notarytool store-credentials kzvpn --apple-id ... --team-id ...
SIGN_ID ?= -
NOTARY_PROFILE ?=
ifeq ($(SIGN_ID),-)
CODESIGN := codesign --force --sign -
else
CODESIGN := codesign --force --sign "$(SIGN_ID)" --options runtime --timestamp
endif

# cgo on, as in Homebrew's sing-box: the macOS certificate store and system
# DNS readers in the core use it. Apple clang builds both architectures.
build:
	GOOS=darwin GOARCH=arm64 CGO_ENABLED=1 go build $(FLAGS) -o bin/$(APP)-darwin-arm64 $(PKG)
	GOOS=darwin GOARCH=amd64 CGO_ENABLED=1 go build $(FLAGS) -o bin/$(APP)-darwin-amd64 $(PKG)

# One binary for Apple Silicon and Intel.
universal: build
	lipo -create -output bin/$(APP) bin/$(APP)-darwin-arm64 bin/$(APP)-darwin-amd64
	codesign --force --sign - bin/$(APP)

# Menu bar app "KZ VPN.app" with macos-kz inside (it becomes the service).
app: universal bin/AppIcon.icns
	rm -rf "$(APP_BUNDLE)"
	mkdir -p "$(APP_BUNDLE)/Contents/MacOS" "$(APP_BUNDLE)/Contents/Resources"
	xcrun --sdk macosx swiftc $(SWIFTFLAGS) -target arm64-apple-macos13 $(SWIFT_SOURCES) -o bin/KZVPN-arm64
	xcrun --sdk macosx swiftc $(SWIFTFLAGS) -target x86_64-apple-macos13 $(SWIFT_SOURCES) -o bin/KZVPN-x86_64
	lipo -create -output "$(APP_BUNDLE)/Contents/MacOS/KZVPN" bin/KZVPN-arm64 bin/KZVPN-x86_64
	cp bin/$(APP) "$(APP_BUNDLE)/Contents/MacOS/$(APP)"
	cp bin/AppIcon.icns "$(APP_BUNDLE)/Contents/Resources/AppIcon.icns"
	sed 's/@VERSION@/$(VERSION)/g' app/Info.plist > "$(APP_BUNDLE)/Contents/Info.plist"
	plutil -lint "$(APP_BUNDLE)/Contents/Info.plist"
	$(CODESIGN) "$(APP_BUNDLE)/Contents/MacOS/$(APP)"
	$(CODESIGN) "$(APP_BUNDLE)"
	codesign --verify --deep --strict "$(APP_BUNDLE)"

# Disk image to hand out: drag "KZ VPN" onto "Applications".
dist: app
	rm -rf bin/dmg "$(DMG)"
	mkdir -p bin/dmg
	cp -R "$(APP_BUNDLE)" bin/dmg/
	ln -s /Applications bin/dmg/Applications
	hdiutil create -volname "KZ VPN" -srcfolder bin/dmg -ov -format UDZO "$(DMG)"
	rm -rf bin/dmg
	@if [ "$(SIGN_ID)" != "-" ]; then codesign --force --sign "$(SIGN_ID)" --timestamp "$(DMG)"; fi
	@if [ -n "$(NOTARY_PROFILE)" ]; then \
		xcrun notarytool submit "$(DMG)" --keychain-profile "$(NOTARY_PROFILE)" --wait && \
		xcrun stapler staple "$(DMG)"; \
	fi
	shasum -a 256 "$(DMG)"

bin/AppIcon.icns: $(ICON_SRC)
	rm -rf bin/AppIcon.iconset
	mkdir -p bin/AppIcon.iconset
	for s in 16 32 128 256 512; do \
		sips -z $$s $$s $(ICON_SRC) --out bin/AppIcon.iconset/icon_$${s}x$${s}.png >/dev/null; \
		sips -z $$((s * 2)) $$((s * 2)) $(ICON_SRC) --out bin/AppIcon.iconset/icon_$${s}x$${s}@2x.png >/dev/null; \
	done
	iconutil -c icns bin/AppIcon.iconset -o bin/AppIcon.icns

check:
	go vet -tags $(TAGS) ./...
	go test -race -tags $(TAGS) ./...

clean:
	rm -rf bin

.PHONY: build universal app dist check clean
