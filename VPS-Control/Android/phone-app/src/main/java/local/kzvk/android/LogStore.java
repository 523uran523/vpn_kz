package local.kzvk.android;

import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.ContentValues;
import android.content.Context;
import android.database.Cursor;
import android.net.Uri;
import android.os.Build;
import android.provider.MediaStore;
import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.text.SimpleDateFormat;
import java.util.Date;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

final class LogStore {
    private static final String FOLDER="Download/VK Tunnel";
    private static final String PREFIX="vktunnel-";
    private static final long DAY=24L*60*60*1000;
    private static final long MAX_BYTES=512*1024;
    private static final ExecutorService io=Executors.newSingleThreadExecutor();
    private static long lastCleanup=0,written=0;
    private static Uri currentUri=null;
    private static String currentDay=null;

    static void event(Context c,String text){
        final Context app=c.getApplicationContext();
        final String line=new SimpleDateFormat("yyyy-MM-dd HH:mm:ss",Locale.US).format(new Date())+"  "+text+"\n";
        try{io.execute(()->write(app,line));}catch(Exception ignored){}
    }
    private static String day(){return new SimpleDateFormat("yyyy-MM-dd",Locale.US).format(new Date());}

    private static void write(Context c,String line){
        if(Build.VERSION.SDK_INT<29){writeLegacy(c,line);return;}
        try {
            ContentResolver cr=c.getContentResolver();
            String today=day();
            if(!today.equals(currentDay)){currentDay=today;currentUri=null;lastCleanup=0;written=0;}
            cleanup(cr,today);
            if(written>MAX_BYTES)return;
            written+=line.length();
            if(currentUri==null){
                currentUri=ensureFile(cr,PREFIX+today+".log");
                if(currentUri==null)return;
            }
            append(cr,currentUri,line);
        } catch(Exception ignored){}
    }
    private static Uri ensureFile(ContentResolver cr,String name) throws Exception {
        Uri collection=MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
        try(Cursor cur=cr.query(collection,new String[]{MediaStore.Downloads._ID},MediaStore.Downloads.DISPLAY_NAME+" LIKE ? AND "+MediaStore.Downloads.RELATIVE_PATH+"=?",new String[]{name+"%",FOLDER+"/"},null)){
            if(cur!=null&&cur.moveToFirst())return ContentUris.withAppendedId(collection,cur.getLong(0));
        }
        ContentValues values=new ContentValues();
        values.put(MediaStore.Downloads.DISPLAY_NAME,name);
        values.put(MediaStore.Downloads.RELATIVE_PATH,FOLDER+"/");
        values.put(MediaStore.Downloads.IS_PENDING,1);
        Uri uri=cr.insert(collection,values);
        if(uri==null)throw new Exception("insert_failed");
        values.clear();
        values.put(MediaStore.Downloads.IS_PENDING,0);
        cr.update(uri,values,null,null);
        return uri;
    }
    private static void append(ContentResolver cr,Uri uri,String line){
        try(OutputStream out=cr.openOutputStream(uri,"wa")){
            if(out==null)throw new Exception("append_failed");
            out.write(line.getBytes(StandardCharsets.UTF_8));
        } catch(Exception e){currentUri=null;}
    }
    private static void cleanup(ContentResolver cr,String today){
        long now=System.currentTimeMillis();
        if(lastCleanup>0&&now-lastCleanup<DAY)return;
        lastCleanup=now;
        Uri collection=MediaStore.Downloads.getContentUri(MediaStore.VOLUME_EXTERNAL_PRIMARY);
        try(Cursor cur=cr.query(collection,new String[]{MediaStore.Downloads._ID,MediaStore.Downloads.DISPLAY_NAME},MediaStore.Downloads.RELATIVE_PATH+"=?",new String[]{FOLDER+"/"},null)){
            if(cur==null)return;
            while(cur.moveToNext()){
                String name=cur.getString(1);
                if(name==null||!name.startsWith(PREFIX))continue;
                if(name.startsWith(PREFIX+today))continue;
                try{cr.delete(ContentUris.withAppendedId(collection,cur.getLong(0)),null,null);}catch(Exception ignored){}
            }
        } catch(Exception ignored){}
    }
    private static void writeLegacy(Context c,String line){
        try {
            File dir=new File(c.getExternalFilesDir(null),"logs");
            if(!dir.exists())dir.mkdirs();
            if(written>MAX_BYTES)return;
            written+=line.length();
            try(FileOutputStream out=new FileOutputStream(new File(dir,PREFIX+day()+".log"),true)){out.write(line.getBytes(StandardCharsets.UTF_8));}
            long now=System.currentTimeMillis();
            if(lastCleanup==0||now-lastCleanup>=DAY){
                lastCleanup=now;
                File[] files=dir.listFiles();
                if(files!=null)for(File f:files)if(f.isFile()&&f.getName().startsWith(PREFIX)&&!f.getName().startsWith(PREFIX+day()))f.delete();
            }
        } catch(Exception ignored){}
    }
}
