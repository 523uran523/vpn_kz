package local.kzvk.android;

import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.net.Uri;
import android.os.Build;
import android.provider.Settings;
import org.json.JSONObject;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Locale;

/**
 * Обновление через уже развёрнутый сервис vpn-updates: проверка версии,
 * скачивание APK, контроль SHA-256 и установка. Версии сравниваются только как
 * целые versionCode. APK ставится через PackageInstaller — приложение собирается
 * без androidx, поэтому FileProvider здесь недоступен и не нужен.
 */
final class UpdateChecker {
    /** Отдельный action: его слушает приёмник результата установки. */
    static final String INSTALL_ACTION = "local.kzvk.android.action.INSTALL_RESULT";
    private static final long CACHE_MS = 12L * 60 * 1000;
    private static final long MAX_APK_BYTES = 120L * 1024 * 1024;
    private static final String PREFS = "updates";

    interface Progress { void onProgress(long done, long total); }

    static final class Failure extends Exception {
        final String code;
        Failure(String code) { super(code); this.code = code; }
    }

    static final class Info {
        long latestCode, minSupported;
        String latestName = "", apkUrl = "", sha256 = "", changelog = "";
        boolean update, force;
    }

    static long versionCode(Context c) {
        try {
            PackageInfo info = c.getPackageManager().getPackageInfo(c.getPackageName(), 0);
            return Build.VERSION.SDK_INT >= 28 ? info.getLongVersionCode() : info.versionCode;
        } catch (Exception e) { return 0; }
    }

    static String versionName(Context c) {
        try { return c.getPackageManager().getPackageInfo(c.getPackageName(), 0).versionName; }
        catch (Exception e) { return ""; }
    }

    /**
     * GET /api/updates/check. Результат кешируется на CACHE_MS: сервер отдаёт
     * не больше RATE_LIMIT запросов в минуту на адрес, а экран настроек
     * открывают часто.
     */
    static Info check(Context c, boolean force) throws Failure {
        if (!force) { Info cached = cached(c); if (cached != null) return cached; }
        long current = versionCode(c);
        JSONObject answer = get(EnrollClient.BASE + "/api/updates/check?app_id="
            + c.getPackageName() + "&version_code=" + current);
        Info info = new Info();
        info.latestCode = answer.optLong("latest_version_code", current);
        info.latestName = answer.optString("latest_version_name", "");
        info.minSupported = answer.optLong("min_supported_version_code", 0);
        info.apkUrl = answer.optString("apk_url", "");
        info.sha256 = answer.optString("sha256", "").toLowerCase(Locale.US);
        info.changelog = answer.optString("changelog", "");
        info.update = answer.optBoolean("update_available", current < info.latestCode);
        info.force = answer.optBoolean("force_update", current < info.minSupported);
        // APK обязан приходить с того же сервера, что и регистрация.
        if (info.update && !info.apkUrl.startsWith(EnrollClient.BASE + "/apk/")) throw new Failure("unsafe_apk_url");
        store(c, info);
        return info;
    }

    /** Кешированный результат, если он ещё не устарел. */
    static Info cached(Context c) {
        SharedPreferences p = c.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        if (System.currentTimeMillis() - p.getLong("time", 0) > CACHE_MS) return null;
        Info info = new Info();
        info.latestCode = p.getLong("latest_code", 0);
        info.minSupported = p.getLong("min_supported", 0);
        info.latestName = p.getString("latest_name", "");
        info.apkUrl = p.getString("apk_url", "");
        info.sha256 = p.getString("sha256", "");
        info.changelog = p.getString("changelog", "");
        info.update = p.getBoolean("update", false);
        info.force = p.getBoolean("force", false);
        return info.latestCode == 0 ? null : info;
    }

    private static void store(Context c, Info info) {
        c.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
            .putLong("time", System.currentTimeMillis())
            .putLong("latest_code", info.latestCode)
            .putLong("min_supported", info.minSupported)
            .putString("latest_name", info.latestName)
            .putString("apk_url", info.apkUrl)
            .putString("sha256", info.sha256)
            .putString("changelog", info.changelog)
            .putBoolean("update", info.update)
            .putBoolean("force", info.force)
            .apply();
    }

    /** Подзаголовок строки «Обновление» в настройках: без сети отвечает по кешу. */
    static String summary(Context c) {
        Info info = cached(c);
        if (info == null) return "Текущая версия " + versionName(c) + " · проверка на сервере";
        if (info.force) return "Требуется обязательное обновление до " + info.latestName;
        if (info.update) return "Доступна версия " + info.latestName;
        return "Установлена актуальная версия " + versionName(c);
    }

    /** Скачивает APK во внутренний кеш и проверяет SHA-256 до установки. */
    static File download(Context c, Info info, Progress progress) throws Failure {
        if (info.apkUrl.isEmpty()) throw new Failure("missing_apk_url");
        if (info.sha256.length() != 64) throw new Failure("missing_sha256");
        File dir = new File(c.getCacheDir(), "updates");
        if (!dir.exists() && !dir.mkdirs()) throw new Failure("storage_unavailable");
        File[] stale = dir.listFiles();
        if (stale != null) for (File old : stale) if (old.isFile()) old.delete();
        File target = new File(dir, "update.apk");
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(info.apkUrl).openConnection();
            connection.setConnectTimeout(15000);
            connection.setReadTimeout(30000);
            int code = connection.getResponseCode();
            if (code != 200) throw new Failure("download_" + code);
            long total = connection.getContentLengthLong();
            MessageDigest digest = MessageDigest.getInstance("SHA-256");
            long done = 0, reported = 0;
            byte[] buffer = new byte[32768];
            try (InputStream in = connection.getInputStream(); OutputStream out = new FileOutputStream(target)) {
                int read;
                while ((read = in.read(buffer)) != -1) {
                    out.write(buffer, 0, read);
                    digest.update(buffer, 0, read);
                    done += read;
                    if (done > MAX_APK_BYTES || (total > MAX_APK_BYTES)) throw new Failure("apk_too_large");
                    long now = System.currentTimeMillis();
                    if (progress != null && (now - reported >= 200 || done == total)) {
                        reported = now;
                        progress.onProgress(done, total);
                    }
                }
            }
            if (!hex(digest.digest()).equalsIgnoreCase(info.sha256)) {
                target.delete();
                throw new Failure("sha256_mismatch");
            }
            return target;
        } catch (Failure e) { throw e; }
        catch (Exception e) { target.delete(); throw new Failure("download_failed"); }
        finally { if (connection != null) connection.disconnect(); }
    }

    /**
     * Установка без FileProvider: APK копируется в сессию PackageInstaller,
     * а результат приходит в приёмник, привязанный к token.
     */
    static void install(Context c, File apk, PendingIntent token) throws Failure {
        if (!apk.isFile() || apk.length() < 1024) throw new Failure("apk_missing");
        PackageInstaller installer = c.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params =
            new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        int id;
        try { id = installer.createSession(params); }
        catch (Exception e) { throw new Failure("session_failed"); }
        try (PackageInstaller.Session session = installer.openSession(id)) {
            try (InputStream in = new FileInputStream(apk);
                 OutputStream out = session.openWrite(apk.getName(), 0, apk.length())) {
                byte[] buffer = new byte[65536];
                int read;
                while ((read = in.read(buffer)) != -1) out.write(buffer, 0, read);
                session.fsync(out);
            }
            session.commit(token.getIntentSender());
        } catch (Exception e) {
            // Сессию нужно закрыть явно, иначе телефон сохранит неиспользуемый пакет.
            try (PackageInstaller.Session session = installer.openSession(id)) { session.abandon(); }
            catch (Exception ignored) {}
            throw new Failure("install_failed");
        }
    }

    static PendingIntent installToken(Context c) {
        Intent intent = new Intent(INSTALL_ACTION).setPackage(c.getPackageName());
        int flags = PendingIntent.FLAG_UPDATE_CURRENT | PendingIntent.FLAG_IMMUTABLE;
        return PendingIntent.getBroadcast(c, (int) (System.currentTimeMillis() % 100000), intent, flags);
    }

    /** На Android O+ установка из неизвестных источников включается владельцем в системных настройках. */
    static boolean canInstall(Context c) {
        try { return c.getPackageManager().canRequestPackageInstalls(); }
        catch (Exception e) { return false; }
    }

    static Intent permissionIntent(Context c) {
        return new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES, Uri.parse("package:" + c.getPackageName()))
            .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
    }

    static String volume(long bytes) {
        if (bytes < 1024) return bytes + " Б";
        if (bytes < 1024 * 1024) return String.format(Locale.US, "%.0f КБ", bytes / 1024.0);
        return String.format(Locale.US, "%.1f МБ", bytes / 1048576.0);
    }

    private static JSONObject get(String url) throws Failure {
        HttpURLConnection connection = null;
        try {
            connection = (HttpURLConnection) new URL(url).openConnection();
            connection.setRequestMethod("GET");
            connection.setConnectTimeout(5000);
            connection.setReadTimeout(5000);
            int code = connection.getResponseCode();
            InputStream stream = code >= 400 ? connection.getErrorStream() : connection.getInputStream();
            String text = stream == null ? "" : EnrollClient.readAll(stream);
            JSONObject answer = text.isEmpty() ? new JSONObject() : new JSONObject(text);
            if (code == 404) throw new Failure("app_not_found");
            if (code == 429) throw new Failure("too_many_attempts");
            if (code >= 400) throw new Failure("server_error");
            return answer;
        } catch (Failure e) { throw e; }
        catch (Exception e) { throw new Failure("network_error"); }
        finally { if (connection != null) connection.disconnect(); }
    }

    private static String hex(byte[] raw) {
        StringBuilder text = new StringBuilder(raw.length * 2);
        for (byte b : raw) text.append(Character.forDigit((b >> 4) & 15, 16)).append(Character.forDigit(b & 15, 16));
        return text.toString();
    }

    static String message(String code) {
        if ("network_error".equals(code)) return "Сервер обновлений недоступен. VPN продолжает работать.";
        if ("app_not_found".equals(code)) return "Для этой версии приложения обновление ещё не опубликовано.";
        if ("too_many_attempts".equals(code)) return "Слишком много проверок. Повторите через минуту.";
        if ("missing_apk_url".equals(code)) return "Сервер не прислал ссылку на установочный файл.";
        if ("missing_sha256".equals(code)) return "Сервер не прислал контрольную сумму — установка запрещена.";
        if ("unsafe_apk_url".equals(code)) return "Сервер прислал недоверенную ссылку, обновление отклонено.";
        if ("sha256_mismatch".equals(code)) return "Файл не совпал с контрольной суммой и удалён. Попробуйте ещё раз.";
        if ("apk_too_large".equals(code)) return "Установочный файл подозрительно большой, обновление отклонено.";
        if ("download_failed".equals(code)) return "Не удалось скачать обновление. Проверьте связь.";
        if ("storage_unavailable".equals(code)) return "Нет места во внутренней памяти телефона.";
        if ("apk_missing".equals(code)) return "Скачанный файл потерян. Проверьте обновление заново.";
        if ("session_failed".equals(code)) return "Android не создал сессию установки.";
        if ("install_failed".equals(code)) return "Android отклонил установку. Попробуйте ещё раз.";
        if ("install_denied".equals(code)) return "Установка не разрешена. Включите «Неизвестные источники» для VK Tunnel.";
        return "Обновление не выполнено: " + code;
    }
}
