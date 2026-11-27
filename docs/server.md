# Сервер VPN — текущее состояние

Обновлено 19.10.2026. Рабочий сервер — `212.19.134.251`. Старый
`212.19.134.208` выведен из рабочей схемы; его история осталась только в
`HISTORY.md`. Наличие SSH-доступа не разрешает менять службы, firewall,
маршрутизацию, DNS, proxy или peers.

## Службы и порты

| Компонент | Unit | Порт |
|---|---|---|
| Обычный KZ VPN | `sing-box.service`, VLESS/TLS Reality | TCP 443 |
| VK relay | `kz-vk-relay.service`, `/opt/kz-vk-tunnel` | UDP 56001 |
| VK backend | `kz-vk-backend.service`, userspace WireGuard/sing-box | UDP 51888 |
| Сервис регистрации | `kzvk-enroll.service` (Python stdlib, 127.0.0.1:8099) | TCP 8443 через Caddy |

- `kzvk-enroll` публикуется Caddy как `https://kzvk.212-19-134-251.sslip.io:8443`
  (Let's Encrypt, `https_port 8443`); страница выдаёт одноразовый ключ, API
  принимает его вместе со ссылкой VK и добавляет устройство в KZ и VK.
- Код: `server/enrollment`; state `/var/lib/kzvk-enroll/state.json`,
  секрет `/etc/kzvk-enroll/admin.secret` (не публиковать), бэкапы
  `/var/backups/kzvk-enroll-*`. Активация перезапускает `sing-box.service`
  (1–3 с) и `kz-vk-backend`, сохраняя существующие users/peers.
- Код доступа владельца для страницы выдачи ключа — содержимое
  `/etc/kzvk-enroll/admin.secret` (48 hex, `600 root:root`). Читается только
  владельцем через SSH; в репозиторий, отчёты и чат не попадает. Порядок
  действий описан в `docs/android.md`.

- `kz-vk-backend.service` запускается с `LoadCredential` из
  `/etc/kz-vk-tunnel/backend.json`; `DynamicUser`, CPUQuota 50%,
  MemoryMax 256M.
- `kz-vk-relay.service` требует backend и запускает relay
  `-srtp -listen <server>:56001 -connect 127.0.0.1:51888`.
- VK backend/relay сейчас active, но **disabled at boot**. Включение
  autostart — отдельное действие, требующее разрешения владельца.
- Порты `443`, `56001`, `51888` защищены; не менять firewall/NAT/forwarding
  без согласованного задания.
- Обычный KZ VPN и VK делят VPS; не запускать тяжёлые speed/throughput тесты
  без необходимости.

## Peers

- Backend: `10.77.77.1/32`.
- Windows: `10.77.77.2/32`.
- Android: `10.77.77.3/32`.
- iPhone: `10.77.77.4/32` зарезервирован; iOS-разработчик — владелец сервера,
  он может добавить peer самостоятельно.
- MTU 1280, persistent keepalive 25. Peer'ы разных клиентов не смешивать.
- Публичный WireGuard-ключ сервера:
  `0hlUZGLUDvca6JVjj8OW0K9wnqkCzDNJA3x+nxyWvy4=` (публичный, не секрет).

## Выдача ключей

- Сервис: `kzvk-enroll.service`, Python stdlib, слушает 127.0.0.1:8099,
  публикуется через Caddy как HTTPS:8443.
- Ключ активации: `KZVK-XXXX-XXXX-XXXX`, хранится как sha256, одноразовый,
  TTL 24 ч; лимиты 10 активных ключей и 24 устройства; антиподбор 8 неудач
  за 300 с на IP.
- `admin.secret` — 48 hex, `600 root:root`, используется только владельцем
  для выдачи ключа; не печатать и не публиковать.
- Активация добавляет KZ-UUID в sing-box и peer WireGuard в backend, сохраняя
  существующие users/peers; перезапускает `sing-box.service` (1–3 с) и
  `kz-vk-backend`, а relay — если был активен.

### Подготовлено, но не развёрнуто

В `server/enrollment/kzvk_enroll.py` (закоммичено, в сервис **не выложено**)
потраченный ключ, предъявленный тем же `device_id`, повторно выдаёт те же
профили без переаллокации адреса и без перезапуска служб (`recovered: true`);
чужое устройство по-прежнему получает `key_already_used`. Тест
`test_retry_after_lost_answer_reissues_same_profiles` в `test_enroll.py`.
Развёртывание меняет работу `kzvk-enroll` и требует отдельного согласия
владельца. Пока правка не выложена, потерянный ответ на активации означает,
что нужен новый ключ.

## Профили и ключи

- Windows KZ: `C:\Users\523ur\VPS\Windows\kz-vps-client.json`; engine
  `C:\Users\523ur\VPS\Windows\sing-box\sing-box.exe`.
- Windows VK locator:
  `transport\Diagnostic\private-location.json`; private_root —
  защищённый пользовательский каталог, не релиз.
- Android KZ/VK-профили импортированы в приложение 0.1.7; исходные JSON
  остаются в защищённых каталогах.
- Серверный `vk_call_url`, UUID, private keys, cookies и пароли не
  публиковать и не копировать в MD/Git/отчёты. `vk_call_url` находится
  только в приватных профилях/исходниках.

## Оптимизация KZ-скорости (применено)

- Сервер: 1 vCPU, sing-box listening `0.0.0.0:443`, один inbound/вход.
- В серверный VLESS inbound добавлен `multiplex` (`enabled`, `padding`).
- Тюнинг sysctl: `somaxconn=65535`, `tcp_max_syn_backlog=8192`,
  `netdev_max_backlog=5000`, увеличены rmem/wmem, `tcp_fastopen=3`,
  `tcp_mtu_probing=1`, congestion control остаётся `cubic` (BBR недоступен).
- Backup конфига: `/var/backups/sing-box-*.json`, sysctl:
  `/etc/sysctl.d/99-vpn-speed.conf`.
- VK-службы (`kz-vk-relay`, `kz-vk-backend`) и регистрация не менялись.
- Поведение registered devices сохранено; sing-box перезапущен, service active.

## Проверки

- Windows KZ и VK ранее проверены владельцем; Windows 2026.10.19.1 прошёл
  102 offline/synthetic проверки, но live-переключение в этой сборке не
  выполнялось.
- Android 0.1.7 установлен поверх 0.1.6, профили сохранились; живой тест
  KZ/VK на телефоне ещё выполняет владелец.
- Серверные службы после перехода на `.251` были active; autostart пока
  выключен. Не считать наличие active-статуса доказательством выживания
  после reboot.

## История

Старый `.208` (UniHost VM681/vm7776) больше не рабочий. Его профили, старые
release-артефакты и macOS-handoff удалены 19.10.2026; не использовать их для
новых подключений. Восстановление старых peers/портов не требуется.

## Запреты

- Не останавливать и не перезапускать службы, не менять UFW/NAT/DNS/proxy,
  не создавать новых VK-звонков и не обходить CAPTCHA без задания.
- Не менять SSH/sudo policy и ACL; пароль вводит владелец в штатной форме.
- Не переносить приватные профили в проект/Git и не печатать их содержимое.


## Второй сервер для APK/тестов (TecnoServer)

См. [docs/tecno-server.md](docs/tecno-server.md).
