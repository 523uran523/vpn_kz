# KZ VPN — актуальный контекст проекта

Обновлено: ноябрь 2026. Личный проект, не продукт SUMMY. Все приватные профили, ключи и секреты хранятся локально вне репозитория.

## Текущая схема (4 платформы)

- **Сервер:** `212.19.134.251`.
  - Обычный `KZ`: `sing-box` VLESS + TLS Reality на TCP `443`.
  - `VK`: userspace WireGuard поверх TURN-relay (`UDP 56001` → backend `127.0.0.1:51888`).
  - Сервис регистрации `kzvk-enroll.service` за Caddy (`HTTPS 8443`): одноразовые ключи `KZVK-...`, выдача `KZ + VK` профилей, bench-эндпоинты.
- **Windows (`windows/`):** C#/WPF (.NET Framework 4). Режимы `KZ` (sing-box) и `VK` (`kz-vk-full-transport.exe` + `sing-box` TUN/WinINET).
  - Исправлен `VK`-режим: единый разбор `dns`-массива в `vk-profile.json`, отфильтрованный WMI-запрос `Win32_IP4RouteTable WHERE InterfaceIndex = ...` (без скана всей таблицы маршрутов каждые 150 мс).
  - Условный UI: при выключенном `ClaudeWatch` кнопка и история проверок скрываются с главного окна.
- **Android (`android/`):** Java + Go/JNI (`libkzvk.so`), `minSdk 26`, `targetSdk 35`, `arm64-v8a`.
  - Реализованы оба режима внутри общего `libkzvk.so`: `VK` (`runtime.go`) и `KZ` (`kz.go` на базе `sing-box` 1.14+ с `gVisor`, DoH `remote-dns`, `sniff` + `hijack-dns`, удалены несовместимые поля `dns_mode`/`dns_address` и `auto_detect_interface`).
  - Убран дублирующий polling в `VkVpnService` (`ScheduledFuture`), при переключении режимов корректно останавливается предыдущая сессия, парсер метрик `parseIpcMetrics` переведён на сканирование без аллокаций.
- **iOS (`ios/` + `android/native/*_apple.go`):** XcodeGen-проект (`local.kzvk.ios` + `local.kzvk.ios.tunnel`) и статическое Go-ядро `libvkcore.a`.
  - `exports_apple.go`, `runtime_apple.go`, `kz_apple.go` реализуют оба режима (`VK` через userspace WireGuard/TURN и `KZ` через `sing-box`), безопасное обнаружение `utun` fd (`KZFindUtunFd` по `getsockopt(SYSPROTO_CONTROL, UTUN_OPT_IFNAME)`), нуль-терминированную передачу строк в `VKCore.swift` и защиту ключей `.completeFileProtectionUntilFirstUserAuthentication` в `ProfileStore.swift`.
  - Требует локальной сборки и подписи на Mac с платной учётной записью Apple Developer (`NetworkExtension`).
- **macOS (`macos/`):**
  - `macos-kz`: Go CLI/daemon для `KZ` (`sing-box` с санитизацией `dns_mode`/`dns_address`) и `VK` (`kz-vk-full-transport` с автогенерацией валидного `transport.json` и потоковым разбором JSON-событий в `/status`).
  - `macos/App`: нативный AppKit-клиент (`KZ VPN.app`, `422×624`) с единым стилем, карточками скорости, настройками (`SettingsSheetController`: Подключение, импорт JSON, `Следить за Claude`, проверка TCP 443/HTTPS 8443).

## Связанные документы

- [docs/architecture.md](docs/architecture.md) — общая схема, потоки трафика, ключи и хранение.
- [docs/server.md](docs/server.md) — сервер `.251`, службы и ограничения.
- [docs/windows.md](docs/windows.md) — Windows-клиент и `Check.ps1`.
- [docs/android.md](docs/android.md) — Android-клиент, `Build.ps1` и JNI/Go ядро.
- [docs/ios.md](docs/ios.md) — iOS-клиент и сборка `libvkcore.a`.
- [docs/macos.md](docs/macos.md) — macOS-клиент и CLI-обёртка.
- [docs/decisions.md](docs/decisions.md) — ключевые инженерные решения.
- [docs/roadmap.md](docs/roadmap.md) — оставшиеся задачи и бэклог.
- [docs/history.md](docs/history.md) — исторический архив (`.208` и ранние сборки).

## Обязательные границы

- Не останавливать, не переключать и не перезапускать активный VPN/Claude во время сессии; живые проверки на реальных устройствах выполняет владелец.
- Не публиковать UUID, private keys, cookies, `vk_call_url`, пароли, `admin.secret` и полные профили.
- Не менять серверные службы, firewall, DNS, proxy и не перезаписывать существующие immutable релизы без отдельного задания.
