# KZ VPN для iOS (Swift + Go c-archive)

iOS-версия **KZ VPN** (`ios/`) полностью повторяет интерфейс и логику Windows, Android и macOS: два режима (**KZ** и **VK**), центральная кнопка питания со свечением, переключатель режимов, автопереключение Wi-Fi → KZ / сотовая сеть → VK, загрузка и шифрование конфигов, диагностика и выгрузка логов.

## Архитектура

- `ios/project.yml` — конфигурация XcodeGen с двумя целями:
  - `VKTunnel` (`local.kzvk.ios`) — основное приложение (`Sources/App/`, `Sources/Shared/`).
  - `VKTunnelExtension` (`local.kzvk.ios.tunnel`) — расширение `NEPacketTunnelProvider` (`Sources/Tunnel/`, `Sources/Shared/`).
- `android/native/exports_apple.go`, `runtime_apple.go`, `kz_apple.go` — общее Go-ядро, компилируемое в `ios/Bridge/libvkcore.a`:
  - **Режим VK:** userspace WireGuard поверх `vk-turn-proxy` (если `utun` fd доступен, использует `tun.CreateTUNFromFile`; иначе — `applePacketTun` + `packetFlow.readPackets`/`writePackets`).
  - **Режим KZ:** встроенный `sing-box` 1.14+ со стеком `gVisor`, очисткой десктопных полей TUN (`dns_mode`, `dns_address`, `auto_route`, `strict_route`), принудительным `sniff` / `hijack-dns` и удалённым DoH DNS.
  - **Безопасность и память:** `debug.SetMemoryLimit(24 << 20)` и `GODEBUG=asyncpreemptoff=1` в C-конструкторе (укладывается в лимит ~50 МБ Jetsam для NetworkExtension).
  - **Безопасный поиск `utun` fd:** `KZFindUtunFd()` использует `getsockopt(..., SYSPROTO_CONTROL, UTUN_OPT_IFNAME)` вместо незащищённого KVC, а `ProfileStore` хранит зашифрованные профили AES-GCM с классом защиты `completeUntilFirstUserAuthentication` для стабильной работы при заблокированном экране.

## Сборка на MacBook («из коробки»)

1. Установить Xcode (App Store), Command Line Tools, Go и XcodeGen:
   ```sh
   xcode-select --install
   brew install xcodegen go
   ```
2. Сгенерировать Xcode-проект и открыть его (`project.yml` автоматически вызовет `./build-core.sh` при первом билде, либо можно выполнить `./ios/build-core.sh` вручную — внутри `libvkcore.a` уже собраны и `sing-box` 1.14.3, и `vk-turn-proxy`):
   ```sh
   cd ios
   xcodegen generate
   open VKTunnel.xcodeproj
   ```
3. В Xcode для обеих целей (`VKTunnel` и `VKTunnelExtension`) указать свою команду подписи (`Signing & Capabilities` → платный Apple Developer аккаунт с поддержкой `NetworkExtension` и App Group `group.local.kzvk.ios`).
4. Подключить iPhone по USB, выбрать устройство и запустить сборку (`Cmd+R`).
5. После первого запуска открыть **Настройки → Подключение**, ввести одноразовый ключ `KZVK-XXXX-XXXX-XXXX` и ссылку звонка VK — приложение само зарегистрирует устройство на `kzvk-enroll` (`HTTPS 8443`) и загрузит оба профиля (`KZ` и `VK`), ручной перенос JSON не требуется.

## Важные примечания

- Исторические документы передачи (`ios/HANDOFF.md`, `ios/HANDOFF-IPHONE-FULL.md`) сохранены как архивные материалы; актуальные пути и команды приведены в этом README и `docs/ios.md`.
- Для ручного режима без ключа публичный ключ устройства лежит в `Файлы → KZ VPN → public-key.txt`.
- Живое тестирование VPN на iPhone выполняет владелец устройства; секреты и профили в репозиторий не добавляются.
