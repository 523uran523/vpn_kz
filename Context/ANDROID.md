# Android-клиент — текущая эталонная сборка

Обновлено 19.10.2026. Перед работой читать `../AGENTS.md` и
`../PROJECT-CONTEXT.md`. **VPN на телефоне агент не включает и не проверяет.**

## Установленная версия

- Приложение: `VK Tunnel`, package `local.kzvk.android`.
- versionName `0.1.6`, versionCode `7`, minSdk 26 (Android 8), targetSdk 35,
  arm64-v8a.
- APK: `VPS-Control\Android\Releases\0.1.6\VK-Tunnel-0.1.6-arm64.apk`,
  16 114 568 байт.
- SHA256: `20626D180BDD469F1B47EE0B1C5DE25888D9BC08DFF0CE87EF1910864AD17890`.
- Рядом `.idsig`; APK development-signed/debuggable.

Профили KZ и VK импортированы в приложение. Агент не нажимал Connect и не
выполнял сетевых испытаний. Владелец должен сам включить VPN на телефоне и
проверить KZ на Wi-Fi и VK на мобильной сети.

## Что удалено

- Старые APK `0.1.0` и `0.1.1` удалены из `Android\Releases`.
- `Android\.build` удалён после сохранения APK 0.1.6; пересоздаётся сборкой.
- Старый macOS/iPhone handoff в `Delivery` удалён; iOS — отдельное
  направление в `VPS-Control\iPhone`.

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

- `Android/Build.ps1` — основной build; использует `phone-app`.
- `Android/Check-Java.ps1`, `Install-Tools.ps1` — вспомогательные.
  `Install-Tools.ps1` скачивает JDK/SDK/NDK в `.tools`; текущий комплект уже
  установлен.
  Старые `Pack-Release.ps1`/`Pack-PreparedRelease.ps1` удалены: они были
  привязаны к исчезнувшим `.build`-каталогам 0.1.0/0.1.1.
- Для PowerShell-скриптов Android может требоваться PowerShell 7; не
  подменять toolchain и не запускать сборку без задачи.
- `Android/.build` — regenerable cache; в эталонном дереве его нет.
- Не перезаписывать `Releases/0.1.6`.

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
