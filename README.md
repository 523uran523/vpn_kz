# KZ VPN (`vpn_kz`)

Личный кроссплатформенный VPN-комплекс для сервера `212.19.134.251` с общим дизайном и единым поведением на четырёх платформах: **Windows**, **Android**, **iOS** и **macOS**. Это личный проект, не продукт SUMMY.

## Архитектура и режимы

Клиент работает к серверу `.251` в двух взаимозаменяемых режимах:

1. **KZ (обычный VPN):** `sing-box` (VLESS + TLS Reality, порт сервера `TCP 443`, удалённый DoH DNS, `sniff` + `hijack-dns`).
2. **VK (туннель через TURN):** userspace WireGuard поверх мультиплексированного `DTLS/SRTP` TURN-relay VK-звонков (`UDP 56001` relay → `127.0.0.1:51888` backend).

Регистрация новых устройств выполняется через одноразовый ключ `KZVK-XXXX-XXXX-XXXX` на сервисе `kzvk-enroll` (`HTTPS 8443`), который выдаёт одновременно профиль `KZ` и пир `VK`. `admin.secret`, приватные ключи, UUID и полные профили никогда не публикуются. Подробнее: [docs/architecture.md](docs/architecture.md).

## Состав репозитория

| Папка | Назначение | Сборка / Проверка |
|---|---|---|
| `windows/` | Клиент Windows (C#/WPF, .NET Framework 4), режимы `KZ` и `VK`, защита `Claude` | `powershell -ExecutionPolicy Bypass -File windows\Build-Release.ps1` и `windows\Check.ps1` |
| `android/` | Клиент Android (`local.kzvk.android`, Java + Go/JNI `libkzvk.so` со встроенным `sing-box` 1.14.3 и VK-транспортом) | `powershell -ExecutionPolicy Bypass -File android\Build.ps1 [-SkipNative]` |
| `ios/` | Клиент iOS (`VKTunnel` + `PacketTunnelProvider`, Swift + `libvkcore.a` с `sing-box` и автоактивацией `KZVK-`) | На Mac: `./ios/build-core.sh && cd ios && xcodegen generate` |
| `macos/` | Клиент macOS (`macos-kz` Go daemon + нативный GUI `KZ VPN.app` со встроенными `sing-box` и `kz-vk-full-transport`) | `make -C macos && make -C macos check` и `cd macos/App && xcodegen generate` |
| `server/` | Сервис регистрации устройств (`enrollment`) и скрипты `vk-backend` | `cd server/enrollment && python -m unittest test_enroll` |
| `transport/` | Модифицированный GPL-3.0 Go-транспорт `kz-vk-full-transport` и диагностика | `powershell -ExecutionPolicy Bypass -File transport\Build-Transport.ps1` |
| `docs/` | Документация архитектуры, платформ и решений | — |

## Работа «из коробки» после установки

На всех четырёх платформах ядра (`sing-box` и VK TURN/WireGuard транспорт) и клиент регистрации устройства (`POST /api/activate` с ключом `KZVK-XXXX-XXXX-XXXX` и ссылкой звонка VK) встроены прямо в установочный пакет:
- **Android:** `sing-box` v1.14.3 и `vk-turn-proxy` скомпилированы внутрь `libkzvk.so` внутри APK; при первом запуске достаточно ввести ключ `KZVK-...` в «Подключение».
- **Windows:** `Build-Release.ps1` собирает переносимую папку с `KZ-VPN.exe`, проверенным `sing-box\sing-box.exe` и `transport\bin\kz-vk-full-transport.exe` (встроенная активация `KZVK-...` в окне «Подключение»); требуются только права администратора (ярлык через `Create-Shortcut.ps1`).
- **iOS:** `libvkcore.a` содержит `sing-box` v1.14.3 и `vk-turn-proxy` (скрипт сборки встроено запускается в `project.yml`), а экран «Подключение» сам активирует ключ `KZVK-...` и импортирует профили `KZ` и `VK`; для установки на iPhone нужна подпись платного Apple Developer аккаунта (`NetworkExtension`).
- **macOS:** `macos/Makefile` компилирует из исходников репозитория сразу все три бинарника (`macos-kz`, `sing-box` v1.14.3, `kz-vk-full-transport`) и `KZVpnMac.xcodeproj` встраивает их прямо внутрь `KZ VPN.app/Contents/MacOS/`; активация `KZVK-...` встроена в Настройки, а при первом нажатии «ВКЛЮЧИТЬ» запрашивается системный пароль / Touch ID для поднятия `utun`.

## Единый UI и опция «Следить за Claude»

На всех четырёх платформах приведён единый интерфейс `KZ VPN`:
- Центральная кнопка включения со свечением под активный режим (**зелёный** — `KZ`, **синий** — `VK`, **красный** — ошибка).
- Переключатель режимов `KZ / VK` с индикаторами доступности профилей.
- Две карточки скорости (`↓ ПРИЁМ` / `↑ ПЕРЕДАЧА`, `Мбит/с` и суммарный трафик).
- Если в настройках отключена опция **«Следить за Claude»** (`ClaudeWatch`), кнопка и опрос процессов/истории Claude полностью скрываются с главного экрана и не тратят ресурсы в фоне.

## Быстрый старт и проверки

- **Windows:** `windows\Check.ps1` (офлайн-проверки), `windows\Build-Release.ps1` → готовый переносимый каталог `windows\releases\<version>\`.
- **Android:** `android\Build.ps1 -SkipNative` (APK без пересборки NDK) или полный `android\Build.ps1`.
- **iOS (macOS):** `cd ios && xcodegen generate && open VKTunnel.xcodeproj` (при отсутствии `Bridge/libvkcore.a` соберётся автоматически).
- **macOS:** `cd macos && make check && cd App && xcodegen generate && open KZVpnMac.xcodeproj` (`Vendor/bin/{macos-kz,sing-box,kz-vk-full-transport}` встраиваются автоматически).
- **Серверные тесты:** `cd server/enrollment && python -m unittest test_enroll`.

## Документация

- [AGENTS.md](AGENTS.md) — границы работы с сервером и секретами.
- [PROJECT-CONTEXT.md](PROJECT-CONTEXT.md) — актуальный контекст проекта.
- Платформы: [docs/windows.md](docs/windows.md), [docs/android.md](docs/android.md), [docs/ios.md](docs/ios.md), [docs/macos.md](docs/macos.md).
- Система: [docs/architecture.md](docs/architecture.md), [docs/server.md](docs/server.md), [docs/decisions.md](docs/decisions.md), [docs/roadmap.md](docs/roadmap.md), [docs/history.md](docs/history.md).

## Правила безопасности

- Не публиковать `admin.secret`, приватные ключи, UUID, `vk_call_url`, cookies и полные профили.
- Не останавливать и не перезапускать активный VPN/Claude во время работы сессии и не включать VPN на устройствах владельца без прямого задания.
- Не изменять серверные службы, firewall, DNS и proxy без отдельного согласования.
