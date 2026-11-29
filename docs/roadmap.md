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

Сделано:
- Исправлены пути, разбор `dns` в `vk-profile.json`, запуск режима `VK` и фильтр WMI `Win32_IP4RouteTable WHERE InterfaceIndex = ...`.
- Убран лишний UI и фоновый опрос Claude, когда `ClaudeWatch` отключён.
- Актуализированы офлайн-проверки `windows\Check.ps1` и сборка через `Build.ps1`.

Остаётся на проверку владельцу / развитие:
- Проверить переключение `KZ ↔ VK` на живом канале и упаковать новый релиз через `Build-Release.ps1`.
- В `ConnectionWindow.cs` дополнительно конкретизировать редкие тексты ошибок (`device_key_file`, `key_expired`) и блокировать кнопки во время сохранения.

## 3. Android

Сделано:
- Дизайн, карточки скорости и заголовок уведомлений приведены к единому стандарту `KZ VPN`; лишние кнопки Claude скрываются при отключении в настройках.
- Исправлен режим `KZ` в `kz.go` под `sing-box 1.14+` (`gVisor`, DoH DNS, `sniff` + `hijack-dns`, чистка устаревших полей `tun`/`route`).
- Оптимизированы `VkVpnService` (`ScheduledFuture`, `Locale.US`) и `runtime.go` (остановка прошлой сессии при переключении, `parseIpcMetrics` без аллокаций).

Остаётся (граница owner-теста и оптимизаций):
- Проверить оба режима (`KZ` на Wi-Fi и `VK` на LTE/5G) на физическом Android-устройстве.
- Дальнейшее снижение накладных расходов на границе JNI/Go (batching `writePacket`).

## 4. iOS

Сделано:
- Реализован UI (`VKTunnel`) и `PacketTunnelProvider` на Swift + общее Go-ядро (`android/native/*_apple.go`) для обоих режимов (`VK` + `KZ`).
- Добавлены `ios/Bridge/libvkcore.h` и `ios/build-core.sh`.
- Устранены критические баги в bridge: нуль-терминированные `withCString` в `VKCore.swift`, безопасный поиск `utun` fd (`KZFindUtunFd`), `NSLock` + `completeUntilFirstUserAuthentication` в `ProfileStore.swift`, корректный переход из `.connecting` и остановка старых сессий.

Остаётся (требуется macOS + Apple Developer):
- Собрать `libvkcore.a` (`./ios/build-core.sh`), сгенерировать `VKTunnel.xcodeproj` через `xcodegen generate` и подписать обе цели на Mac.
- Провести живое тестирование `KZ`/`VK` и автопереключения на физическом iPhone; добавить иконку приложения.

## 5. macOS

Сделано:
- `macos-kz`: поддержка обоих режимов — `KZ` (`sing-box` с санитизацией) и `VK` (`kz-vk-full-transport` с автогенерацией валидного `transport.json`, проверкой `check -config` и стримингом JSON-событий в `/status`), расширены unit-тесты `macos/main_test.go`.
- `macos/App`: нативный AppKit-интерфейс `KZ VPN.app` + лист настроек `SettingsSheetController` (Подключение, импорт JSON с нормализацией `vk.ru`, `Следить за Claude`, проверка `TCP 443` / `HTTPS 8443`).

Остаётся (требуется macOS):
- Запустить `make -C macos check && make -C macos` и собрать `KZVpnMac.xcodeproj` через `xcodegen generate`.
- Настроить подпись/нотаризацию Apple Developer и упаковку (`.dmg` / `.pkg`) или автозапуск helper (`SMAppService`/LaunchDaemon).

## 6. Документация и структура

Приведено в порядок:
- Обновлены `README.md`, `PROJECT-CONTEXT.md`, `ios/README.md`, `macos/README.md`, `docs/architecture.md`, `docs/windows.md`, `docs/android.md`, `docs/ios.md`, `docs/decisions.md`, `docs/roadmap.md`, добавлен `docs/macos.md`.
- Исторические документы (`HANDOFF*.md`, `WINDOWS-UI-STATUS.md`, `RESTRUCTURE-STATUS.md`, `docs/history.md`) оставлены как архивная справка и явно помечены таковыми.

## 7. Следующий шаг на машинах сборки

1. Windows: выполнить `powershell -ExecutionPolicy Bypass -File windows\Check.ps1` и `windows\Build.ps1`.
2. Android: выполнить `android\Build.ps1` и протестировать на телефоне владельцем.
3. macOS / iOS: на Mac запустить `make -C macos check && make -C macos`, `./ios/build-core.sh` и `xcodegen generate`.