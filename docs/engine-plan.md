# План: свой VPN-движок вместо sing-box на сервере и клиентах

Создан 25.10.2026 после обсуждения «переписать ли sing-box на свой движок».
Секреты, UUID, профили, `vk_call_url`, ключи в этот документ не включаются.
Цель — зафиксировать оценку и очередность, а не принять идею «написать с нуля
везде, где используется чужой код».

## 1. Вывод в одну строку

1. Быстро и безопасно своя реализация нужна только relay-части VK-пути, и то
   потому, что её исходник уже у нас в `transport/upstream`.
2. Целиком переписывать `sing-box` на Windows/Android/macOS нет смысла:
   TUN, routing, DNS, DPI-устойчивость — месяцы работ ради ломанной совместимости.
3. Полезная крупная цель — единый серверный Go-движок, объединяющий VLESS
   Reality на 443 и userspace WireGuard на 51888 (VK backend). Тогда `.251`
   независим от `sing-box`, клиенты остаются совместимыми с текущими профилями.
4. Клиентов стоит переписывать только при публикации iOS-приложения в App Store
   из-за GPL-3.0.
5. Библиотеки `pion/turn`, `pion/stun`, `utls`, `wireguard-go` не переписывать:
   зрелые, переписывать их = десятки месяцев без выигрыша.

## 2. Текущее покрытие зависимостей

| Компонент | Сейчас | Владелец |
|---|---|---|
| Сервер KZ (VLESS Reality inbound) | `sing-box` 1.14.1 | чужой бинарь |
| Сервер VK backend (WireGuard endpoint) | `sing-box` userspace | чужой бинарь |
| VK relay (SRTP) | `anton48/vk-turn-proxy` srtp-build440 | чужой release |
| Windows-клиент | внешний `sing-box.exe` | чужой бинарь |
| Android-клиент | `sing-box` Go-библиотекой (`android/native/kz.go`) | код внутри процесса |
| macOS-клиент | внешний `sing-box` через wrapper | чужой бинарь |
| VK-транспорт клиентский | форк `anton48/vk-turn-proxy`, пакеты `csqtt`, `proxy`, `turnbind`, `speedtest` | наш |

## 3. Очерёдность

### 3.0. Быстрое (1-2 дня, низкий риск)

Заменить чужой release `srtp-build440` на сборку из `transport/upstream`,
перепиновать `server/vk-backend/install.py`/манифесты по hash, повторить
preflight/prepare; порты 56001 и 51888 не меняются, `sing-box.service`
не трогается. Rollback задокументирован в `server/vk-backend/README.txt`.

### 3.1. Серверный движок (3-6 недель, средний риск) - главная крупная цель

Единый Go-бинарь вместо серверного `sing-box`:

- VLESS Reality inbound на 443 (`xtls-rprx-vision`, fallback `www.microsoft.com`);
- routing: sniffer, DNS-hijack, direct на private IP, final proxy;
- userspace WireGuard endpoint на 51888 из `wireguard-go` без `sing-box`;
- control-интерфейс на 127.0.0.1 для `kzvk-enroll`: `/reload`, `/health`,
  список peers (тот же контракт, свои структуры);
- конфиг в том же формате - добавление KZ-UUID и WG-peers совместимо с текущим
  enroll-кодом;
- тесты совместимости с существующими профилями (same `uuid`, `public_key`,
  `short_id`, `xtls-rprx-vision`): все должны подключиться без правки профиля;
- статическая сборка `CGO_ENABLED=0`, установка параллельно `sing-box`;
  старый сервис остаётся, переключение - после 7 дней живого теста.

Нужны: явное задание владельца, backup `/var/backups/sing-box-*.json`, окно
обслуживания, бэкап UFW и конфигов. Без этого (AGENTS.md: «Наличие
SSH-доступа не разрешает изменения») не начинаем.

### 3.2. iOS-клиент (по готовности к TestFlight, высокий риск)

Port `kz.go` и `kz_apple.go` на CGO/iOS, packet flow через NE; причина
единственная - GPL-3.0 несовместим с App Store. До публикации не нужно.

### 3.3. Не делать без веской причины

Windows/macOS/Android оставлять на sing-box; переписывать TUN/routing/DNS/
WFP ради «своего» = месяцы без выигрыша и с риском сломать профили.

### 3.4. Контроль релизов (идёт через всё)

SemVer, `build-manifest.json`, SHA256 всех бинарников (как в `transport/bin`),
smoke на локальной VM, никакого auto-update - обновление руками через
prepare/install по хешам.

## 4. Что уточнить у владельца перед любой правкой

1. Объём первого этапа: (a) только relay swap; (b) только серверный движок;
   (c) staging сначала.
2. Идёт ли живая сессия VPN/Claude на момент начала - если да, серверные
   правки перенести на отдельное окно.