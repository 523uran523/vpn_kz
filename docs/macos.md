# macOS-клиент KZ VPN

Направление macOS состоит из консольного Go-wrapper (`macos/main.go`, `macos/config.go`) и графического AppKit-приложения (`macos/App/`).

## Архитектура

- **`macos-kz` (Go CLI/daemon):**
  - Ищет `sing-box` и `kz-vk-full-transport` в первую очередь рядом с исполняемым файлом (`KZ VPN.app/Contents/MacOS/`), затем в `PATH`/Homebrew, и поддерживает остановку по локальному HTTP `POST /stop`.
  - В режиме `KZ` санитизирует входящий конфиг `sing-box` (`sanitizeKZConfig`), удаляет устаревшие поля `dns_mode`/`dns_address` из `tun` inbound, подставляет резервный DoH DNS и правила `sniff`/`hijack-dns`, проверяет через `sing-box check` и читает живой трафик из временного Clash `/traffic` контроллера на `127.0.0.1`.
  - В режиме `VK` (`buildVKTransportConfig`) преобразует любой `vk-profile.json` или `transport.json` в строгую схему `kz-vk-full-transport` (`version: 1`, `listen: 127.0.0.1:19090`, `client: 127.0.0.1:19091`, сервер `:56001`, домен `vk.ru`), проверяет через `kz-vk-full-transport check -config <abs>` и запускает `kz-vk-full-transport run -config <abs>`, транслируя JSON-события скорости/состояния в HTTP `/status`.
- **`KZ VPN.app` (`macos/App/`):**
  - `MacMainViewController` (размер окна `422×624`) полностью повторяет дизайн Windows/Android/iOS, при запуске без `root` запрашивает права администратора (Touch ID / пароль macOS) через `NSAppleScript` для создания `utun` и чисто гасит процесс при нажатии «ОТКЛЮЧИТЬ» или выходе (`applicationWillTerminate`).
  - `MacEnrollClient` + `SettingsSheetController` генерируют локальную пару Curve25519 и активируют ключ `KZVK-...` на `kzvk-enroll`, автоматически загружая профили `KZ` и `VK`, либо позволяют импортировать готовый `.json`.

## Сборка и проверка («из коробки»)

- Unit-тесты Go-обёртки (`TestSanitizeKZConfigStripsLegacyTunFields`, `TestBuildVKTransportConfigNormalizesProfileAndURL`, `TestBuildVKTransportConfigRejectsInvalidHost`): `cd macos && make check`.
- Полная сборка universal-бинарников (`macos-kz`, `sing-box` v1.14.3, `kz-vk-full-transport`) в `macos/App/Vendor/bin`: `cd macos && make`.
- Приложение macOS (на Mac): `cd macos/App && xcodegen generate && open KZVpnMac.xcodeproj` — все три бинарника встраиваются в `KZ VPN.app/Contents/MacOS/`. Для распространения вне локального Mac потребуется подпись/нотаризация Apple Developer.
