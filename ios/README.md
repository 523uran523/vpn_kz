# VK Tunnel для iPhone — эскиз приложения

Это набросок iOS-версии приложения VK Tunnel (телефон Android-версии —
`VPS-Control/Android/phone-app`). Полностью повторяет поведение: два режима
(VK и Казахстан), кнопка включения, переключатель режима, авто-режим по Wi-Fi,
загрузка конфигов, логи. Собирать нужно на MacBook в Xcode.

## Что уже сделано (этот эскиз)

- `project.yml` — проект для XcodeGen (две цели: приложение + туннель).
- `Resources/` — Info.plist и entitlements обеих целей (NetworkExtension,
  app group `group.local.kzvk.ios`).
- `Sources/App/` — весь UI-порт: кнопка с кольцом и свечением, переключатель
  VK/Казахстан, мини-тумблер, карточка настроек, главный экран, анимации.
- `Sources/Shared/` — `ProfileStore` (шифрованные профили, identity, ключ
  публикуется в `public-key.txt`), `LogStore` (логи по дням, автоочистка,
  512 КБ), `VKCore` (обёртка над Go), `TunnelMode`.
- `Sources/Tunnel/PacketTunnelProvider.swift` — расширение туннеля: старт,
  стоп, авто-переключение по NWPathMonitor, авто-ответ статуса приложению.
- `VPS-Control/Android/native/exports_apple.go` + `runtime_apple.go` + `kz_apple.go` —
  C-экспорты Go-ядра для iOS и заглушки darwin (см. TODO ниже).

## Сборка на Mac (по шагам)

1. Установить Xcode (App Store) и инструменты:
   ```
   xcode-select --install
   brew install xcodegen go
   ```
2. Скопировать папку `VPS-Control` на Mac (вся она, не только `iPhone`).
3. Собрать Go-ядро в статическую библиотеку (из `VPS-Control/Android/native`):
   ```
   CGO_ENABLED=1 GOOS=ios GOARCH=arm64 \
     go build -buildmode=c-archive -o ../../iPhone/Bridge/libvkcore.a .
   ```
   (для симулятора — `GOARCH=arm64` + `SDK=iphonesimulator` через
   `xcrun --sdk iphonesimulator --show-sdk-path`; можно собирать две
   библиотеки и склеивать `lipo`, либо начать с одной для устройства).
4. Сгенерировать проект и открыть:
   ```
   cd VPS-Control/iPhone
   xcodegen generate
   open VKTunnel.xcodeproj
   ```
5. В Xcode: обе цели → Signing & Capabilities → выбрать свою команду
   (нужен платный Apple Developer, $99/год — для NetworkExtension иначе не
   подписать). Проверить, что bundle id уникальны: `local.kzvk.ios` и
   `local.kzvk.ios.tunnel`.
6. Подключить iPhone, выбрать его как устройство и нажать Run.

## TODO на Mac (порт Go-ядра, обязательно)

Все места помечены в коде комментарием `TODO(darwin-on-mac)`.

1. `android/native/runtime_apple.go` — портировать `runtime.go`:
   userspace WireGuard и turn-proxy поверх пакетного потока
   NEPacketTunnelProvider (на iOS нет доступа к `/dev/utun`; образец — то,
   как это сделано в WireGuardKit: читать/писать пакеты через
   `packetFlow.readPackets`/`writePackets`).
2. `android/native/kz_apple.go` — портировать `kz.go` (sing-box VLESS Reality)
   на iOS: убрать зависимость от unix-fd, проверить, что sing-box собирается
   под iOS.
3. `Sources/Tunnel/PacketTunnelProvider.swift` — заменить вызов
   `VKCore.shared.start(...)` на реальный мост «packetFlow → Go-ядро»
   (сейчас там стоит заглушка, помеченная TODO).
4. Проверить на реальном iPhone: включение, оба режима, авто-переключение
   по Wi-Fi/мобильной сети, загрузка конфигов через «Файлы», запись логов.

## Чего в эскизе нет (сознательно)

- Иконок приложения (нарисовать в Xcode или добавить позже).
- Тестов и CI.
- Проверки на симуляторе (туннель на симуляторе работает не всегда —
  основной тест на живом iPhone).

## Как переносить конфиги на iPhone

Через «Файлы»: положить `vk-profile.json` или `kz-config.json` в «На iPhone →
VK Tunnel», затем в приложении: шестерёнка → «Загрузка конфигов» → выбрать
файл. Логи лежат там же: «На iPhone → VK Tunnel → logs».

## Границы (не нарушать)

- VK-профиль на новом iPhone заработает только после того, как новый
  публичный ключ будет добавлен пиром на сервере (как и на Android).
- Телефонный VPN не включать владельцу без его решения; тестирование
  подключения выполняет владелец.
- Секреты (профили, ключи) не публиковать.
