# VPN

Личный проект VPN: сервер `212.19.134.251`, Windows-клиент `KZ/VK`, Android-клиент
`VK Tunnel` и отдельное направление iOS. Это не продукт SUMMY.

## Архитектура (в двух абзацах)

Клиент подходит к серверу `.251` двумя путями: обычный казахстанский VPN через
sing-box/VLESS+Reality на TCP 443, и VK-туннель через userspace WireGuard,
который оборачивается в VK TURN-relay (UDP 56001/51888) и выходит на сервере.
Подробнее: [docs/architecture.md](docs/architecture.md).

Устройства регистрируются через временный одноразовый ключ `KZVK-...` сервиса
`kzvk-enroll` (HTTPS:8443): он выдаёт одновременно KZ-конфиг и VK-peer.
`admin.secret` и приватные профили не публикуются.

## Состав репозитория

| Папка | Что это | Как собрать |
|---|---|---|
| `windows/` | Windows-клиент C#/WPF, обычный KZ и полный VK | `powershell -ExecutionPolicy Bypass -File windows\Build.ps1` |
| `android/` | Android-клиент Java + Go/JNI | `powershell -ExecutionPolicy Bypass -File android\Build.ps1 -SkipNative` |
| `ios/` | iOS-эскиз (XcodeGen + Go bridge) | на MacBook: `cd ios && xcodegen generate` |
| `macos/` | macOS-клиент: приложение в строке меню + консольный `macos-kz`, встроенное ядро sing-box, регистрация ключом | `make -C macos app`, тесты `make -C macos check` |
| `server/` | регистрация устройств (`enrollment`) и VK-backend скрипты | `cd server/enrollment && python -m unittest test_enroll` |
| `transport/` | общий Go-транспорт VK + диагностические скрипты | `powershell -ExecutionPolicy Bypass -File transport\Build-Transport.ps1` |
| `docs/` | детальная документация | — |

## Текущие артефакты

- Windows: `windows/releases/2026.10.19.1/KZ-VPN.exe` (270 848 байт),
  SHA256 `457A2B72071F0634845928AA4E78891457772D711C6BED9DE3594C1DF976A732`.
  KZ слева — обычный VPN; VK справа — полный VK-режим.
- Android: `android/Releases/0.1.7/VK-Tunnel-0.1.7-arm64.apk`,
  SHA256 `813B14621AABD041F36EDDD3AC48A32BECBD600D121DE939D3F9C511A4B52487`.
  `0.1.6` остаётся immutable-артефактом.
- Test APK: `local.kzvk.android.test` («VK Tunnel Test») собирается через
  `android/Build.ps1 -AppId local.kzvk.android.test -Label "VK Tunnel Test"`.
- iOS передаётся отдельно, владелец сервера собирает его на Mac.

## Быстрый старт

- Windows: `windows\Build.ps1` → `windows\KZ-VPN.exe`; `windows\Check.ps1` → офлайн-проверки.
- Android: `android\Build.ps1 -SkipNative` → APK в `android/.build/run-*/`.
- Серверные тесты: `cd server/enrollment && python -m unittest test_enroll` (14 тестов).

## Документация

- [AGENTS.md](AGENTS.md) — границы и правила.
- [PROJECT-CONTEXT.md](PROJECT-CONTEXT.md) — текущая схема.
- [docs/server.md](docs/server.md), [docs/windows.md](docs/windows.md),
  [docs/android.md](docs/android.md), [docs/ios.md](docs/ios.md).
- [docs/architecture.md](docs/architecture.md), [docs/decisions.md](docs/decisions.md),
  [docs/history.md](docs/history.md), [docs/roadmap.md](docs/roadmap.md).

## Безопасность

Не останавливать и не перезапускать VPN/Claude, не включать VPN на телефоне
агентом, не менять серверные службы/firewall/DNS/proxy без согласованного
задания, не публиковать пароли, приватные ключи, UUID, `vk_call_url` и полные
профили. Старый сервер `.208` и старые сборки — только история.

## APK/test сервер
См. [docs/tecno-server.md](docs/tecno-server.md).
