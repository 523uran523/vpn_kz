# Решения проекта VPN

Обновлено 19.10.2026. Ниже — актуальные решения; исторические детали старых
сборок — в `HISTORY.md`.

## Клиенты и режимы

1. **Windows KZ/VK order:** в UI слева `KZ`, справа `VK`. Внутренняя
   семантика `selectedMode=0` — обычный KZ VPN, `selectedMode=1` — VK. Это
   соответствует поведению `Main.cs`; прежние labels `VK`/`Казахстан` были
   ошибочны. Кнопка «Казахстан» заменена на `KZ`.
2. **Accessibility:** `ModeSwitch` начинается с имени `Режим: KZ`; при
   переключении — `Режим: VK`. `Main.cs` не перезаписывает это имя.
3. **Windows reference:** актуальная сборка — `2026.10.19.1`; IRA/offline
   проверки — `Check.ps1` (102 PASS). Live-переключение и сетевой тест
   выполняет владелец.
4. **Running old build:** старый `Builds\2026-10-19-new-server-v2` может быть
   запущен и заблокирован. Не останавливать VPN ради удаления; новый ярлык
   указывает на release 2026.10.19.1, старый каталог удаляется после
   перезапуска.
5. **Android reference:** 0.1.7, package `local.kzvk.android`, APK в
   `Android\Releases\0.1.7` (0.1.6 сохранена как immutable-артефакт).
   UI `ModeSwitchView` уже использует `VK`/`KZ`;
   Windows-баг на Android не переносится. Тест на телефоне — только владелец.
6. **iPhone:** отдельное направление. Полная передача —
   `ios/HANDOFF-IPHONE-FULL.md`; iOS-разработчик — владелец
   сервера. В текущем cleanup iOS не менять.

## Инфраструктура

7. **Server:** рабочий `212.19.134.251`; `.208` — только история. Службы
   `kz-vk-backend`/`kz-vk-relay` active, но autostart пока disabled;
   включение — отдельное разрешённое действие.
8. **Ports/peers:** `443` KZ, `56001` relay, `51888` backend; peers `.2`
   Windows, `.3` Android, `.4` iPhone reserved. MTU 1280, keepalive 25.
9. **No server mutation during cleanup:** очистка локальных сборок не меняет
   серверные службы, firewall, DNS, proxy, ключи и peers.

## Очистка и артефакты

10. **Single Windows reference:** `Releases\2026.10.19.1`; старые
    `Releases\2026.10.12.*`/`2026.10.13.*` и старые `Builds\2026-10-12*`,
    `2026-10-18*`, `2026-10-19-new-server` удалены. Каталог
    `Builds\2026-10-19-new-server-v2` остаётся только пока запущен старый EXE;
    после закрытия приложения его нужно удалить.
11. **Single Android reference:** `Android\Releases\0.1.7`; 0.1.6 сохранена
    как предыдущий immutable-артефакт, старые 0.1.0 и 0.1.1 удалены; `.build`
    очищен после копирования APK.
12. **History only in MD:** старый сервер `.208`, старые версии, macOS-handoff
    и причины замены перечислены в `HISTORY.md`; бинарные архивы не
    сохраняются.
13. **Keep source/toolchain/secrets:** `Apple`, `Android/phone-app`,
    `Android/native`, `Transport/upstream`, `Transport/toolchain`,
    `Android/.tools`, `Transport/cache/modules`, `Android/.private` не удалять.
    Toolchains были удалены при очистке и восстановлены 19.10.2026 по
    указанию владельца.
14. **No live test during cleanup:** сборка и offline QA не являются
    доказательством сетевого подключения; VPN/Claude не останавливать.
15. **Versioning:** новый Windows release получает новую версию; существующие
    immutable Releases не перезаписываются.

## Унификация четырёх платформ (11.2026)

16. **Единый бренд и дизайн `KZ VPN`:** Windows, Android, iOS и macOS используют общую палитру, кнопку питания со свечением под режим (`KZ` зелёный, `VK` синий, ошибка — красный), переключатель `KZ / VK` и две карточки скорости (`↓ ПРИЁМ` / `↑ ПЕРЕДАЧА`).
17. **ClaudeWatch без лишнего UI и опроса:** когда в настройках выключена опция «Следить за Claude», все кнопки/история проверок Claude скрываются с главного экрана, а фоновый опрос процессов полностью отключается.
18. **Общая нормализация KZ-профиля под `sing-box 1.14+`:** клиенты и обёртки (`kz.go`, `kz_apple.go`, `macos/config.go`, `EnrollmentSetup.cs`) очищают устаревшие поля `dns_mode`/`dns_address` в `tun` и гарантируют `sniff` + `hijack-dns` + удалённый DoH DNS, чтобы KZ стабильно маршрутизировал трафик на всех ОС.
19. **Безопасность Apple Go Bridge и хранилища:** на iOS поиск `utun` fd выполняется с безопасной проверкой селектора и C-сканированием `getsockopt(SYSPROTO_CONTROL, UTUN_OPT_IFNAME)` (`KZFindUtunFd`), строки передаются в Cgo только нуль-терминированными (`withCString`), а `ProfileStore` защищает ключ шифрования через `NSLock` и `.completeFileProtectionUntilFirstUserAuthentication`.

