# Windows-клиент — текущая эталонная сборка

Обновлено 27.11.2026. Это Windows-направление проекта; перед работой читать
`../AGENTS.md` и `../PROJECT-CONTEXT.md`. VPN не выключать и не переключать,
пока работает Claude.

## Эталон

- EXE: `windows\releases\2026.11.27.4\KZ-VPN.exe`.
- Версия: `2026.11.27.4`; размер 334 848 байт.
- SHA256: `7D370B6F0DBA6C982BFE7A929BD9AA41F2DFDE8787FAF5F5D33E9E346D8159EA`.
- Ярлык: `C:\Users\523ur\OneDrive\Desktop\KZ VPN.lnk`, рабочая папка
  `windows\releases\2026.11.27.4`, флаг `RunAsUser` (запуск от администратора).
- Runtime рядом: `transport\bin`, `transport\Diagnostic`, `transport\LICENSE`,
  `README.txt`, `release-manifest.json`.

Предыдущие сборки `2026.11.27.1`–`2026.11.27.3`, `2026.10.25.1` и
`2026.10.19.1` сохранены без изменений. Старые `2026.10.12.*` и `2026.10.13.*` удалены; их история — в
`HISTORY.md`.

## Режимы и переключатель

Внутренняя семантика:
- `selectedMode = 0` — обычный KZ VPN (sing-box/VLESS Reality);
- `selectedMode = 1` — полный VK-режим (TUN + userspace WireGuard + TURN).

UI:
- слева **KZ** — обычный VPN;
- справа **VK** — VK-режим;
- help text: «Переключение между KZ и VK».

В старых сборках `ModeSwitch.Labels` были `{ "VK", "Казахстан" }`, поэтому
подписи не соответствовали режимам. Исправлено в `ModeSwitch.cs`;
`Main.cs` больше не перезаписывает accessibility-name на «Режим VPN».
`Checks.cs` проверяет `Режим: KZ` / `Режим: VK` и то, что preview не
запускает runtime.

## Регистрация ключом и автонастройка

Окно «Подключение» принимает ключ `KZVK-XXXX-XXXX-XXXX` и ссылку на звонок VK,
затем `POST /api/activate` на `https://kzvk.212-19-134-251.sslip.io:8443`.

Порядок в `EnrollmentSetup.cs`:
1. Ответ сервера целиком пишется в защищённый журнал `enrollment-pending.json`
   **до** любой проверки. Ключ одноразовый, поэтому даже отклонённый ответ
   остаётся для разбора. Потеря ответа до записи журнала невосстановима.
2. Строгая проверка KZ/VK-профилей: сервер и порт, UUID, flow, TLS/Reality,
   адрес из диапазона `10.77.77.2–5`, ключ peer, ссылка VK, DNS, MTU.
3. Подготовка `kz-profile-windows.json` (добавляются `auto_route`,
   `strict_route`, `interface_name = KZ-VPN`, убирается `dns_mode`),
   `sing-box-diagnostic.json` и `transport.json`.
4. `Verify` перечитывает файлы и проверяет обязательные поля.
5. `Candidate` собирает новые настройки: профиль, его SHA-256, helper и путь к
   полному VK-профилю. `VkConfig` остаётся пустым, пока полный профиль не
   создан при первом запуске VK.
6. Настройки сохраняются только при выключенном VPN и свободном Claude. При
   любом сбое прежняя настройка не меняется, работающий старый sing-box не
   останавливается.

Незавершённая регистрация восстанавливается при следующем открытии окна из
журнала, без повторного запроса к серверу.

Ручные пути к `sing-box.exe`, профилю обычного VPN, VK-транспорту и профилю VK
свёрнуты в «Дополнительные пути (вручную)» и нужны только для диагностики.

Таймауты запроса — 60 с на соединение и 90 с на чтение: активация на сервере
перезапускает службы и может отвечать десятки секунд. При `network_error`
клиент делает один повтор; если повтор получает `key_already_used`, показывается
`answer_lost`: ключ принят, устройство зарегистрировано, нужен новый ключ, а
адрес и настройки сохранятся. Серверная правка (развёрнута 27.11.2026) возвращает
те же профили тому же устройству по потраченному ключу с `recovered: true`,
поэтому потерянный ответ больше не стоит ключа.

## KZ (обычный VPN)

- Профиль после регистрации: `kz-profile-windows.json` в защищённой папке
  (`VkRuntime.PrivateRoot()`); для существующей установки сохраняется прежний
  `C:\Users\523ur\VPS\Windows\kz-vps-client.json`.
- Engine: `sing-box\sing-box.exe` рядом с EXE, 1.14.1, SHA256
  `B838DE45BD0B2E6DDBED1977E4745622F7DFFAB3B293807FF4C6B1B640FED909`.
- TUN + VLESS/TLS Reality → `212.19.134.251:443`.
- TUN auto_route/strict_route; direct outbound; transport.type отсутствует.
- `Settings.TrustsStandardConfig()` принимает прежний эталонный хеш либо хеш,
  записанный при проверенной регистрации; изменённый профиль отклоняется.
- Offline hash checks встроены в `Check.ps1`; live-проверку делает владелец.

## VK (полный туннель)

Схема: TUN/WinINET loopback mixed proxy `10980` → userspace WireGuard →
Go helper `127.0.0.1:19090` → VK TURN/DTLS/SRTP TCP ×4 → VPS
`212.19.134.251:56001` UDP relay → `127.0.0.1:51888` userspace backend.

- Runtime helper: `transport\bin\kz-vk-full-transport.exe`,
  SHA256 `7F39B515075209575F35F802280DE0BF8A1FCF4E7C48FA89467763AB42983524`.
- Базовый diagnostic helper: `transport\bin\kz-vk-transport.exe` +
  `build-manifest.json`; не заменять v4-файлом.
- Go upstream: `transport/upstream`, GPL-3.0, modified; source сохранять.
- Полный VK-профиль (`sing-box-vk-full-v1.json`) создаётся при первом запуске
  VK из живых данных физического адаптера и DNS; до этого его нет, и заглушка
  не подставляется.
- VK kill switch отсутствует. WFP-защита Claude работает только для
  `Claude.exe` и проверенных обычных интерфейсов; это не общий kill switch.
- VK browser proxy восстанавливает прежние WinINET-настройки; не менять
  вручную во время сеанса.

## Сборка и проверки

- `windows\Build.ps1 -OutputFile <path>` — компиляция C#/WPF.
- `windows\Check.ps1` — offline/synthetic проверки; текущий результат
  **282 PASS**, live-туннель не запускается. Тестовые каталоги создаются в
  `%TEMP%` и удаляются после прогона.
- `windows\Build-Release.ps1 -SingBoxSource <path> -Version <version>` —
  упаковка релиза; проверяет хеш движка, отказывается перезаписывать
  существующий каталог, пишет `release-manifest.json` с хешами файлов.
- `windows\Create-Shortcut.ps1 [-Version <version>] [-UpdateExisting]` —
  ярлык на рабочем столе с флагом администратора. Скрипт отказывается менять
  ярлык, ведущий за пределы `windows\releases`, и ярлык с аргументами.
- Runtime-проверки не доказывают live-подключение; отделять сборку, установку
  и сетевое испытание.

## Настройки и приватные данные

`LocalAppData\KzVpnControl\settings.xml` содержит пользовательские пути и
`StandardConfigHash`. При чтении мёртвый необязательный путь (`TurnClient`,
`VkConfig`) заменяется на встроенный компонент, если тот существует;
существующие пути не меняются — это не даёт удалённому дереву `VPS-Control`
блокировать сохранение окна. Профили/ключи остаются в защищённых каталогах;
в release и MD их нет. Не печатать `vk_call_url`, UUID, private keys и
cookies. Не копировать внешние профили в проект/Git.

## Что делать при изменении

1. Сначала прочитать `ModeSwitch.cs` и `Main.cs`: не менять порядок KZ/VK без
   одновременной проверки `selectedMode` и `Checks.cs`.
2. Собрать в новый путь, не поверх запущенного EXE.
3. Запустить `Check.ps1`.
4. Собрать новый релиз в новый каталог, обновить ярлык через
   `Create-Shortcut.ps1 -Version <version> -UpdateExisting`; старые артефакты
   не перезаписывать.
5. Живую проверку KZ/VK выполняет владелец, не агент.
