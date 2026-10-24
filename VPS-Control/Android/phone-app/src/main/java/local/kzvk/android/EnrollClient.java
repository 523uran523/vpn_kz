package local.kzvk.android;

import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Context;
import android.net.Uri;
import android.os.Build;
import android.provider.MediaStore;
import org.json.JSONObject;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.util.Locale;

/** Регистрация устройства через сервис kzvk-enroll: один ключ — один телефон. */
final class EnrollClient {
    static final String BASE="https://kzvk.212-19-134-251.sslip.io:8443";
    static final String SITE=BASE+"/";
    static final String HOST="kzvk.212-19-134-251.sslip.io";

    static final class Failure extends Exception {
        final String code;
        Failure(String code){super(code);this.code=code;}
    }
    static final class Enrolled {
        final String kzProfile,vkProfile,address;
        Enrolled(String kz,String vk,String address){this.kzProfile=kz;this.vkProfile=vk;this.address=address;}
    }

    static Enrolled activate(String key,String callUrl,String deviceKey,String deviceName) throws Failure {
        JSONObject body=new JSONObject();
        try {
            body.put("key",key.trim().toUpperCase(Locale.US));
            body.put("vk_call_url",normalizeCallUrl(callUrl));
            body.put("device_public_key",deviceKey);
            body.put("device_name",deviceName);
        } catch(Exception e) { throw new Failure("invalid_request"); }
        JSONObject answer=post("/api/activate",body,45000);
        JSONObject kz=answer.optJSONObject("kz_profile"),vk=answer.optJSONObject("vk_profile");
        if(kz==null||vk==null)throw new Failure("invalid_answer");
        return new Enrolled(kz.toString(),vk.toString(),answer.optString("address",""));
    }

    private static final String JOIN="https://vk.ru/call/join/";
    private static final String[] JOIN_HOSTS={"https://vk.ru/call/join/","https://vk.com/call/join/","https://m.vk.com/call/join/","https://vk.me/call/join/"};

    /** Приводит ссылку к виду vk.ru: VK отдаёт и vk.com, и vk.me. */
    static String normalizeCallUrl(String value){
        String text=value==null?"":value.trim();
        for(String host:JOIN_HOSTS){
            if(text.regionMatches(true,0,host,0,host.length()))return JOIN+text.substring(host.length());
        }
        return text;
    }

    static boolean validCallUrl(String value){
        String text=normalizeCallUrl(value);
        if(!text.startsWith(JOIN))return false;
        String id=text.substring(JOIN.length());
        return id.length()>=10 && id.length()<=256 && id.matches("[A-Za-z0-9_-]+");
    }

    static boolean validKey(String value){
        return value!=null && value.trim().toUpperCase(Locale.US).matches("KZVK-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}");
    }

    private static JSONObject post(String path,JSONObject body,int readTimeout) throws Failure {
        HttpURLConnection connection=null;
        try {
            connection=(HttpURLConnection)new URL(BASE+path).openConnection();
            connection.setRequestMethod("POST");
            connection.setConnectTimeout(12000);
            connection.setReadTimeout(readTimeout);
            connection.setDoOutput(true);
            connection.setRequestProperty("Content-Type","application/json; charset=utf-8");
            byte[] data=body.toString().getBytes(StandardCharsets.UTF_8);
            connection.setFixedLengthStreamingMode(data.length);
            try(OutputStream out=connection.getOutputStream()){out.write(data);}
            int code=connection.getResponseCode();
            InputStream stream=code>=400?connection.getErrorStream():connection.getInputStream();
            String text=stream==null?"":readAll(stream);
            JSONObject answer=text.isEmpty()?new JSONObject():new JSONObject(text);
            if(code>=400)throw new Failure(answer.optString("error",code==403?"forbidden":"server_error"));
            return answer;
        } catch(Failure e){throw e;}
        catch(Exception e){throw new Failure("network_error");}
        finally{if(connection!=null)connection.disconnect();}
    }

    static String readAll(InputStream input) throws Exception {
        ByteArrayOutputStream out=new ByteArrayOutputStream();
        byte[] buf=new byte[8192];int n;
        while((n=input.read(buf))!=-1)out.write(buf,0,n);
        return new String(out.toByteArray(),StandardCharsets.UTF_8);
    }

    /** Копия профиля в Download/VK Tunnel, чтобы настройки можно было перенести вручную. */
    static String saveCopy(Context c,String name,String content){
        byte[] data=content.getBytes(StandardCharsets.UTF_8);
        if(Build.VERSION.SDK_INT>=29){
            try {
                ContentResolver cr=c.getContentResolver();
                ContentValues values=new ContentValues();
                values.put(MediaStore.Downloads.DISPLAY_NAME,name);
                values.put(MediaStore.Downloads.RELATIVE_PATH,"Download/VK Tunnel/");
                values.put(MediaStore.Downloads.MIME_TYPE,"application/json");
                Uri uri=cr.insert(MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY),values);
                if(uri==null)return null;
                try(OutputStream out=cr.openOutputStream(uri)){if(out==null)return null;out.write(data);}
                return "Download/VK Tunnel/"+name;
            } catch(Exception ignored){return null;}
        }
        try {
            File dir=new File(c.getExternalFilesDir(null),"profiles");
            if(!dir.exists()&&!dir.mkdirs())return null;
            File target=new File(dir,name);
            try(FileOutputStream out=new FileOutputStream(target)){out.write(data);}
            return target.getAbsolutePath();
        } catch(Exception ignored){return null;}
    }

    static String message(String code){
        if("unknown_key".equals(code))return "Ключ не найден. Проверьте ввод.";
        if("key_already_used".equals(code))return "Этот ключ уже использован. Получите новый на сайте.";
        if("key_expired".equals(code))return "Срок действия ключа истёк. Получите новый на сайте.";
        if("invalid_call_url".equals(code))return "Ссылка на звонок VK выглядит неверно.";
        if("invalid_device_key".equals(code))return "Ключ устройства не принят. Перезапустите приложение.";
        if("too_many_devices".equals(code))return "Достигнут лимит устройств на сервере.";
        if("too_many_attempts".equals(code))return "Слишком много попыток. Подождите 5 минут.";
        if("address_pool_exhausted".equals(code))return "На сервере закончились свободные адреса.";
        if("candidate_check_failed".equals(code))return "Сервер отклонил новую конфигурацию.";
        if("kz_restart_failed".equals(code)||"kz_not_active".equals(code)||"kz_users_lost".equals(code))return "Не удалось обновить KZ-сервер.";
        if("vk_backend_restart_failed".equals(code)||"vk_backend_not_active".equals(code)||"vk_peers_lost".equals(code))return "Не удалось обновить VK-сервер.";
        if("unexpected_kz_inbound".equals(code)||"unexpected_kz_users".equals(code)||"unexpected_vk_endpoint".equals(code)||"unexpected_vk_peers".equals(code))return "Конфигурация сервера неожиданно изменилась.";
        if("invalid_answer".equals(code))return "Сервер вернул неполный ответ.";
        if("network_error".equals(code))return "Нет связи с сервером регистрации.";
        if("invalid_request".equals(code))return "Не удалось собрать запрос.";
        return "Регистрация не удалась: "+code;
    }
}
