# Self-hosted APK update service

Единая серверная система обновлений для всех четырёх приложений:

- `com.mastersapp.masters` (Masters)
- `com.readingapp.reading` (Reading)
- `com.meaxis.app` (MeAxis)
- `local.kzvk.android` (VK Tunnel)
- `local.kzvk.android.test` (VK Tunnel Test, optional)

## Единый стек и единое место

- Сервис: Python 3 stdlib, как остальные серверные юниты VPN (`kzvk-enroll`).
- Reverse proxy / HTTPS: Caddy на `https://kzvk.212-19-134-251.sslip.io:8443`.
- Хранилище: `/var/lib/vpn-updates`
  - манифест: `/var/lib/vpn-updates/manifest.json`
  - APK: `/var/lib/vpn-updates/apk/`
- Идентификация приложения: `app_id` (= Android `packageName` из `package_info_plus` / native manifest).
- Сравнение версий только по `versionCode` (`int`).
- Целостность: обязательный `sha256` в манифесте.

## Эндпоинты

```text
GET  /api/updates/check?app_id={app_id}&version_code={current_version_code}
GET  /apk/{file.apk}
GET  /healthz
POST /api/updates/publish   (только с X-Admin-Secret)
```

Запрос:

```text
GET /api/updates/check?app_id=com.readingapp.reading&version_code=1
```

Ответ:

```json
{
  "app_id": "com.readingapp.reading",
  "latest_version_code": 2,
  "latest_version_name": "0.2.0",
  "min_supported_version_code": 1,
  "apk_url": "https://kzvk.212-19-134-251.sslip.io:8443/apk/reading-v0.2.0.apk",
  "sha256": "...",
  "changelog": "...",
  "force_update": false,
  "update_available": true
}
```

## Установка на сервер

```bash
sudo mkdir -p /opt/vpn-updates
sudo cp server/updates/* /opt/vpn-updates/
sudo bash /opt/vpn-updates/install.sh
# merge Caddyfile.snippet into Caddy config, then:
sudo systemctl reload caddy
```

Если нужен HTTP publish endpoint:

```bash
sudo systemctl edit vpn-updates.service
# add Environment=VPN_UPDATES_ADMIN_SECRET=... (32+ bytes)
sudo systemctl restart vpn-updates.service
```

## Заливка новой APK (основной способ)

1. Собрать локально подписанный/unsigned APK (каждое приложение — свой Gradle/Flutter build).
2. Скопировать APK на сервер:

```bash
scp app-release.apk root@212.19.134.251:/var/lib/vpn-updates/incoming/
```

3. На сервере опубликовать:

```bash
python3 /opt/vpn-updates/apk-updates.py --publish \
  --app-id com.readingapp.reading \
  --apk /var/lib/vpn-updates/incoming/app-release.apk \
  --version-code 2 \
  --version-name 0.2.0 \
  --min-supported 1 \
  --changelog "Исправления и улучшения."
```

Скрипт сам:

- проверяет `app_id` и имя файла;
- удаляет предыдущий APK того же `app_id`, чтобы на сервере не накапливались старые релизы;
- копирует новый APK в `/var/lib/vpn-updates/apk/`;
- считает SHA-256;
- обновляет `manifest.json`;
- делает атомарную запись.

4. Проверить:

```bash
curl "https://kzvk.212-19-134-251.sslip.io:8443/api/updates/check?app_id=com.readingapp.reading&version_code=1"
curl -I "https://kzvk.212-19-134-251.sslip.io:8443/apk/reading-v0.2.0.apk"
```

## HTTP publish (альтернатива)

```bash
base64 -w 0 app-release.apk > app.b64
curl -X POST https://kzvk.212-19-134-251.sslip.io:8443/api/updates/publish \
  -H 'Content-Type: application/json' \
  -H "X-Admin-Secret: $SECRET" \
  -d '{"app_id":"com.readingapp.reading","version_code":2,"latest_version_name":"0.2.0","min_supported_version_code":1,"changelog":"...","apk_base64":"'$(cat app.b64)'"}'
```

Для больших APK предпочтителен CLI-способ: меньше памяти и проще.

## Тесты

```bash
cd server/updates
python -m pytest -q   # or
python -m unittest tests.test_store -v
```

## Правила для всех четырёх приложений

1. `app_id` всегда равен Android `packageName` (`com...`).
2. Версии сравниваются только по `versionCode` (int).
3. Перед установкой клиент обязан проверить SHA-256.
4. Force update = `current_version_code < min_supported_version_code`.
5. Не хранить токены/секреты в APK: все секреты только на сервере.
6. Один и тот же endpoint `/api/updates/check` для всех приложений.
7. APK хранятся только в `/var/lib/vpn-updates/apk`, манифест один.
8. Клиент должен кешировать ответ хотя бы на 10–15 минут.
