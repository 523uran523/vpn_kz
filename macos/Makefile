APP := macos-kz
VK_TRANSPORT := kz-vk-full-transport
SING_BOX := sing-box
SING_BOX_TAGS := with_gvisor,with_clash_api,with_utls
VENDOR_DIR := App/Vendor/bin

.PHONY: build build-arm64 build-amd64 universal vendor-host installer dmg check clean

build: build-arm64 build-amd64 universal

build-arm64:
	@mkdir -p bin/arm64
	GOOS=darwin GOARCH=arm64 CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o bin/arm64/$(APP) .
	(cd ../transport/upstream && GOOS=darwin GOARCH=arm64 CGO_ENABLED=0 go build -mod=mod -trimpath -ldflags="-s -w" -o ../../macos/bin/arm64/$(VK_TRANSPORT) ./cmd/kz-vk-transport)
	(cd ../android/native && GOOS=darwin GOARCH=arm64 CGO_ENABLED=0 go build -mod=mod -tags "$(SING_BOX_TAGS)" -trimpath -ldflags="-s -w" -o ../../macos/bin/arm64/$(SING_BOX) github.com/sagernet/sing-box/cmd/sing-box)

build-amd64:
	@mkdir -p bin/amd64
	GOOS=darwin GOARCH=amd64 CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o bin/amd64/$(APP) .
	(cd ../transport/upstream && GOOS=darwin GOARCH=amd64 CGO_ENABLED=0 go build -mod=mod -trimpath -ldflags="-s -w" -o ../../macos/bin/amd64/$(VK_TRANSPORT) ./cmd/kz-vk-transport)
	(cd ../android/native && GOOS=darwin GOARCH=amd64 CGO_ENABLED=0 go build -mod=mod -tags "$(SING_BOX_TAGS)" -trimpath -ldflags="-s -w" -o ../../macos/bin/amd64/$(SING_BOX) github.com/sagernet/sing-box/cmd/sing-box)

universal:
	@mkdir -p $(VENDOR_DIR) bin/universal
	@for bin in $(APP) $(VK_TRANSPORT) $(SING_BOX); do \
		if command -v lipo >/dev/null 2>&1; then \
			lipo -create -output bin/universal/$$bin bin/arm64/$$bin bin/amd64/$$bin; \
		else \
			cp bin/arm64/$$bin bin/universal/$$bin; \
		fi; \
		cp bin/universal/$$bin $(VENDOR_DIR)/$$bin; \
		chmod +x bin/universal/$$bin $(VENDOR_DIR)/$$bin; \
	done
	@echo "Bundled universal binaries in $(VENDOR_DIR)"

vendor-host:
	@mkdir -p $(VENDOR_DIR)
	@HOST_ARCH=$$(uname -m); if [ "$$HOST_ARCH" = "x86_64" ]; then HOST_ARCH=amd64; fi; \
	echo "Building bundled macOS core binaries for darwin/$$HOST_ARCH..."; \
	GOOS=darwin GOARCH=$$HOST_ARCH CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o $(VENDOR_DIR)/$(APP) . && \
	(cd ../transport/upstream && GOOS=darwin GOARCH=$$HOST_ARCH CGO_ENABLED=0 go build -mod=mod -trimpath -ldflags="-s -w" -o ../../macos/$(VENDOR_DIR)/$(VK_TRANSPORT) ./cmd/kz-vk-transport) && \
	(cd ../android/native && GOOS=darwin GOARCH=$$HOST_ARCH CGO_ENABLED=0 go build -mod=mod -tags "$(SING_BOX_TAGS)" -trimpath -ldflags="-s -w" -o ../../macos/$(VENDOR_DIR)/$(SING_BOX) github.com/sagernet/sing-box/cmd/sing-box) && \
	chmod +x $(VENDOR_DIR)/$(APP) $(VENDOR_DIR)/$(VK_TRANSPORT) $(VENDOR_DIR)/$(SING_BOX)

installer dmg:
	bash ./build-installer.sh

check:
	go test ./...

clean:
	rm -rf bin $(VENDOR_DIR) dist .xcode-build
