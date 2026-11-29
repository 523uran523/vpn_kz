# Архитектура VPN (KZ и VK)

Личный проект: сервер в Казахстане (`212.19.134.251`) и четыре клиента —
Windows, Android, iOS и macOS. Секреты, UUID, `vk_call_url`, профили и ключи
в этот документ не включаются.

## Компоненты

- `server/enrollment` — Python-сервис регистрации устройств (`kzvk-enroll`);
  добавляет KZ/VK-данные на сервер.
- `server/vk-backend` — staging/install скрипты VK-backend (userspace
  WireGuard + TURN).
- `transport/upstream` — модифицированный GPL-3.0 Go-транспорт, общий для
  Windows, macOS и Android/iOS bridge (`libkzvk.so` / `libvkcore.a`).
- `windows`, `android`, `ios`, `macos` — клиентские приложения с единым
  интерфейсом `KZ VPN`.

## Режимы

### Обычный KZ VPN

- Протокол: VLESS/TLS Reality через `sing-box` 1.14+.
- Порт сервера: TCP 443.
- Трафик клиентов идёт напрямую к серверу, там маршрутизация выходит в интернет.
- Для совместимости с `sing-box` 1.14+ клиенты автоматически удаляют устаревшие
  поля `dns_mode`/`dns_address` из `tun` inbound, гарантируют удалённый DoH DNS
  (`1.1.1.1:443`) и правила маршрута `sniff` + `hijack-dns`.
- Ключ активации устройства создаётся сервисом регистрации; сервер добавляет
  новый KZ UUID в `/etc/sing-box/config.json`, сохраняя старые.

### VK-туннель (экспериментальный)

- Клиент использует userspace WireGuard поверх TURN-relay VK-звонка.
- Серверные порты: UDP 56001 (relay), UDP 51888 (backend).
- Подсеть: сервер `10.77.77.1/32`, Windows `.2`, Android `.3`, iPhone `.4`.
- MTU 1280, persistent keepalive 25.
- VK backend и relay сейчас active, но disabled at boot; включение автостарта —
  отдельное действие.

## Потоки

```
Client app
  -> KZ: sing-box (VLESS Reality) -> server .251:443 -> internet
  -> VK: local userspace WireGuard -> TURN relay .251:56001 -> backend .251:51888 -> server -> internet
Registration: client activation key -> kzvk-enroll HTTPS:8443 -> Caddy -> 127.0.0.1:8099
```

## Ключи и их генерация

### Reality (KZ, X25519)

- Сервер и клиент используют пару X25519 для VLESS Reality. Публичный ключ
  Reality обычно хранится в клиентском KZ-профиле (безопасно публиковать
  public key); приватный остаётся на сервере.
- Профиль KZ на клиенте содержит endpoint/UUID/Reality public key; UUID
  устройства не публикуют.

### WireGuard (VK, X25519)

- Каждый клиент генерирует свою пару X25519; публичный ключ отправляется на
  сервер при активации и добавляется как отдельный peer в
  `/etc/kz-vk-tunnel/backend.json`.
- Серверный публичный ключ известен клиентам
  (`0hlUZGLUDvca6JVjj8OW0K9wnqkCzDNJA3x+nxyWvy4=` — публичный, не секрет).
- Приватный ключ клиента хранится в защищённом хранилище ОС и не копируется
  в релиз.

### Ключ активации устройства

- Формат `KZVK-XXXX-XXXX-XXXX`; генерируется сервисом регистрации.
- Хранится на сервере как sha256, одноразовый, TTL 24 часа.
- Лимиты: 10 активных ключей и 24 устройства; антиподбор 8 неудач/300 с на IP.
- `admin.secret` (`/etc/kzvk-enroll/admin.secret`, 48 hex, `600 root:root`)
  нужен только для выдачи ключей; его содержимое не печатать.

## Что одноразовое, что постоянное

- Одноразовое: ключ активации `KZVK-...`, TLS/ветки сессии TURN, временные
  P2P-учётные данные.
- Постоянное: пары X25519 Reality/WireGuard, UUID KZ-пира, адрес `10.77.77.x`,
  профиль клиента. Восстановление создаёт новые peers, но старые остаются.
- VK peer при активации получает свободный адрес, обычно с `10.77.77.4`.

## Хранение на клиентах

- Windows KZ: `C:\Users\523ur\VPS\Windows\kz-vps-client.json`;
  engine `C:\Users\523ur\VPS\Windows\sing-box\sing-box.exe`.
- Windows VK locator: `transport\Diagnostic\private-location.json` + защищённый
  private_root вне релиза.
- Android: профили шифруются в AndroidKeyStore, `no_backup`; identity и профиль
  хранятся как `identity.encrypted`, `profile.encrypted`.
- iOS: шифрованные AES-GCM профили через `ProfileStore` (App Group, защита
  `completeUntilFirstUserAuthentication`).
- macOS: `~/Library/Application Support/KZVPN/` (`config.json`, `vk-profile.json`)
  и `UserDefaults` приложения `KZ VPN.app`.

## Секреты и границы

- Не публиковать: UUID, private keys, cookies, `vk_call_url`, пароли, профили,
  `admin.secret`.
- `vk_call_url` и приватные профили живут только в private storage и не
  копируются в Git/отчёты.
- На сервере не перезапускать службы, не менять firewall/DNS/proxy без задания.

## Документы

- `docs/server.md` — службы, peers, выдача ключей.
- `docs/windows.md` — Windows-клиент.
- `docs/android.md` — Android-клиент.
- `docs/ios.md` — iOS-клиент.
- `docs/macos.md` — macOS-клиент и CLI-обёртка.
- `docs/decisions.md`, `docs/roadmap.md`, `docs/history.md`.
