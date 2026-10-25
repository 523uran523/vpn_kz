# VK Tunnel для iPhone — краткое описание для разработчика

> Полная инструкция: `HANDOFF-IPHONE-FULL.md`. Для разработчика, которому
> принадлежит сервер, она заменяет ограничение «сервер меняет только владелец»:
> peer можно добавить самостоятельно после backup и проверки.

Личный проект владельца. iOS-версия повторяет Android-приложение (`VPS-Control/Android/phone-app`)
и Windows-клиент (`VPS-Control/Apple`): два режима — **VK** (трафик через VK-звонок и
TURN-relay) и **Казахстан** (VLESS Reality через sing-box), переключатель режимов,
авто-выбор режима по Wi-Fi/мобильной сети, загрузка конфигов и локальные логи.

Сейчас это **рабочий эскиз**: интерфейс и структура готовы, Go-ядро на iOS
ещё не портировано (заглушки). Сборка и запуск — только на Mac с Xcode.

## Структура проекта

```
VPS-Control/iPhone/
  project.yml                  проект XcodeGen, две цели
  Resources/                   Info.plist и entitlements (NetworkExtension, app group)
  Sources/App/                 приложение: UI и управление
    AppDelegate.swift          старт, слияние логов расширения
    MainViewController.swift   главный экран: кнопка питания, статус, трафик, режим
    SettingsViewController.swift  настройки: загрузка конфигов, авто-режим, логи
    PowerButtonView.swift      кнопка питания (CAShapeLayer-подобная отрисовка)
    ModeSwitchView.swift       переключатель VK / Казахстан
    MiniToggleView.swift       тумблер авто-режима
    SettingsRowView.swift      строка карточки настроек
    Theme.swift, Animator.swift  цвета и анимации
    TunnelController.swift     NETunnelProviderManager, статусы, авто-режим
  Sources/Tunnel/
    PacketTunnelProvider.swift расширение туннеля: старт/стоп ядра, авто-переключение
  Sources/Shared/              общий код обеих целей
    VKCore.swift               Swift-обёртка C-экспортов Go
    ProfileStore.swift         профили и identity (AES-GCM, app group)
    LogStore.swift             логи по дням, автоочистка, лимит 512 КБ
    TunnelMode.swift           режим .vk / .kz
    VKCore-Bridging-Header.h   подключает libvkcore.h
  Bridge/                      сюда кладётся libvkcore.a (+ libvkcore.h) с Mac
```

Идентификаторы: приложение `local.kzvk.ios`, расширение `local.kzvk.ios.tunnel`,
app group `group.local.kzvk.ios`, минимум iOS 15.

## Как устроено

- **UI** — UIKit без storyboard. Главный экран: большая кнопка питания, статус,
  текущая скорость, снизу переключатель VK/Казахстан (при включённом авто-режиме
  скрыт, вместо него подсказка). Настройки открываются шестерёнкой: импорт JSON,
  тумблер авто-режима, папка логов.
- **Профили** — JSON импортируется через `UIDocumentPickerViewController`
  (файлы кладутся в «На iPhone → VK Tunnel»). Режим определяется по содержимому:
  `vk_call_url` → VK, `outbounds`/`server` → Казахстан. Файлы шифруются
  AES-GCM (CryptoKit) в контейнере app group; ключ — `storage.key` с
  file protection.
- **Identity** — создаётся один раз Go-ядром (`KZGenerate`), хранится
  зашифрованной; `public-key.txt` кладётся в Documents (виден в «Файлах»).
  Для VK-режима приватный ключ добавляется в профиль перед запуском, как на
  Android. **Новый публичный ключ должен быть добавлен пиром на сервере** —
  без этого VK не подключится.
- **Туннель** — расширение `NEPacketTunnelProvider`. Получает режим из
  `providerConfiguration["mode"]`, читает профиль из app group, проверяет его
  и запускает Go-ядро. Статус и трафик отдаются приложению через
  `sendProviderMessage`.
- **Авто-режим** — Wi-Fi → Казахстан, мобильная сеть → VK. Пока туннель
  выключен, режим выбирает приложение; при включённом туннеле переключает
  расширение по `NWPathMonitor` (как на Android).
- **Логи** — `Documents/logs/vktunnel-ГГГГ-ММ-ДД.log`, расширение пишет в
  общий контейнер, приложение сливает их при старте. Логи видны через «Файлы».

## Go-ядро

Исходники (общие с Android): `VPS-Control/Android/native`:
`profile.go` (профиль, генерация ключей), `exports_apple.go` (C-экспорты),
`runtime_apple.go` и `kz_apple.go` (заглушки, здесь и предстоит работа).
Собирается на Mac в статическую библиотеку:

```
cd VPS-Control/Android/native
CGO_ENABLED=1 GOOS=ios GOARCH=arm64 \
  go build -buildmode=c-archive -o ../../iPhone/Bridge/libvkcore.a .
```

Экспорты: `KZGenerate`, `KZValidate`, `KZValidateKZ`, `KZStartIos`, `KZStop`,
`KZStatus`, `KZFree`.

## Что осталось сделать (главное)

1. Портировать `runtime_apple.go`: userspace WireGuard и VK turn-proxy поверх
   пакетного потока `NEPacketTunnelProvider` (на iOS нет `/dev/utun`; образец —
   WireGuardKit: `packetFlow.readPackets` / `writePackets`).
2. Портировать `kz_apple.go`: sing-box VLESS Reality под iOS (без unix-fd).
3. Заменить заглушку в `PacketTunnelProvider.swift`, помеченную
   `TODO(darwin-on-mac)`, на мост «packetFlow → Go-ядро».
4. Собрать проект: `xcodegen generate`, выбрать команду подписи (нужен платный
   Apple Developer — NetworkExtension иначе не подписать).
5. Проверить на живом iPhone: оба режима, авто-переключение, импорт конфигов,
   запись логов. На симуляторе туннель может не работать.

## Границы

- Профили, ключи и invite-ссылки VK — секреты: не публиковать, не передавать
  третьим лицам, не добавлять в Git.
- Новые VK-звонки не создавать; CAPTCHA не обходить.
- Сервер (пиры, relay, порты) меняет только владелец по отдельному заданию.
  Если сервер принадлежит разработчику, он может добавить iPhone-peer сам:
  backup, peer `10.77.77.4/32`, проверка, перезапуск только VK-сервисов.
- Идентификатор устройства на сервере: телефон — `10.77.77.3/32`, Windows
  `10.77.77.2/32`; для iPhone нужен новый peer `.4/32`.
