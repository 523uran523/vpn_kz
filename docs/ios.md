# iOS-клиент — эскиз

iOS-клиент лежит в `ios/` (XcodeGen-проект, Swift + Go through c-archive bridge).
Это эскиз VK Tunnel, повторяющий Android-поведение: два режима (VK и KZ),
переключатель, авто-режим по Wi-Fi, загрузка конфигов, логи.

- Сборка выполняется на MacBook в Xcode; проект генерируется через
  `ios/project.yml`.
- Статическая библиотека Go-ядра собирается из `android/native` (общий
  код; на iOS требуются порты из TODO `darwin-on-mac`).
- Bundle id: `local.kzvk.ios` и `local.kzvk.ios.tunnel`; app group
  `group.local.kzvk.ios`; нужен платный Apple Developer для NetworkExtension.
- Секреты: приватные ключи и профили хранятся в шифрованном виде
  (`ProfileStore`); в репозиторий и отчёты не попадают.
- Документ полной передачи: `ios/HANDOFF.md` и `ios/HANDOFF-IPHONE-FULL.md`.
- VPN на iPhone (как и на любом телефоне) включает и проверяет только владелец.
