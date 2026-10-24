# VPN — актуальный контекст проекта

Обновлено 25.10.2026. Рабочий каталог:
`C:\Users\523ur\Documents\MyProjects\VPN`. Исходное дерево сохранено как
`VPS-Control`, чтобы не ломать относительные пути. Это личный проект, не
продукт SUMMY.

## Текущая схема

- **Сервер:** `212.19.134.251`. Обычный KZ VPN — sing-box/VLESS Reality;
  VK — userspace WireGuard + TURN-relay (`443`, `56001`, `51888`).
- **Windows:** эталонная сборка `VPS-Control\Releases\2026.10.19.1\KZ-VPN.exe`,
  C#/WPF/.NET Framework 4. KZ — обычный VPN, VK — полный VK-режим.
- **Android:** `local.kzvk.android` 0.1.7, arm64-v8a, minSdk 26. Профили KZ и
  VK импортированы; тест на телефоне выполняет владелец. Отдельно
  устанавливается тестовая сборка `local.kzvk.android.test` («VK Tunnel
  Test»): раздел «Подключение» (ключ активации + ссылка VK либо загрузка
  конфигов), «Проверка сети» внизу меню, плитка в шторке, исключение
  VK/MAX/Яндекс из туннеля.
- **Сервис регистрации:** `VPS-Control/Server-KZVK` → на `.251` как
  `kzvk-enroll.service` за Caddy `kzvk.212-19-134-251.sslip.io:8443`.
  Одноразовые ключи, выдача KZ+VK профилей, bench-эндпоинты.
- **iPhone/iOS:** отдельное направление. Передача лежит в
  `VPS-Control\iPhone\HANDOFF.md` и `HANDOFF-IPHONE-FULL.md`; iOS-разработчик —
  владелец сервера. В текущем Windows/Android cleanup iOS не менять.

Старый сервер `212.19.134.208`, старые Windows/Android-сборки и macOS-handoff
остаются только в `Context/HISTORY.md`. Актуальные профили, ключи и серверные
службы не переносились и не пересоздавались при очистке.

## Windows — эталон 2026.10.19.1

- EXE: `VPS-Control\Releases\2026.10.19.1\KZ-VPN.exe`, 270 848 байт.
- SHA256: `457A2B72071F0634845928AA4E78891457772D711C6BED9DE3594C1DF976A732`.
- Переключатель: **KZ слева** (обычный VPN), **VK справа** (VK-режим).
  Внутренняя семантика: index 0 = ordinary/KZ, index 1 = VK. В старых
  сборках подписи были перепутаны; это исправлено в
  `Apple/ModeSwitch.cs`.
- Ярлык владельца: `C:\Users\523ur\OneDrive\Desktop\KZ.lnk` → новый EXE,
  рабочая папка `VPS-Control`.
- Запущенный ранее `Builds\2026-10-19-new-server-v2\KZ-VPN.exe` может быть
  заблокирован до закрытия приложения. Принудительно VPN не останавливать.
- Offline/synthetic проверки: `Apple/Check.ps1`, 102 PASS. Живое
  переключение KZ/VK в этой сборке не выполнялось; это делает владелец.
- Сборка: `Apple/Build.ps1`; упаковка: `Apple/Build-Release.ps1` (версия
  `2026.10.19.1`). Runtime-файлы копируются из `Transport/bin` и
  `Transport/Diagnostic`.

## Android 0.1.7

- APK: `VPS-Control\Android\Releases\0.1.7\VK-Tunnel-0.1.7-arm64.apk`,
  16 131 092 байта.
- SHA256: `813B14621AABD041F36EDDD3AC48A32BECBD600D121DE939D3F9C511A4B52487`.
- versionName `0.1.7`, versionCode `8`, package `local.kzvk.android`.
- 0.1.6 остаётся в `Releases\0.1.6` как immutable-артефакт; 0.1.7 поставлена
  поверх неё с сохранением данных и профилей.
- KZ/VK-профили импортированы. Агент не включал VPN на телефоне. Владелец
  должен сам проверить KZ на Wi-Fi и VK на мобильной сети.
- Исходники: `Android/phone-app`, `Android/native`; development signing key:
  `Android/.private`. Android/Go toolchains восстановлены 19.10.2026:
  `Android/.tools`, `Transport/toolchain`, Go-модули в `Transport/cache/modules`.
  Сборка может работать offline. scrcpy 5.0.1/adb установлены отдельно для
  трансляции экрана; для самой сборки они не нужны.
- APK development-signed/debuggable; release signing не выдавать за готовый.
- Тестовая сборка: `Build.ps1 -AppId local.kzvk.android.test -Label "VK Tunnel Test"`,
  результат в `Android/.build/run-<ts>/VK-Tunnel-0.1.6-test-arm64.apk`.
  Основной 0.1.6 при этом не обновляется.

## Документы

- `Context/SERVER.md` — сервер `.251`, службы, порты, peers и ограничения.
- `Context/WINDOWS.md` — Windows reference, пути, сборка, проверки.
- `Context/ANDROID.md` — Android 0.1.6, профили, сборка и границы теста.
- `Context/DECISIONS.md` — принятые решения по режимам и очистке.
- `Context/HISTORY.md` — старый `.208`, старые сборки, macOS-handoff.
- `VPS-Control/iPhone/HANDOFF-IPHONE-FULL.md` — полная передача iOS.

## Обязательные границы

- Не останавливать, не переключать и не перезапускать VPN/Claude, пока идёт
  хотя бы один поток Claude. Не завершать чужие процессы.
- VPN на телефоне не включать и не проверять агенту; это делает владелец.
- Не публиковать UUID, private keys, cookies, `vk_call_url`, пароли и полные
  профили. Не копировать приватные профили в Git/отчёты.
- Не менять серверные службы, firewall, DNS, proxy, SSH/sudo policy без
  отдельного задания. Наличие SSH-доступа не является разрешением.
- Не перезаписывать существующие immutable Releases; текущая очистка удалила
  только старые артефакты по поручению владельца.
- Любая live-проверка отделяется от локальной сборки и offline QA.
