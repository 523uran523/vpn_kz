# Android-клиент — текущая эталонная сборка

Обновлено 29.11.2026. Перед работой читать `../AGENTS.md` и
`../PROJECT-CONTEXT.md`. **VPN на телефоне агент не включает и не проверяет.**

## Тестовое приложение 0.1.6-test (отдельно от основного)

- ApplicationId `local.kzvk.android.test`, ярлык «VK Tunnel Test», arm64-v8a;
  versionCode/versionName берутся из того же манифеста, что и у основного
  приложения (сейчас 10 / 0.1.9).
- Ставится рядом с `local.kzvk.android` и не обновляет его: пакеты разные,
  ключ подписи общий development.
- Сборка: `Android/Build.ps1 -AppId local.kzvk.android.test -Label "VK Tunnel Test"`.
  `--rename-manifest-package` меняет только applicationId; Java-пакет и JNI
  остаются `local.kzvk.android`, поэтому `Build.ps1` дополнительно передаёт
  `--custom-package` с исходным пакетом манифеста.
- APK складывается в `Android/.build/run-<ts>/VK-Tunnel-0.1.6-test-arm64.apk`;
  `.build` regenerable, в Git не входит.

## Что нового в тестовой сборке

- **Подключение** (раздел настроек): ключ активации + ссылка на звонок VK
  либо готовая JSON-конфигурация. После успешной регистрации форма
  переключается на панель «Загрузить / Скачать конфиги».
- **Регистрация**: `EnrollClient` → `POST /api/activate` на
  `https://kzvk.212-19-134-251.sslip.io:8443`. Ключ одноразовый, TTL 24 ч.
  Профили KZ и VK пишутся в AndroidKeyStore-хранилище и копируются в
  `Download/VK Tunnel/` (`kz-profile.json`, `vk-profile.json`).
- **Проверка сети** (последний пункт меню, `BenchClient`): DNS, TCP 443,
  TLS 443, UDP 56001, задержка/джиттер по 6 запросам, скачивание 1 МБ,
  отправка 256 КБ. Меряется прямой канал: приложение исключено из своего VPN
  через `addDisallowedApplication`, поэтому цифры описывают физический канал,
  общий для KZ (TCP 443) и VK (UDP 56001). UDP-проба может вернуть «нет
  отклика» — relay не обязан отвечать на посторонний пакет.
- **Круглая кнопка логов** в углу раздела «Проверка сети»; отдельного пункта
  «Логи» в меню больше нет. Журнал по-прежнему
  `Download/VK Tunnel/vktunnel-YYYY-MM-DD.log`.
- **Плитка в шторке** `VpnTileService` (Quick Settings): включает и выключает
  туннель; если Android ещё не дал согласие на VPN, плитка открывает
  приложение. Кнопка «Отключить» остаётся в уведомлении.
- **Вне туннеля** исключены: `com.vkontakte.android`, `com.vk.vkvideo`,
  `com.vk.im`, `ru.vk.store`, `ru.oneme.app` (MAX), Яндекс-приложения
  (клавиатура, карты, музыка, такси, почта, метро, расписание, telemost,
  переводчик, `com.yandex.yamb`) и `ru.vkusvill`.

## Проверено 25.10.2026

- Сборка и установка test-APK: `aapt2 dump badging` подтверждает
  `package: local.kzvk.android.test`, ярлык «VK Tunnel Test», `VpnTileService`
  с `BIND_QUICK_SETTINGS_TILE` в манифесте; основной 0.1.6 не обновлялся
  (его `lastUpdateTime` не изменился).
- Запуск на телефоне без падений; разделы «Подключение» и «Проверка сети»
  отрисованы, замер выполнен: DNS 119 мс, TCP 443 92 мс, TLS 443 716 мс,
  UDP 56001 без отклика, задержка 108 мс / джиттер 90 мс,
  скачивание 882 Кбит/с, отправка 5.3 Мбит/с (4G, прямой канал).
- Регистрация с телефона и включение VPN агентом **не выполнялись** — это
  owner-тест.

## Обновление до 0.1.8 (30.10.2026)

- **Автообновление** (`UpdateChecker`, строка «Обновление» в настройках):
  `GET /api/updates/check?app_id=<package>&version_code=<code>` на том же
  хосте, что и регистрация. Версии сравниваются только как целые
  `versionCode`; `current < min_supported` → обязательное обновление.
- APK скачивается во внутренний кеш, SHA-256 сверяется до установки, при
  расхождении файл удаляется. Установка идёт через `PackageInstaller`
  (FileProvider из `AUTO_UPDATE_PROMPT.md` не использован: приложение
  собирается без androidx, а сессия PackageInstaller его не требует).
  Результат приходит в broadcast-приёмник, привязанный к PendingIntent-token.
- Разрешение `REQUEST_INSTALL_PACKAGES`; на Android O+ владелец включает
  установку из неизвестных источников в системном экране.
- Проверка кешируется на 12 минут (сервер отдаёт 30 запросов в минуту на
  адрес). При недоступности сервиса показывается сообщение, VPN работает.
- Публикация: `apk-updates.py --publish --app-id local.kzvk.android
  --version-code 9 --version-name 0.1.8 --min-supported 7`; endpoint для
  `version_code=8` отвечает `update_available: true`, для `9` — `false`,
  GET `/apk/vk-tunnel-v0.1.8.apk` отдаёт 16 139 359 байт с совпадающим
  SHA-256. `kzvk-enroll` и `vpn-updates` — active.

## Обновление до 0.1.9 (29.11.2026)

- **Защита сокетов KZ-режима.** `kz.go` теперь вызывает
  `AutoDetectInterfaceControl` → `C.kzProtectFd(fd)`, а `jni.c` проксирует
  вызов в `NativeBridge.protectFd` → `VkVpnService.protectFd` →
  `VpnService.protect`. Раньше сокеты `sing-box` не исключались из туннеля,
  что могло давать петлю маршрутизации. Хук инициализируется лениво на первом
  JNI-вызове; собственный `JNI_OnLoad` в `jni.c` убран, потому что такой же
  символ уже экспортирует sing-box (`common/jni/jni_android.c`) — линковка
  падала на `duplicate symbol: JNI_OnLoad`.
- **Санитизация TUN/DNS/route** в `kz.go`: принудительные `AutoRoute=false`,
  `StrictRoute=false`, `GSO=false`, MTU по умолчанию 1400 и проверка
  переданного fd.
- **UI главного экрана:** индикаторы доступности режимов в переключателе
  (`ModeSwitchView.setAvailability`), красная кнопка питания и текст ошибки
  при `state=error` (`PowerButtonView.setError`, `errorMessage(code)`),
  обновление состояния раз в 1000 мс вместо 800 мс.
- APK: `android\Releases\0.1.9\VK-Tunnel-0.1.9-arm64.apk`; versionCode `10`,
  versionName `0.1.9`, minSdk 26, targetSdk 35, arm64-v8a, development-подпись.
- 0.1.9 на телефон не ставилась и на сервер обновлений не публиковалась:
  сборка проверена только локально, установка — owner-тест.

## Установленная версия

- Приложение: `VK Tunnel`, package `local.kzvk.android`.
- На телефоне: versionName `0.1.7`, versionCode `8`.
- Собрано и опубликовано на сервере: versionName `0.1.8`, versionCode `9`,
  minSdk 26 (Android 8), targetSdk 35, arm64-v8a.
- APK: `android\Releases\0.1.8\VK-Tunnel-0.1.8-arm64.apk`,
  16 139 359 байт.
- SHA256: `E67EDB6E8A310BEC94DA46A8B8D117D38EB9FA39DE0004D7DF2EB04CC44727E9`.
- 0.1.9 (29.11.2026): APK `android\Releases\0.1.9\VK-Tunnel-0.1.9-arm64.apk`,
  16 143 455 байт, SHA256 `E5AB6F82A3CCD8016F16F33D53689678230AA4EC0F7173F997DA4EEF4BF22EFE`,
  versionCode `10`. development-подпись, v2/v3 signature. На телефон не
  ставилась, на сервер не публиковалась — owner-тест.
- APK development-signed/debuggable.
- 0.1.8 на телефон ещё не ставилась: сборка, подпись и публикация на сервер
  выполнены, установка и проверка кнопки «Обновление» — owner-тест.
- 0.1.7 установлена поверх 0.1.6 (`adb install -r`): данные, профили в
  AndroidKeyStore и `no_backup` сохранились. Предыдущие `Releases\0.1.6` и
  `Releases\0.1.7` остаются в Git как immutable-артефакты.

Профили KZ и VK импортированы в приложение. Агент не нажимал Connect и не
выполнял сетевых испытаний. Владелец должен сам включить VPN на телефоне и
проверить KZ на Wi-Fi и VK на мобильной сети.

## Что удалено

- Старые APK `0.1.0` и `0.1.1` удалены из `Android\Releases`.
- `Android\.build` удалён после сохранения APK 0.1.6; пересоздаётся сборкой.
- Старый macOS/iPhone handoff в `Delivery` удалён; iOS — отдельное
  направление в   `ios`.

## Исходники

- `Android/phone-app/src/main` — Java/UI/manifest/resources; актуальный APK
  собран из `phone-app`.
- `Android/native` — Go/JNI: profile, runtime, exports, cgo.
- `Transport/upstream` — modified GPL-3.0 Go transport, общий с Windows.
- `Android/.tools` — JDK 17.0.20.1, SDK 35/build-tools 35.0.0, NDK 27.2;
  восстановлен 19.10.2026. scrcpy 5.0.1/adb установлены для трансляции;
  для сборки не нужны.
- `Android/.private/development.jks` — development signing; не публиковать.
- `Transport/toolchain` — Go 1.26.9 восстановлен 19.10.2026.
- `Transport/cache/modules` — Go-модули для offline-сборки; не удалять.

## Сервис регистрации (KZ/VK)

- Код: `server/enrollment/kzvk_enroll.py` (Python stdlib), тесты
  `test_enroll.py` — 14/14 (`cd server/enrollment && python -m unittest test_enroll`).
- На сервере: `/opt/kzvk-enroll/kzvk_enroll.py`, unit
  `kzvk-enroll.service` (127.0.0.1:8099, root, `ProtectSystem=strict`),
  маршрут Caddy `kzvk.212-19-134-251.sslip.io:8443` → 8099.
- Эндпоинты: `/` (страница с ключом), `/healthz`, `POST /api/key` (секрет
  владельца), `POST /api/activate`, `/api/bench/{status,ping,down,up}`.
- Ключ `KZVK-XXXX-XXXX-XXXX`, хранится как sha256, одноразовый, TTL 24 ч;
  лимиты 10 активных ключей и 24 устройства; антиподбор 8 неудач / 300 с на IP.
- State `/var/lib/kzvk-enroll/state.json`, секрет
  `/etc/kzvk-enroll/admin.secret` (не публиковать), бэкапы
  `/var/backups/kzvk-enroll-*`.
- **Код доступа владельца** (он же «код доступа» в форме сайта) — это
  содержимое `/etc/kzvk-enroll/admin.secret`: 48 hex-символов, создаётся
  `openssl rand -hex 24`, права `600 root:root`, в Git и чаты не попадает.
  Посмотреть: `ssh -i ~/.ssh/id_ed25519 root@212.19.134.251 "cat /etc/kzvk-enroll/admin.secret"`.
  Сверка на сервере идёт через `hmac.compare_digest`; неверный код даёт
  `bad_secret`, 8 неудач за 300 с на IP — `too_many_attempts`.
  Смена кода — отдельное действие владельца: перезаписать файл и
  `systemctl restart kzvk-enroll`; без разрешения не выполнять.
- Порядок для владельца: открыть `https://kzvk.212-19-134-251.sslip.io:8443`
  → вставить код доступа → получить ключ `KZVK-XXXX-XXXX-XXXX` → ввести его в
  приложении в разделе «Подключение» вместе со ссылкой на свой звонок VK.
- Ссылка звонка принимается в домене `vk.com`, `m.vk.com`, `vk.me` и `vk.ru`
  (`EnrollClient.normalizeCallUrl` и `validate_call_url` на сервере приводят
  её к `vk.ru/call/join/<id>`); транспорт VK сам пересобирает ссылку на
  `vk.ru`, поэтому хэш звонка общий. Раньше принимался только `vk.ru`, и
  скопированная из приложения VK ссылка `vk.com` давала `invalid_call_url`.
  Валидация идёт до расхода ключа, так что неудачная попытка ключ не сжигает.
- Активация добавляет новый KZ-UUID в `/etc/sing-box/config.json` и
  перезапускает `sing-box.service` (1–3 с разрыва KZ); старые users
  сохраняются и проверяются. VK: новый peer в
  `/etc/kz-vk-tunnel/backend.json`, свободный адрес с `10.77.77.4`,
  перезапуск только `kz-vk-backend` (и `kz-vk-relay`, если был активен).

## Профиль и секреты

JSON schema: server, `vk_call_url`, private_key, peer_public_key, address
`10.77.77.3/32`, DNS 1.1.1.1/1.0.0.1, MTU 1280. Строгий разбор, без лишних
полей.

Приватные данные хранятся в AndroidKeyStore и `no_backup`:
- `identity.encrypted`;
- `profile.encrypted`;
- `files/public-key.txt`.

Не печатать `vk_call_url`, UUID, private keys, cookies и полные профили.
`Configure-Phone.ps1` передаёт настройки через `adb shell run-as`; используется
установленный adb/scrcpy, хотя в build-комплект они не входят. Пароль
владельца вводится штатно, не в чат.

## Сборка

- `Android/Build.ps1` — основной build; использует `phone-app`. Параметры
  `-AppId`, `-Label`, `-SkipNative`; без `-SkipNative` собирается
  `libkzvk.so` (Go 1.26.9, NDK 27.2, offline).
- `-AppId` добавляет `--rename-manifest-package <id> --custom-package
  <пакет манифеста>`; без второго флага R.java попал бы в новый пакет и
  javac не нашёл бы `R`.
- `Android/Check-Java.ps1`, `Install-Tools.ps1` — вспомогательные.
  `Install-Tools.ps1` скачивает JDK/SDK/NDK в `.tools`; текущий комплект уже
  установлен.
  Старые `Pack-Release.ps1`/`Pack-PreparedRelease.ps1` удалены: они были
  привязаны к исчезнувшим `.build`-каталогам 0.1.0/0.1.1.
- Для PowerShell-скриптов Android может требоваться PowerShell 7; не
  подменять toolchain и не запускать сборку без задачи.
- `Android/.build` — regenerable cache; в эталонном дереве его нет.
- Не перезаписывать `Releases/0.1.6`, `Releases/0.1.7`, `Releases/0.1.8`
  и `Releases/0.1.9`: это immutable-артефакты. На сервере при публикации
  новой версии старый APK того же `app_id` удаляется, поэтому там лежит
  только актуальный.

## scrcpy / USB

- `Android\.tools\scrcpy-win64-v5.0.1\scrcpy.exe` и `adb.exe` установлены
  19.10.2026 для трансляции экрана; в build-комплект не входят.
- Ярлык: `Android — экран телефона.lnk` на рабочем столе; запускает scrcpy
  с `--no-audio --no-clipboard-autosync --max-size=1400`.
- Телефон: TECNO PHANTOM V Flip2 5G, TECNO AE11, Android 15, arm64-v8a;
  серийный номер `124662547C005957` (текущий USB-сеанс).
- `Create-MirrorShortcut.ps1` создаёт ярлык трансляции; это не VPN-клиент.
- Не запускать ADB-команды, меняющие VPN/сеть, без разрешения.

## Проверено и не проверено

Локально проверены schema/keygen, native/Java compile, APK signature/alignment,
offline profile checks и synthetic enrollment. **Не проверены** живой VK,
DNS/маршрутизация, переключение Wi-Fi ↔ мобильная сеть, reconnect,
always-on/lockdown и поведение TECNO. Это граница owner-теста.

## История

Старая версия 0.1.1 и её 13 906 534-байтный APK описаны только в
`HISTORY.md`; возвращать её не нужно. Текущий peer `.3` — Android, `.2` —
Windows; `.4` зарезервирован под iPhone.

## Унификация UI и оптимизация ядра (11.2026)

- **Единый дизайн `KZ VPN` (`MainActivity.java` и ресурсы):** главная форма, карточки скорости (`↓ ПРИЁМ` / `↑ ПЕРЕДАЧА`), свечение кнопки под активный режим (`KZ` зелёный, `VK` синий) и уведомление `VkVpnService` приведены к общему стандарту с Windows/iOS/macOS. При выключенном «Следить за Claude» в настройках лишние кнопки истории/проверки на главном экране скрываются.
- **Исправление режима KZ (`android/native/kz.go`):** устранена причина «подключается, но не грузит» для `sing-box 1.14+` — из `tun` inbound удаляются устаревшие `dns_mode`/`dns_address`/`auto_route`/`strict_route`/`interface_name`, из `route` удаляются `auto_detect_interface`/`default_mark`, принудительно добавляется `stack = "gvisor"`, удалённый DoH DNS (`1.1.1.1:443`) с `strategy = "ipv4_only"` и правила `sniff` + `hijack-dns`, а при `fd < 0` возвращается явная ошибка.
- **Оптимизация сервиса и Go-ядра (`VkVpnService.java`, `runtime.go`):**
  - В `VkVpnService` цикл опроса переведён на отменяемый `ScheduledFuture<?>` (без гонок при переключении режимов и `cleanup()`), форматирование скорости зафиксировано под `Locale.US`.
  - В `runtime.go` перед стартом нового режима гарантированно останавливается предыдущая сессия (`stopKZ()` / `stopVKOnly()`), а `parseIpcMetrics` переписан на однопроходное сканирование через `strings.IndexByte` без ежесекундных аллокаций `split`/`map`.

