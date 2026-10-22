# VK Tunnel для iPhone — полная инструкция для разработчика

Дата: 2026-10-19  
Адресат: разработчик iOS-приложения. Сервер принадлежит ему, поэтому он может
самостоятельно читать серверные конфиги, добавлять iPhone-peer и проверять
сервисы. Приватные ключи других клиентов и личный SSH-ключ владельца ему не
нужны и передаваться не должны.

Краткая архитектура остаётся в `HANDOFF.md`; этот файл — полное задание на
iOS-клиент, конфиги, серверный enrollment, сборку и проверку.

## 1. Цель

Повторить на iPhone поведение Android-приложения `local.kzvk.android` 0.1.6:

- два режима: **Казахстан** (VLESS Reality через sing-box) и **VK** (userspace
  WireGuard через VK-звонок и TURN-relay);
- кнопка включения/выключения туннеля;
- переключатель режимов и авто-режим: Wi-Fi → Казахстан, мобильная сеть → VK;
- импорт JSON-профилей через файлы;
- локальные логи без секретов.

Windows-клиент уже полностью работает на новом сервере. Android-профили
импортированы в приложение 0.1.6; проверку подключения выполняет владелец.
iOS-приложение пока является эскизом: UI и хранение профилей готовы, Go-ядро
на Darwin — заглушки.

## 2. Что уже есть в iOS-проекте

Путь: `VPS-Control/iPhone`.

- `project.yml` — XcodeGen, две цели:
  - приложение `local.kzvk.ios`;
  - расширение `local.kzvk.ios.tunnel`;
  - app group `group.local.kzvk.ios`;
  - минимум iOS 15.0.
- `Sources/App` — UIKit-интерфейс: главный экран, кнопка питания, переключатель
  VK/Казахстан, настройки, импорт, авто-режим, логи.
- `Sources/Shared/ProfileStore.swift` — AES-GCM-хранилище профилей и identity в
  app group; `public-key.txt` публикуется в Documents.
- `Sources/Shared/VKCore.swift` — Swift-обёртка C-экспортов Go.
- `Sources/Tunnel/PacketTunnelProvider.swift` — `NEPacketTunnelProvider`:
  старт/стоп, авто-переключение, статус.
- `Sources/Shared/TunnelMode.swift` — режимы `.vk` и `.kz`.
- `Resources/` — Info.plist, entitlements с NetworkExtension и app group.
- `Sources/Shared/VKCore-Bridging-Header.h` — заголовок для `libvkcore.a`.
- `VPS-Control/Android/native/exports_apple.go` — C-экспорты.
- `VPS-Control/Android/native/runtime_apple.go` — заглушка VK-ядра.
- `VPS-Control/Android/native/kz_apple.go` — заглушка KZ-ядра.

### Текущие проблемы, которые обязательно исправить

1. `runtime_apple.go`: `startTunnelIos()` возвращает `1`; `stopTunnelIos()` и
   `tunnelStatusIos()` — заглушки.
2. `kz_apple.go`: `validateKZ()` всегда возвращает ошибку
   `kz: not implemented on darwin yet`.
3. `PacketTunnelProvider.swift` жёстко задаёт для VK адрес `10.77.77.2` и MTU
   `1500`, не задаёт DNS для VK. Для iPhone нужно брать адрес/DNS/MTU из
   профиля; для VK это `.4/32`, DNS `1.1.1.1`, `1.0.0.1`, MTU `1280`.
4. `PacketTunnelProvider.swift` при `switchMode()` меняет ядро, но не вызывает
   `setTunnelNetworkSettings()` заново. При переходе KZ ↔ VK нужно обновлять
   адрес, DNS, маршруты и MTU.
5. `VKCore.start()` передаёт ядру только JSON и режим. Для iOS нужен мост
   пакетного потока `NEPacketTunnelProvider.packetFlow` ↔ Go-ядро; текущий
   вызов `KZStartIos(raw, mode)` без packet flow недостаточен.
6. `KZValidateKZ()` пока не умеет проверять sing-box-конфиг; это нужно
   реализовать до запуска KZ.

## 3. Сервер

| Параметр | Значение |
|---|---|
| Сервер | `212.19.134.251` |
| Доступ | root; у разработчика свой доступ, личный ключ владельца не нужен |
| KZ-конфиг | `/etc/sing-box/config.json` |
| KZ-сервис | `sing-box.service` |
| VK backend | `/etc/kz-vk-tunnel/backend.json` |
| VK backend service | `kz-vk-backend.service` |
| VK relay service | `kz-vk-relay.service` |
| VK endpoint | `212.19.134.251:56001/udp` |
| Backend WG | `127.0.0.1:51888/udp`, снаружи закрыт |
| Staging | `/var/lib/kz-vk-staging` |
| Backups | `/var/backups` |
| Публичный ключ сервера | `0hlUZGLUDvca6JVjj8OW0K9wnqkCzDNJA3x+nxyWvy4=` |
| Существующие peer | `.1` backend, `.2` Windows, `.3` Android |
| Новый iPhone peer | `.4/32`; проверить, что адрес свободен |
| DNS | `1.1.1.1`, `1.0.0.1` |
| MTU VK | `1280` |
| Keepalive | `25` |

Старый сервер `212.19.134.208` остаётся нетронутым fallback и в новой схеме не
используется. Обычный KZ-трафик и порты `443/tcp`, `56001/udp`, `51888/udp`
защищены; менять firewall и маршрутизацию без отдельной задачи нельзя.

`kz-vk-backend.service` и `kz-vk-relay.service` сейчас `active`, но
`disabled` at boot. После успешной проверки их можно включить:

```bash
systemctl enable kz-vk-backend.service kz-vk-relay.service
```

До этого после перезагрузки сервера VK-режим не поднимется.

### Где брать секреты

В этом документе намеренно нет `vk_call_url`, UUID и приватных ключей. Это не
ограничение для владельца сервера: он может прочитать их в исходных файлах и на
сервере. Документ должен оставаться безопасным для хранения в проекте.

- `vk_call_url` — в
  `C:\Users\523ur\AppData\Local\KzVpnControl\NewServer-2026-10-19\android-vk-profile.json`
  и в `C:\Users\523ur\Downloads\Конфиги ВПН\NEW-VK-212.19.134.251.json`.
- KZ UUID, Reality-параметры — в
  `...\NewServer-2026-10-19\android-kz-profile.json` и
  `/etc/sing-box/config.json`.
- Параметры VK backend, публичные ключи peer — в
  `/etc/kz-vk-tunnel/backend.json`.
- Приватные ключи Windows/Android iPhone-приложению не нужны; не копировать их
  в проект, IPA, логи или этот документ.

## 4. Режим «Казахстан»

KZ-профиль — обычный полный sing-box JSON с VLESS Reality. Это не
`.mobileconfig`; iPhone-клиент должен быть приложением с
`NEPacketTunnelProvider` и sing-box/libbox.

Источники профиля:

- `...\NewServer-2026-10-19\android-kz-profile.json`;
- `...\Downloads\Конфиги ВПН\NEW-KZ-212.19.134.251.json`
  (SHA256 `0819916F64F4B1537C9974E788FF34BB9F46C2ED10C7FCED7D093A8C10BF3378`);
- `/etc/sing-box/config.json` на сервере.

KZ-профиль можно использовать на iPhone без нового WireGuard-peer. Для теста
допустимо оставить тот же UUID, что на Android. Отдельный UUID нужен только для
раздельного учёта; его добавление затрагивает обычный `sing-box.service`,
поэтому делать это без backup и вне окна проверки не рекомендуется.

Требования:

- `ProfileStore.detectMode()` определяет KZ по `outbounds`, `server` или
  `type == "vless"`.
- `KZValidateKZ()` должен реально проверять JSON и запускать sing-box check /
  libbox-валидацию. Сейчас там заглушка.
- В туннеле KZ использовать настройки из профиля. Текущий эскиз задаёт
  `172.19.0.1`, DNS `172.19.0.2`, MTU `1500`; сверить с фактическим профилем,
  не хардкодить вслепую.
- На iOS нельзя открывать `/dev/utun`; sing-box должен работать через
  packet-flow адаптер `NEPacketTunnelProvider` (libbox или собственный
  `tun.Device`).
- При включённом KZ iPhone не должен использовать VK-peer `.4`; `.4` — только
  для VK.

## 5. Режим VK

VK-режим — userspace WireGuard до `212.19.134.251:56001` плюс TURN-прокси через
VK-звонок. Android-профиль с адресом `.3` для iPhone не подходит: нужен новый
X25519 identity и peer `.4`.

### 5.1. Схема профиля

Импортируемый файл:

```json
{
  "version": 1,
  "server": "212.19.134.251:56001",
  "vk_call_url": "<VK_CALL_URL_ИЗ_android-vk-profile.json>",
  "peer_public_key": "0hlUZGLUDvca6JVjj8OW0K9wnqkCzDNJA3x+nxyWvy4=",
  "address": "10.77.77.4/32",
  "dns": ["1.1.1.1", "1.0.0.1"],
  "mtu": 1280
}
```

`private_key` в файл не добавлять. `ProfileStore.preparedProfile()` подставит
приватный ключ iPhone из зашифрованной identity перед валидацией и запуском.
Если во входном профиле уже есть `private_key`, лучше отклонить его или
игнорировать: иначе можно случайно использовать чужой ключ.

Правила `parseProfile()` в `VPS-Control/Android/native/profile.go`:

- `version` строго `1`;
- `mtu` строго `1280`;
- `server` — публичный IPv4 и порт;
- `vk_call_url` — HTTPS `vk.ru/call/join/...` без query/fragment/userinfo;
- `peer_public_key` — base64 ровно 32 байта;
- `private_key` — base64 ровно 32 байта (появляется после injection);
- `address` — `10.77.77.2/32` … `10.77.77.254/32`;
- `dns` — один или два публичных IPv4.

`KZValidate` вызывать только после `preparedProfile()`, иначе профиль без
`private_key` не пройдёт проверку.

### 5.2. Identity iPhone

1. На iPhone один раз вызвать `KZGenerate()`.
2. Приложение сохраняет `private_key` в зашифрованном `identity.encrypted` в
   app group, а `public_key` пишет в `Documents/public-key.txt`.
3. Передать public key на сервер и добавить peer `.4/32`.
4. Не переустанавливать приложение без необходимости: при потере identity
   старый peer `.4` перестанет работать. Нужен новый public key и замена peer.

### 5.3. Enrollment на сервере

Разработчик может выполнить это сам, сервер его. Обязательные условия:

1. Сделать backup:
   ```bash
   cp /etc/kz-vk-tunnel/backend.json \
      /var/backups/kz-vk-backend-$(date +%Y%m%d-%H%M%S).json
   ```
2. Добавить в WireGuard-endpoint backend новый peer:
   - `public_key` — public key iPhone;
   - `allowed_ips` — `10.77.77.4/32`;
   - `persistent_keepalive_interval` — `25`.
3. Не удалять и не менять peer `.2`/`.3`.
4. Проверить конфиг и перезапустить только VK-сервисы:
   ```bash
   systemctl restart kz-vk-backend.service
   systemctl restart kz-vk-relay.service
   systemctl is-active kz-vk-backend.service kz-vk-relay.service
   ```
5. Обычный `sing-box.service` не перезапускать.
6. Проверить, что backend поднялся, relay слушает `56001/udp`, KZ для
   Windows/Android не затронут.

В `VPS-Control/Android/Server-Enroll-Phone.py` и
`Server-Enroll-Phone-Checks.py` уже есть логика backup/append/synthetic checks
для Android. Их можно взять как основу, заменив identity и адрес на iPhone
`.4`. Не запускать Android-скрипт вслепую: он может быть привязан к `.3`.

## 6. Что реализовать в iOS-коде

### 6.1. Мост packetFlow ↔ Go

На iOS нет доступного `/dev/utun`. `NEPacketTunnelProvider` выдаёт пакеты через
`packetFlow.readPackets` / `writePackets`. Нужно одно из двух:

- использовать WireGuardKit для VK и libbox/sing-box для KZ, а Go-код оставить
  для генерации ключей и совместимой валидации;
- либо расширить C-интерфейс Go: передавать в ядро callbacks/ring buffer для
  чтения и записи IP-пакетов, а в Swift поднять два насоса:
  `packetFlow → ядро` и `ядро → packetFlow`.

Нельзя просто вызвать `KZStartIos(raw, mode)` и считать, что туннель заработал:
сейчас ядро не получает пакетный поток.

Требования к мосту:

- учитывать MTU `1280` для VK;
- не блокировать поток расширения;
- корректно останавливать насосы при `stopTunnel`;
- не писать пакеты и ключи в логи;
- при переключении режима сначала остановить старое ядро, затем обновить
  `NEPacketTunnelNetworkSettings`, затем запустить новое.

### 6.2. `runtime_apple.go`

Портировать `runtime.go`:

- userspace WireGuard (`golang.zx2c4.com/wireguard`) поверх packet-flow;
- turn-proxy и VK transport без Android-зависимостей;
- статус `publicStatus` с `state`, `rx_bytes`, `tx_bytes`,
  `handshake_age_seconds`;
- `stopTunnelIos()` должен реально останавливать горутины и закрывать
  соединения;
- `startTunnelIos()` возвращает `0` только после успешного запуска.

### 6.3. `kz_apple.go`

Портировать `kz.go` / подключить sing-box libbox:

- убрать зависимость от unix-fd;
- принимать пакеты из `NEPacketTunnelProvider`;
- реализовать `validateKZ()` через sing-box check или libbox;
- обеспечить корректный stop и статус;
- проверить сборку sing-box под `GOOS=ios`, `CGO_ENABLED=1`.

### 6.4. `PacketTunnelProvider.swift`

Исправить:

- `tunnelNetworkSettings(for:)` должен брать IPv4-адрес, DNS и MTU из
  подготовленного профиля;
- для VK: адрес `10.77.77.4`, DNS `1.1.1.1`, `1.0.0.1`, MTU `1280`;
- для KZ: значения из sing-box-профиля;
- `switchMode()` должен вызывать `setTunnelNetworkSettings()` для нового режима;
- `startTunnel()` должен передать packet flow в ядро, а не только JSON;
- при ошибке ядра обязательно вызывать `completionHandler` с ошибкой и
  останавливать частично запущенные насосы;
- `handleAppMessage` не должен возвращать секреты.

### 6.5. `ProfileStore.swift`

Уже реализовано:

- определение режима по JSON;
- AES-GCM;
- app group;
- генерация identity;
- подстановка `private_key` в VK-профиль;
- `public-key.txt`.

Проверить:

- импорт не должен принимать профиль с чужим `private_key`;
- `public-key.txt` не должен попадать в логи;
- при удалении профиля не удалять identity без явного действия;
- file protection `complete` сохраняется.

## 7. Сборка на Mac

Нужно:

- macOS с Xcode;
- XcodeGen;
- Go;
- платный Apple Developer Account: без него NetworkExtension не подписать;
- реальный iPhone; симулятор для туннеля ненадёжен.

Шаги:

1. Скопировать на Mac весь `VPS-Control`, не только `iPhone`.
2. Собрать Go-ядро из `VPS-Control/Android/native`:
   ```bash
   CGO_ENABLED=1 GOOS=ios GOARCH=arm64 \
     go build -buildmode=c-archive \
     -o ../../iPhone/Bridge/libvkcore.a .
   ```
   Для симулятора при необходимости собрать отдельно с SDK
   `iphonesimulator` и объединить `lipo`; начинать лучше с устройства.
3. Сгенерировать проект:
   ```bash
   cd VPS-Control/iPhone
   xcodegen generate
   open VKTunnel.xcodeproj
   ```
4. В Xcode для обеих целей выбрать Development Team, проверить bundle id:
   `local.kzvk.ios` и `local.kzvk.ios.tunnel`.
5. Проверить entitlements: NetworkExtension `packet-tunnel-provider`, app group
   `group.local.kzvk.ios`.
6. Подключить iPhone, собрать и установить.
7. Если используется libbox, добавить его сборку/зависимость и проверить
   лицензирование и размер бинарника.

## 8. Проверка

### KZ

1. Импортировать `NEW-KZ-212.19.134.251.json` через Files → VK Tunnel.
2. Убедиться, что профиль определился как «Казахстан».
3. Включить KZ на Wi-Fi.
4. Проверить, что туннель поднялся, DNS работает, обычные сайты открываются.
5. Проверить, что Windows/Android KZ не сломались.

### VK

1. Сгенерировать identity, забрать public key.
2. Добавить peer `.4/32` на сервер, перезапустить только VK-сервисы.
3. Импортировать VK-профиль с адресом `.4`.
4. Включить VK на мобильной сети.
5. Проверить handshake, `rx/tx`, доступ в сеть и логи backend.
6. Убедиться, что в логах нет invite, ключей и payload.

### Авто-режим

1. Включить авто-режим.
2. Переключиться Wi-Fi ↔ мобильная сеть.
3. Убедиться, что режим меняется, network settings обновляются, туннель не
   зависает.
4. Проверить, что при отсутствии профиля для нужного режима приложение не
   падает и показывает ошибку.

### Негативные проверки

- профиль без `vk_call_url` не должен определяться как VK;
- VK-профиль с `.3` должен быть отклонён или явно предупреждён;
- отсутствующий peer `.4` даёт понятную ошибку;
- неверный `peer_public_key`/`private_key` не проходит валидацию;
- остановка туннеля освобождает ресурсы;
- повторный запуск после stop работает.

## 9. Безопасность и границы

- Не коммитить профили, `vk_call_url`, UUID, публичные ключи клиентов и логи в
  публичный Git.
- Не встраивать `vk_call_url`, private key или серверные credentials в IPA.
- Не логировать содержимое профилей и ключей.
- Не менять peer `.2`/`.3` и обычный KZ.
- Не перезапускать `sing-box.service` ради VK-peer.
- Не создавать новые VK-звонки и не обходить CAPTCHA; новый invite — только
  через владельца.
- Не менять firewall, DNS, proxy и маршрутизацию сервера без отдельной задачи.
- Финальную проверку на телефоне владельца выполнять с его участием; не
  включать VPN на чужом телефоне удалённо.
- Сервер принадлежит разработчику, но это не отменяет backup, проверку
  конфигов и запрет на публикацию секретов.

## 10. Чек-лист передачи

- [ ] Разработчик получил `VPS-Control` и этот файл.
- [ ] Есть root-доступ к `212.19.134.251`.
- [ ] Есть `android-kz-profile.json` / `NEW-KZ-212.19.134.251.json`.
- [ ] Есть `android-vk-profile.json` как источник `vk_call_url`.
- [ ] Сгенерирован iPhone public key.
- [ ] На сервере добавлен peer `10.77.77.4/32`.
- [ ] VK backend/relay перезапущены, `.2`/`.3` не изменены.
- [ ] `KZValidateKZ` реализован.
- [ ] `runtime_apple.go` реализован, `KZStartIos` получает packet flow.
- [ ] `PacketTunnelProvider` использует `.4`, DNS и MTU `1280`.
- [ ] `switchMode` обновляет network settings.
- [ ] Приложение собрано и подписано на реальном iPhone.
- [ ] KZ, VK и авто-режим проверены.
- [ ] После успешной проверки VK-сервисы включены в autostart.
- [ ] Секреты не попали в Git, IPA и логи.

## 11. Карта файлов

- `VPS-Control/iPhone/project.yml`
- `VPS-Control/iPhone/README.md`
- `VPS-Control/iPhone/HANDOFF.md`
- `VPS-Control/iPhone/HANDOFF-IPHONE-FULL.md` — этот файл
- `VPS-Control/iPhone/Sources/Tunnel/PacketTunnelProvider.swift`
- `VPS-Control/iPhone/Sources/Shared/ProfileStore.swift`
- `VPS-Control/iPhone/Sources/Shared/VKCore.swift`
- `VPS-Control/iPhone/Sources/Shared/TunnelMode.swift`
- `VPS-Control/iPhone/Resources/App.entitlements`
- `VPS-Control/iPhone/Resources/Tunnel.entitlements`
- `VPS-Control/Android/native/profile.go`
- `VPS-Control/Android/native/exports_apple.go`
- `VPS-Control/Android/native/runtime_apple.go`
- `VPS-Control/Android/native/kz_apple.go`
- `VPS-Control/Android/Server-Enroll-Phone.py`
- `VPS-Control/Android/Server-Enroll-Phone-Checks.py`
- `C:\Users\523ur\AppData\Local\KzVpnControl\NewServer-2026-10-19\android-kz-profile.json`
- `C:\Users\523ur\AppData\Local\KzVpnControl\NewServer-2026-10-19\android-vk-profile.json`
- `C:\Users\523ur\Downloads\Конфиги ВПН\NEW-KZ-212.19.134.251.json`
- `C:\Users\523ur\Downloads\Конфиги ВПН\NEW-VK-212.19.134.251.json`

## 12. Итог

Разработчику нужны: серверный доступ, KZ-профиль, VK-профиль как источник
invite, новый iPhone identity и peer `.4`. После этого он сам добавляет peer,
собирает iOS-клиент, проверяет оба режима и при успехе включает VK-сервисы в
автозапуск. Приватные ключи Windows/Android и ключ владельца для этого не
требуются.
