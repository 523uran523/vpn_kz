package local.kzvk.android;

import android.content.Context;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.AtomicFile;
import org.json.JSONObject;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.Arrays;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

final class ProfileStore {
    private static final String ALIAS="kzvk.profile.v1";
    private static SecretKey key() throws Exception {
        KeyStore store=KeyStore.getInstance("AndroidKeyStore");
        store.load(null);
        if (store.containsAlias(ALIAS)) return (SecretKey)store.getKey(ALIAS,null);
        KeyGenerator gen=KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES,"AndroidKeyStore");
        gen.init(new KeyGenParameterSpec.Builder(ALIAS,KeyProperties.PURPOSE_ENCRYPT|KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).setKeySize(256).build());
        return gen.generateKey();
    }
    private static File file(Context c,String name) { return new File(c.getNoBackupFilesDir(),name+".encrypted"); }
    private static void write(Context c,String name,String raw) throws Exception {
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE,key());
        byte[] iv=cipher.getIV(), data=cipher.doFinal(raw.getBytes(StandardCharsets.UTF_8));
        AtomicFile out=new AtomicFile(file(c,name));
        FileOutputStream stream=null;
        try {
            stream=out.startWrite();
            stream.write(iv.length); stream.write(iv); stream.write(data);
            out.finishWrite(stream);
        } catch(Exception e) { if(stream!=null)out.failWrite(stream); throw e; }
    }
    private static String read(Context c,String name) throws Exception {
        byte[] raw;
        try(FileInputStream in=new AtomicFile(file(c,name)).openRead()) { raw=readLimited(in,65600); }
        if(raw.length<30 || raw[0]!=12)throw new Exception("encrypted_profile_invalid");
        Cipher cipher=Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.DECRYPT_MODE,key(),new GCMParameterSpec(128,Arrays.copyOfRange(raw,1,13)));
        return new String(cipher.doFinal(Arrays.copyOfRange(raw,13,raw.length)),StandardCharsets.UTF_8);
    }
    static byte[] readLimited(InputStream input,int limit) throws Exception {
        ByteArrayOutputStream out=new ByteArrayOutputStream(); byte[] buf=new byte[4096]; int n;
        while((n=input.read(buf))!=-1) { if(out.size()+n>limit)throw new Exception("profile_too_large"); out.write(buf,0,n); }
        return out.toByteArray();
    }
    static synchronized void ensureIdentity(Context c) throws Exception {
        JSONObject identity;
        if(file(c,"identity").exists())identity=new JSONObject(read(c,"identity"));
        else {
            identity=new JSONObject(NativeBridge.generateKeys());
            if(identity.optString("private_key").length()!=44 || identity.optString("public_key").length()!=44)throw new Exception("keygen_failed");
            write(c,"identity",identity.toString());
        }
        try(FileOutputStream out=c.openFileOutput("public-key.txt",Context.MODE_PRIVATE)) {
            out.write((identity.getString("public_key")+"\n").getBytes(StandardCharsets.US_ASCII));
        }
    }
    static synchronized String importProfile(Context c,String raw) throws Exception {
        String trimmed=raw==null?"":raw.trim();
        if(trimmed.startsWith("{")) {
            JSONObject probe;
            try { probe=new JSONObject(trimmed); } catch(Exception e) { throw new Exception("invalid_profile"); }
            if(probe.has("inbounds")||probe.has("outbounds")) { importKzProfile(c,trimmed); return "KZ"; }
        }
        ensureIdentity(c);
        JSONObject profile=new JSONObject(trimmed);
        if(!profile.has("private_key"))profile.put("private_key",new JSONObject(read(c,"identity")).getString("private_key"));
        String complete=profile.toString();
        if(!NativeBridge.validateProfile(complete).isEmpty())throw new Exception("invalid_profile");
        write(c,"profile",complete);
        return "VK";
    }
    static synchronized void importKzProfile(Context c,String raw) throws Exception {
        if(raw==null||raw.trim().isEmpty())throw new Exception("invalid_profile");
        String error=NativeBridge.validateKZ(raw);
        if(error!=null && !error.isEmpty())throw new Exception("invalid_profile");
        write(c,"kzprofile",raw.trim());
    }
    static synchronized String publicKey(Context c) throws Exception {
        ensureIdentity(c);
        return new JSONObject(read(c,"identity")).getString("public_key");
    }
    static synchronized String profile(Context c) throws Exception { return read(c,"profile"); }
    static synchronized boolean hasProfile(Context c) { return file(c,"profile").isFile(); }
    static synchronized String kzProfile(Context c) throws Exception { return read(c,"kzprofile"); }
    static synchronized boolean hasKzProfile(Context c) { return file(c,"kzprofile").isFile(); }

    static boolean autoMode(Context c){return c.getSharedPreferences("kzvk",Context.MODE_PRIVATE).getBoolean("auto_mode",false);}
    static void setAutoMode(Context c,boolean value){c.getSharedPreferences("kzvk",Context.MODE_PRIVATE).edit().putBoolean("auto_mode",value).apply();}
    static boolean wifiConnected(Context c){
        ConnectivityManager cm=(ConnectivityManager)c.getSystemService(Context.CONNECTIVITY_SERVICE);
        if(cm==null)return false;
        try {
            for(Network n:cm.getAllNetworks()){
                NetworkCapabilities caps=cm.getNetworkCapabilities(n);
                if(caps!=null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) && caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET) && caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN))return true;
            }
        } catch(Exception ignored){}
        return false;
    }
    static String autoDesiredMode(Context c){return wifiConnected(c)?"KZ":"VK";}
    static String autoTargetMode(Context c){
        String desired=autoDesiredMode(c);
        if("KZ".equals(desired)){if(hasKzProfile(c))return desired;if(hasProfile(c))return "VK";return desired;}
        if(hasProfile(c))return desired;if(hasKzProfile(c))return "KZ";return desired;
    }
}
