# Windows-клиент — текущая эталонная сборка

Обновлено 19.10.2026. Это Windows-направление проекта; перед работой читать
`../AGENTS.md` и `../PROJECT-CONTEXT.md`. VPN не выключать и не переключать,
пока работает Claude.

## Эталон

- EXE: `VPS-Control\Releases\2026.10.19.1\KZ-VPN.exe`.
- Версия: `2026.10.19.1`; размер 270 848 байт.
- SHA256: `457A2B72071F0634845928AA4E78891457772D711C6BED9DE3594C1DF976A732`.
- Ярлык: `C:\Users\523ur\OneDrive\Desktop\KZ.lnk`, рабочая папка
  `C:\Users\523ur\Documents\MyProjects\VPN\VPS-Control`.
- Runtime рядом: `Transport\bin`, `Transport\Diagnostic`, `Transport\LICENSE`,
  `README.txt`, `release-manifest.json`.

Старые версии `2026.10.12.*` и `2026.10.13.*` удалены; их история — в
`HISTORY.md`. Старый `Builds\2026-10-19-new-server-v2\KZ-VPN.exe` мог
оставаться запущенным; не завершать его принудительно, удалить каталог после
закрытия владельцем.

## Режимы и переключатель

Внутренняя семантика:
- `selectedMode = 0` — обычный KZ VPN (sing-box/VLESS Reality);
- `selectedMode = 1` — полный VK-режим (TUN + userspace WireGuard + TURN).

UI:
- слева **KZ** — обычный VPN;
- справа **VK** — VK-режим;
- help text: «Переключение между KZ и VK».

В старых сборках `ModeSwitch.Labels` были `{ "VK", "Казахстан" }`, поэтому
подписи не соответствовали режимам. Исправлено в `Apple/ModeSwitch.cs`;
`Main.cs` больше не перезаписывает accessibility-name на «Режим VPN».
`Apple/Checks.cs` проверяет `Режим: KZ` / `Режим: VK` и то, что preview не
запускает runtime.

## KZ (обычный VPN)

- Профиль: `C:\Users\523ur\VPS\Windows\kz-vps-client.json`.
- Engine: `C:\Users\523ur\VPS\Windows\sing-box\sing-box.exe`, 1.14.1.
- TUN + VLESS/TLS Reality → `212.19.134.251:443`.
- TUN auto_route/strict_route; direct outbound; transport.type отсутствует.
- Offline hash checks встроены в `Check.ps1`; live-проверку делает владелец.

## VK (полный туннель)

Схема: TUN/WinINET loopback mixed proxy `10980` → userspace WireGuard →
Go helper `127.0.0.1:19090` → VK TURN/DTLS/SRTP TCP ×4 → VPS
`212.19.134.251:56001` UDP relay → `127.0.0.1:51888` userspace backend.

- Runtime helper: `Transport\bin\kz-vk-full-transport-v4.exe`,
  SHA256 `7F39B515075209575F35F802280DE0BF8A1FCF4E7C48FA89467763AB42983524`.
- В release он лежит как `Transport\bin\kz-vk-full-transport.exe`.
- Базовый diagnostic helper: `Transport\bin\kz-vk-transport.exe` +
  `build-manifest.json`; не заменять v4-файлом.
- Go upstream: `Transport/upstream`, GPL-3.0, modified; source сохранять.
- VK kill switch отсутствует. WFP-защита Claude работает только для
  `Claude.exe` и проверенных обычных интерфейсов; это не общий kill switch.
- VK browser proxy восстанавливает прежние WinINET-настройки; не менять
  вручную во время сеанса.

## Сборка и проверки

- `Apple\Build.ps1 -OutputFile <path>` — компиляция C#/WPF.
- `Apple\Check.ps1` — offline/synthetic проверки; текущий результат 102 PASS,
  live-туннель не запускается.
- `Apple\Build-Release.ps1` — упаковка `Releases\2026.10.19.1`; скрипт
  отказывается перезаписывать существующий release.
- `Apple\Create-Shortcut.ps1` указывает на `2026.10.19.1`; старый
  `Create-VkGuiShortcut.ps1` удалён вместе с отдельным VK-ярлыком.
- `WINDOWS-README.txt` — исходник `README.txt` в release.
- Runtime-проверки не доказывают live-подключение; отделять сборку, установку
  и сетевое испытание.

## Настройки и приватные данные

`LocalAppData\KzVpnControl\settings.xml` содержит пользовательские пути.
Профили/ключи остаются в защищённых каталогах; в release и MD их нет. Не
печатать `vk_call_url`, UUID, private keys и cookies. Не копировать внешние
профили в проект/Git.

## Что делать при изменении

1. Сначала прочитать `ModeSwitch.cs` и `Main.cs`: не менять порядок KZ/VK без
   одновременной проверки `selectedMode` и `Checks.cs`.
2. Собрать в новый путь, не поверх запущенного EXE.
3. Запустить `Check.ps1`.
4. Обновить release и ярлык; старые артефакты не возвращать.
5. Живую проверку KZ/VK выполняет владелец, не агент.
