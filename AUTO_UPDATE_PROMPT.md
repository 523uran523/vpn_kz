# VPN / VK Tunnel: автообновление через уже развернутый единый сервер

## 0. Статус инфраструктуры

Серверная часть **полностью развёрнута и проверена** на `212.19.134.251`.
Android-приложению VK Tunnel ничего настраивать на сервере не нужно.

Базовый URL:
```text
https://kzvk.212-19-134-251.sslip.io:8443
```

Endpoint:
```text
GET /api/updates/check?app_id={app_id}&version_code={current_version_code}
```

APK:
```text
GET /apk/{file.apk}
```

## 1. Идентификаторы приложения

- Основной App ID: `local.kzvk.android`
- Тестовый App ID: `local.kzvk.android.test`
- Опубликованная версия: `0.1.7`, versionCode `8`
- SHA-256: `813b14621aabd041f36eddd3ac48a32becbd600d121de939d3f9c511a4b52487`
- `min_supported_version_code`: `7`
- Текущая версия проекта: `0.1.7`, versionCode `8`
- Проект Android: `C:\Users\523ur\Documents\MyProjects\VPN\android\phone-app`
- Manifest: `android/phone-app/src/main/AndroidManifest.xml`
- Сборка: `android/Build.ps1`

## 2. Задача для клиента (native Java, без Flutter-пакетов)

1. Добавить кнопку «Проверить обновления» в экран настроек/меню или отдельный диалог.
2. Получить текущий `versionCode` и `packageName`:
   ```java
   PackageInfo info = getPackageManager().getPackageInfo(getPackageName(), 0);
   long currentCode = (Build.VERSION.SDK_INT >= 28)
       ? info.getLongVersionCode()
       : info.versionCode;
   String appId = getPackageName();
   ```
3. Выполнить GET с таймаутами 5 сек к единому endpoint.
4. Распарсить JSON и сравнивать только целые `versionCode`:
   - `current < min_supported_version_code` => force update, нельзя закрыть;
   - `current < latest_version_code` => «Обновить до vX.Y.Z»;
   - иначе «Установлена актуальная версия».
5. При обновлении скачать APK через `DownloadManager` или `HttpURLConnection` в app-specific storage.
6. Перед установкой проверить SHA-256 скачанного файла:
   - если не совпал — удалить файл и показать ошибку;
   - если совпал — запустить установку через `Intent.ACTION_VIEW` с `FileProvider`.
7. Добавить разрешения и FileProvider:
   - `INTERNET`
   - `REQUEST_INSTALL_PACKAGES`
   - `androidx.core.content.FileProvider`
8. При недоступности сервера показать сообщение, VPN должен продолжать работать.
9. Кешировать результат проверки на 10–15 минут.

## 3. AndroidManifest (ориентир)

```xml
<uses-permission android:name="android.permission.INTERNET" />
<uses-permission android:name="android.permission.REQUEST_INSTALL_PACKAGES" />

<application ...>
  <provider
      android:name="androidx.core.content.FileProvider"
      android:authorities="local.kzvk.android.fileprovider"
      android:exported="false"
      android:grantUriPermissions="true">
    <meta-data
        android:name="android.support.FILE_PROVIDER_PATHS"
        android:resource="@xml/file_paths" />
  </provider>
</application>
```

`android/phone-app/src/main/res/xml/file_paths.xml`:

```xml
<?xml version="1.0" encoding="utf-8"?>
<paths xmlns:android="http://schemas.android.com/apk/res/android">
    <external-cache-path name="updates" path="." />
    <cache-path name="updates_cache" path="." />
</paths>
```

## 4. Установка APK

```java
File apk = new File(context.getCacheDir(), "updates/vk-tunnel-latest.apk");
Uri apkUri = FileProvider.getUriForFile(context, "local.kzvk.android.fileprovider", apk);
Intent intent = new Intent(Intent.ACTION_VIEW);
intent.setDataAndType(apkUri, "application/vnd.android.package-archive");
intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
context.startActivity(intent);
```

Проверка установки из неизвестных источников:

```java
if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
    boolean allowed = context.getPackageManager().canRequestPackageInstalls();
}
```

## 5. Заливка новой APK на сервер

Для основной и тестовой сборки процесс одинаковый, различается `app_id`.

1. Поднять `android:versionCode` / `android:versionName` в `AndroidManifest.xml`.
2. Собрать:

```powershell
powershell -ExecutionPolicy Bypass -File android\Build.ps1
```

3. Скопировать APK на сервер:

```bash
scp android/.build/run-*/VK-Tunnel-*-arm64.apk \
  root@212.19.134.251:/var/lib/vpn-updates/incoming/
```

4. Опубликовать основную сборку:

```bash
ssh root@212.19.134.251 "python3 /opt/vpn-updates/apk-updates.py --publish \
  --app-id local.kzvk.android \
  --apk /var/lib/vpn-updates/incoming/VK-Tunnel-0.1.8-arm64.apk \
  --version-code 9 \
  --version-name 0.1.8 \
  --min-supported 7 \
  --changelog 'Описание изменений' \
  --apk-name vk-tunnel-v0.1.8.apk"
```

5. Опубликовать тестовую сборку:

```bash
ssh root@212.19.134.251 "python3 /opt/vpn-updates/apk-updates.py --publish \
  --app-id local.kzvk.android.test \
  --apk /var/lib/vpn-updates/incoming/VK-Tunnel-0.1.8-test-arm64.apk \
  --version-code 9 \
  --version-name 0.1.8 \
  --min-supported 1 \
  --changelog 'Тестовая сборка' \
  --apk-name vk-tunnel-test-v0.1.8.apk"
```

6. Проверить:

```bash
curl "https://kzvk.212-19-134-251.sslip.io:8443/api/updates/check?app_id=local.kzvk.android&version_code=8"
```

## 6. Тестирование

- равные версии => актуальная;
- новая версия => кнопка обновления;
- `current < min_supported` => force update;
- неверный SHA => файл удаляется, ошибка;
- сервер недоступен => сообщение, VPN работает;
- кеш 10–15 минут.

Сравнивать только `versionCode` как целые числа.

## 7. Сервер уже проверен

- сервис `vpn-updates` active;
- Caddy проксирует `/api/updates/*` и `/apk/*`;
- VK Tunnel опубликован с реальным SHA-256;
- enrollment на 8099 не сломан.

Безопасность: HTTPS only, нет секретов в APK, проверка SHA перед установкой, FileProvider, rate limit, не логировать URL с секретами.
## 9. Хранение на сервере

При публикации новой версии сервер автоматически удаляет предыдущий APK того же pp_id. Поэтому на VPS хранится только актуальный APK каждого приложения; старые релизы не накапливаются.