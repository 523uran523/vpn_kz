# VPN

Личный проект VPN: сервер `212.19.134.251`, Windows-клиент KZ/VK, Android
`VK Tunnel` и отдельная передача iOS.

## Актуальные артефакты

- Windows: `VPS-Control\Releases\2026.10.19.1\KZ-VPN.exe`
  - KZ слева — обычный казахстанский VPN;
  - VK справа — полный VK-режим;
  - SHA256 `457A2B72071F0634845928AA4E78891457772D711C6BED9DE3594C1DF976A732`.
- Android: `VPS-Control\Android\Releases\0.1.7\VK-Tunnel-0.1.7-arm64.apk`
  - SHA256 `813B14621AABD041F36EDDD3AC48A32BECBD600D121DE939D3F9C511A4B52487`;
  - регистрация по одноразовому ключу, «Проверка сети», плитка в шторке;
  - 0.1.6 (`Releases\0.1.6`) остаётся как immutable-артефакт.
- Android test: `local.kzvk.android.test` («VK Tunnel Test») — собирается
  `Build.ps1 -AppId local.kzvk.android.test -Label "VK Tunnel Test"`, ставится
  рядом с 0.1.6 и не заменяет его.
- Сервис регистрации: `VPS-Control\Server-KZVK` (одноразовые ключи, выдача
  KZ+VK конфигов, bench), развёрнут как `kzvk-enroll.service` на `.251`.
- iOS-передача: `VPS-Control\iPhone\HANDOFF-IPHONE-FULL.md`; iOS-разработчик
  работает отдельно.

## Документы

- `AGENTS.md` — обязательные границы и правила чатов.
- `PROJECT-CONTEXT.md` — текущая схема и состояние.
- `Context/SERVER.md` — сервер `.251`, службы, порты, peers.
- `Context/WINDOWS.md` — Windows reference, сборка, проверки.
- `Context/ANDROID.md` — Android 0.1.6 и границы теста.
- `Context/DECISIONS.md` — принятые решения.
- `Context/HISTORY.md` — старый `.208`, старые сборки, macOS-handoff.

## Безопасность

Не останавливать VPN/Claude, не включать VPN на телефоне агенту, не менять
серверные службы/firewall/DNS/proxy без задания, не публиковать пароли,
private keys, UUID, `vk_call_url` и полные профили. Старый сервер `.208` и
старые сборки — только история.
