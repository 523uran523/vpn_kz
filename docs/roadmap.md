# План доработок VPN (единый backlog)

Обновлено после реструктуризации. Цель — не терять уже сделанное: все изменения
сначала документировать/проверять, затем применять по одному устройству или
сервису. Не печатать UUID, private keys, cookies, `vk_call_url`, `admin.secret`
и полные профили.

## 1. Сервер KZ (212.19.134.251)

Сделано:
- VLESS Reality на `0.0.0.0:443`, один inbound, 4 пользователя.
- VK: relay/backend/enroll/Caddy active; backend/relay disabled at boot.
- Применён tuning: multiplex enabled+padding, TCP backlog/buffers/fastopen/MTU probing, BBR недоступен (`cubic`).
- Backup: `/var/backups/sing-box-*.json`, sysctl в `/etc/sysctl.d/99-vpn-speed.conf`.
- Скрипт воспроизведения: `server/kz-speed-tuning.sh`.

Нужно:
- Измерить реально: CPU, TCP retransmits, packet drops, RTT, пропускную способность по одному больному маршруту.
- Рассмотреть `tcp_bbr` через установку нужных модулей/kernel; не делать без окна обслуживания.
- Следующий этап масштабирования — отдельные KZ-узлы/inbounds и распределение клиентов по DNS, а не перегрузка одного VPS.
- VK backend/relay держать отдельно от KZ по CPU/RAM; при росте — вынести на отдельный VPS.
- Проверить `LimitNOFILE`, `ulimit`, conntrack, дисковый/сетевой hosting-лимит.
- Добавить регулярный backup `sing-box`, enroll state, Caddy config.
- После любых изменений: `sing-box check`, backup, `systemctl restart`, `is-active`, `ss -ltnp`, сверка со старым config.

## 2. Windows-клиент

Главные недоделки (`windows/ConnectionWindow.cs`):
- Скрыть/заблокировать форму ключа-ссылки, если `EnrollClient.HasProfiles`; сейчас зависит от `Loaded`.
- Если запись профилей не удалась, всё равно показывать статус ошибки, а не только успех.
- Переходить в «зарегистрировано» явно и показывать badge.
- Делать unavailable `activate`, `site`, `download`, `savePaths` в `preview`/`running`/enrolled состоянии, а не просто `return`/notice.
- Авто-вставка downloaded config copies в пути (или явная кнопка без ручного поиска).
- Общие сообщения ошибок конкретизировать (`device_key_file`, `key_expired`, `network_error`).
- Проверять не только существование `kz-profile.json/vk-profile.json`, но и их JSON/структуру.
- Обновить UI-документы `windows/HANDOFF-WINDOWS-UI.md`, `WINDOWS-UI-STATUS.md` под новые пути и реальное состояние.

Сделано/проверено:
- Paths fixed, offline checks 173 PASS, build/check works.

## 3. Android

Оптимизации/недоделки:
- Оптимизировать границу Java/Go (меньше копирований пакетов, повторное использование buffers).
- Увеличить/настроить буферы и каналы VpnService/native layer.
- Tun MTU/TTL/keepalive перепроверить на реальных сетях.
- Split-routing: исключать тяжёлые/локальные сервисы (частично уже исключены).
- DNS разгрузить, кэшировать, не делать лишних remote lookup.
- Снизить логи до warn/info, убрать noisy logging.
- Prewarm/переиспользовать `VpnService` buffers и notification.
- Улучшить проверенный статус профиля: JSON/schema, версия, целостность.
- Тест на живом телефоне по-прежнему выполняет владелец.

Статус: release 0.1.7, build `-SkipNative` проходит, server unittest 14 OK.

## 4. iOS

Недоделки:
- Портировать `runtime.go` и `kz.go` на iOS packet flow.
- Реально реализовать мост `VKCore -> packetFlow`.
- Тестирование на живом iPhone: оба режима, автопереключение, загрузка профилей.
- Bundle IDs/signing, иконки, CI.
- Не считать эскиз рабочим VPN.

## 5. macOS

Сделано 28.11.2026 (`macos/`, версия 2026.11.28.1):
- регистрация ключом `-activate` (как Windows `EnrollClient`), хранение
  профилей в `~/Library/Application Support/KZVPN` (0700/0600), проверка ответа;
- подготовка серверного профиля под macOS: `auto_route`,
  `auto_detect_interface`, сброс Windows `interface_name`; без этого туннель
  поднимался, но трафик в него не шёл;
- системный DNS на `172.19.0.2` на время подключения с откатом и
  `-restore-dns` после аварии (без этого DNS утекал мимо туннеля);
- `sing-box check` перед запуском, защита от второго экземпляра и чужого
  sing-box, корректная остановка по SIGINT/SIGTERM/SIGHUP;
- `-check` ловит незаполненные заглушки, Go-тесты (`make check`),
  universal-сборка (`make universal`).
- Версия 2026.11.28.2: ядро sing-box 1.14.3 встроено в бинарь библиотекой
  (как в Android), отдельный sing-box/Homebrew больше не нужен; конфиг не
  пишется на диск.
- Версия 2026.11.28.3: приложение «KZ VPN» в строке меню (SwiftUI) с кнопкой
  подключения, окнами регистрации и журнала; фоновая служба launchd от root
  (`macos-kz -service`) с сокетом только для владельца и безопасной сборкой
  конфига из шаблона; пароль администратора — один раз при установке.

Недоделки:
- Живое подключение на Mac не выполнялось: проверены сборка, тесты и
  `check` подготовленного профиля встроенным ядром и sing-box 1.14.5 из
  Homebrew. Первое подключение и проверку DNS/скорости делает владелец.
- VK-режим на Mac отсутствует (`vk-profile.json` только сохраняется).
- Приложение и служба не проверены вживую (установка службы, подключение
  кнопкой) — это делает владелец.
- Нет автоподключения при входе, счётчиков трафика, Developer ID/нотаризации
  и `.dmg`; «правильный» путь Apple (Network Extension) требует платного
  Developer Program и переноса ядра на packet flow.

## 6. Документация и структура

Устаревшие/переходные материалы на проверку/очистку:
- `HANDOFF-RESTRUCTURE.md` — исходное задание, частично историческое.
- `RESTRUCTURE-STATUS.md` — snapshot середины реструктуризации, обновлять или архивировать.
- `PROJECT-CONTEXT.md` — частично superseded by `README.md`, но AGENTS его упоминает.
- `ios/HANDOFF*.md`, `ios/README.md` — ссылки на старые пути `VPS-Control`.
- `windows/HANDOFF-WINDOWS-UI.md`, `windows/WINDOWS-UI-STATUS.md` — старые пути/состояние.
- `docs/history.md` допускает исторические упоминания `VPS-Control` намеренно.
- `docs/server.md` теперь описывает speed tuning, его нужно сверять с фактическим сервером.

Рекомендация: не удалять handoff-файлы сразу; сначала перенести/обновить ссылки, затем, после подтверждения релиза, заархивировать устаревшие MD или перечислить их в `docs/history.md`.

## 7. Следующий безопасный шаг

1. Выбрать один target: either `Windows ConnectionWindow`, `Android tuning`, or `docs cleanup`.
2. Если серверный change — использовать `server/kz-speed-tuning.sh` и backup.
3. Один эксперимент на одном устройстве, проверить speed/latency/retransmits.
4. Коммит/релиз только после прохождения проверок.