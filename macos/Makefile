APP := macos-kz
PKG := .

build:
	GOOS=darwin GOARCH=arm64 CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o bin/$(APP)-darwin-arm64 $(PKG)
	GOOS=darwin GOARCH=amd64 CGO_ENABLED=0 go build -trimpath -ldflags="-s -w" -o bin/$(APP)-darwin-amd64 $(PKG)

check:
	go test ./...

clean:
	rm -rf bin
