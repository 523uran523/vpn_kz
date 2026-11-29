package local.kzvk.android;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.VpnService;
import android.os.Build;
import android.os.ParcelFileDescriptor;
import org.json.JSONArray;
import org.json.JSONObject;
import java.util.Locale;
import java.util.concurrent.ScheduledFuture;
import java.util.concurrent.ScheduledThreadPoolExecutor;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

public final class VkVpnService extends VpnService {
    static final String STOP="local.kzvk.android.STOP";
    static final String MODE="local.kzvk.android.MODE";
    static final String AUTO="local.kzvk.android.AUTO";
    static volatile boolean running=false;
    static volatile String state="idle", errorCode="", mode="VK";
    static volatile int channels=0;
    static volatile long tx=0,rx=0,txBps=0,rxBps=0;
    private static volatile VkVpnService activeInstance=null;
    /** Приложения, которые владелец хочет видеть вне туннеля. */
    private static final String[] BYPASS={
        "com.vkontakte.android","com.vk.vkvideo","com.vk.im","ru.vk.store",
        "ru.oneme.app","com.yandex.yamb","ru.yandex.androidkeyboard","ru.yandex.mail",
        "ru.yandex.metro","ru.yandex.music","ru.yandex.rasp","ru.yandex.taxi",
        "ru.yandex.telemost","ru.yandex.translate","ru.yandex.yandexmaps","ru.vkusvill",
    };
    private final ScheduledThreadPoolExecutor worker=new ScheduledThreadPoolExecutor(1);
    private final AtomicBoolean started=new AtomicBoolean(false);
    private final AtomicBoolean ending=new AtomicBoolean(false);
    private ParcelFileDescriptor tunnel;
    private ConnectivityManager connectivity;
    private ConnectivityManager.NetworkCallback callback;
    private Network physical;
    private boolean seenPhysical=false;
    private long lastPathChange=0;
    private long lastAutoSwitch=0;
    private ScheduledFuture<?> pollTask;
    private String loggedState="";
    private String notified="";
    private long lastTx=0,lastRx=0,lastPollTime=0;

    @Override public int onStartCommand(Intent intent,int flags,int startId) {
        if(intent!=null && STOP.equals(intent.getAction())) {
            requestStop(false); return START_NOT_STICKY;
        }
        if(intent!=null && AUTO.equals(intent.getAction())) {
            if(started.get()){try{worker.execute(this::maybeAutoSwitch);}catch(Exception ignored){}}
            return START_NOT_STICKY;
        }
        if(intent!=null && intent.hasExtra(MODE)) mode=intent.getStringExtra(MODE);
        if(!started.compareAndSet(false,true))return START_NOT_STICKY;
        activeInstance=this;
        ending.set(false); state="connecting"; errorCode=""; channels=0; tx=0; rx=0; txBps=0; rxBps=0; lastTx=0; lastRx=0; lastPollTime=0; running=true;
        LogStore.event(this,"connect mode="+mode);
        VpnTileService.refresh(this);
        NotificationManager manager=getSystemService(NotificationManager.class);
        if(manager!=null)manager.createNotificationChannel(new NotificationChannel("vpn","KZ VPN",NotificationManager.IMPORTANCE_LOW));
        try {
            if(Build.VERSION.SDK_INT>=34)startForeground(21,notification("Подключение…"),ServiceInfo.FOREGROUND_SERVICE_TYPE_SYSTEM_EXEMPTED);
            else startForeground(21,notification("Подключение…"));
        } catch(Exception e) { fail("service_failed"); return START_NOT_STICKY; }
        worker.execute(this::connect);
        return START_NOT_STICKY;
    }

    private Notification notification(String text) {
        PendingIntent open=PendingIntent.getActivity(this,0,new Intent(this,MainActivity.class),PendingIntent.FLAG_IMMUTABLE|PendingIntent.FLAG_UPDATE_CURRENT);
        PendingIntent stop=PendingIntent.getService(this,1,new Intent(this,VkVpnService.class).setAction(STOP),PendingIntent.FLAG_IMMUTABLE|PendingIntent.FLAG_UPDATE_CURRENT);
        return new Notification.Builder(this,"vpn").setSmallIcon(R.drawable.ic_vpn)
            .setContentTitle("KZ VPN · "+mode).setContentText(text).setContentIntent(open).setOngoing(true)
            .addAction(new Notification.Action.Builder(R.drawable.ic_vpn,"Отключить",stop).build()).build();
    }

    private void connect() {
        try {
            if(ending.get())return;
            if("KZ".equals(mode)){connectKz();return;}
            String raw=ProfileStore.profile(this);
            if(!NativeBridge.validateProfile(raw).isEmpty()){fail("invalid_profile");return;}
            JSONObject profile=new JSONObject(raw);
            String[] address=profile.getString("address").split("/",2);
            Builder b=new Builder().setSession("VK TCP ×4").setMtu(1280)
                .addAddress(address[0],Integer.parseInt(address[1])).addRoute("0.0.0.0",0);
            bypass(b);
            JSONArray dns=profile.getJSONArray("dns");
            for(int i=0;i<dns.length();i++)b.addDnsServer(dns.getString(i));
            if(Build.VERSION.SDK_INT>=29)b.setMetered(false);
            tunnel=b.establish();
            if(tunnel==null){try{Thread.sleep(800);}catch(Exception ignored){}tunnel=b.establish();}
            if(tunnel==null){fail("permission_required");return;}
            if(ending.get()){cleanup(false);return;}
            activeInstance=this;
            registerNetworkWatch();
            int fd=ParcelFileDescriptor.dup(tunnel.getFileDescriptor()).detachFd();
            if(NativeBridge.start(fd,raw,mode)!=0){fail("native_start_failed");return;}
            schedulePoll();
            LogStore.event(this,"tunnel up mode="+mode);
        } catch(Exception e){fail("service_failed");}
    }

    private void schedulePoll(){
        if(pollTask!=null && !pollTask.isCancelled() && !pollTask.isDone())return;
        pollTask=worker.scheduleAtFixedRate(this::poll,0,1,TimeUnit.SECONDS);
    }

    private void registerNetworkWatch(){
        if(connectivity==null)connectivity=getSystemService(ConnectivityManager.class);
        if(connectivity==null||callback!=null)return;
        callback=new ConnectivityManager.NetworkCallback(){
            @Override public void onAvailable(Network n){updatePhysical();scheduleAutoCheck();}
            @Override public void onLost(Network n){updatePhysical();scheduleAutoCheck();}
            @Override public void onCapabilitiesChanged(Network n,NetworkCapabilities c){updatePhysical();scheduleAutoCheck();}
        };
        try {
            connectivity.registerNetworkCallback(new NetworkRequest.Builder().addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET).addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(),callback);
        } catch(Exception ignored){}
        updatePhysical();
    }

    private void scheduleAutoCheck(){
        try{worker.execute(this::maybeAutoSwitch);}catch(Exception ignored){}
    }

    private void maybeAutoSwitch(){
        if(ending.get()||!started.get()||!ProfileStore.autoMode(this))return;
        String desired=ProfileStore.autoTargetMode(this);
        if(desired.equals(mode))return;
        boolean targetReady="KZ".equals(desired)?ProfileStore.hasKzProfile(this):ProfileStore.hasProfile(this);
        if(!targetReady)return;
        long now=android.os.SystemClock.elapsedRealtime();
        if(now-lastAutoSwitch<3000)return;
        lastAutoSwitch=now;
        LogStore.event(this,"auto switch to "+desired+" ("+(ProfileStore.wifiConnected(this)?"wi-fi":"mobile")+")");
        switchMode(desired);
    }

    private void switchMode(String next){
        if(ending.get()||next.equals(mode))return;
        if(pollTask!=null){pollTask.cancel(false);pollTask=null;}
        mode=next;state="connecting";errorCode="";loggedState="";channels=0;tx=0;rx=0;txBps=0;rxBps=0;lastTx=0;lastRx=0;lastPollTime=0;notified="Переключение режима…";
        NotificationManager manager=getSystemService(NotificationManager.class);
        if(manager!=null)manager.notify(21,notification("Переключение режима…"));
        try{NativeBridge.stop();}catch(Exception ignored){}
        if(tunnel!=null){try{tunnel.close();}catch(Exception ignored){}tunnel=null;}
        connect();
    }

    static boolean protectFd(int fd){
        VkVpnService svc=activeInstance;
        if(svc==null||fd<0)return false;
        try{return svc.protect(fd);}catch(Exception ignored){return false;}
    }

    /** Своё приложение и мессенджеры/VK/Яндекс идут напрямую, мимо туннеля. */
    private void bypass(Builder b){
        try{b.addDisallowedApplication(getPackageName());}catch(Exception ignored){}
        for(String name:BYPASS){
            try{b.addDisallowedApplication(name);}catch(Exception ignored){}
        }
    }

    private void connectKz() throws Exception {
        String raw=ProfileStore.kzProfile(this);
        if(!NativeBridge.validateKZ(raw).isEmpty()){fail("invalid_profile");return;}
        JSONObject cfg=new JSONObject(raw);
        JSONObject tun=null;
        JSONArray inbounds=cfg.optJSONArray("inbounds");
        if(inbounds!=null)for(int i=0;i<inbounds.length();i++){JSONObject in=inbounds.getJSONObject(i);if("tun".equals(in.optString("type"))){tun=in;break;}}
        if(tun==null){fail("invalid_profile");return;}
        int mtu=tun.optInt("mtu",1500);
        Builder b=new Builder().setSession("KZ").setMtu(mtu);
        bypass(b);
        boolean hasV6=false;
        JSONArray addrs=tun.optJSONArray("address");
        if(addrs!=null)for(int i=0;i<addrs.length();i++){
            String value=addrs.getString(i);String[] parts=value.split("/",2);
            if(parts.length!=2)continue;
            b.addAddress(parts[0],Integer.parseInt(parts[1]));
            if(parts[0].indexOf(':')>=0)hasV6=true;
        }
        b.addRoute("0.0.0.0",0);
        if(hasV6)b.addRoute("::",0);
        JSONArray dns=tun.optJSONArray("dns_address");
        boolean hasDns=false;
        if(dns!=null)for(int i=0;i<dns.length();i++){String value=dns.getString(i);if(value.indexOf(':')<0){b.addDnsServer(value);hasDns=true;}}
        if(!hasDns)b.addDnsServer("172.19.0.2");
        if(Build.VERSION.SDK_INT>=29)b.setMetered(false);
        tunnel=b.establish();
        if(tunnel==null){try{Thread.sleep(800);}catch(Exception ignored){}tunnel=b.establish();}
        if(tunnel==null){fail("permission_required");return;}
        if(ending.get()){cleanup(false);return;}
        activeInstance=this;
        registerNetworkWatch();
        int fd=ParcelFileDescriptor.dup(tunnel.getFileDescriptor()).detachFd();
        if(NativeBridge.start(fd,raw,mode)!=0){fail("native_start_failed");return;}
        schedulePoll();
        LogStore.event(this,"tunnel up mode="+mode);
    }

    private synchronized void updatePhysical() {
        if(ending.get() || connectivity==null)return;
        Network choice=connectivity.getActiveNetwork();
        NetworkCapabilities cap=choice==null?null:connectivity.getNetworkCapabilities(choice);
        if(cap==null || cap.hasTransport(NetworkCapabilities.TRANSPORT_VPN)) {
            choice=null;
            for(Network n:connectivity.getAllNetworks()) {
                NetworkCapabilities c=connectivity.getNetworkCapabilities(n);
                if(c!=null && !c.hasTransport(NetworkCapabilities.TRANSPORT_VPN) && c.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) {
                    if(choice==null || c.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED))choice=n;
                    if(c.hasTransport(NetworkCapabilities.TRANSPORT_WIFI) && c.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED))break;
                }
            }
        }
        if(choice==null){setUnderlyingNetworks(null);physical=null;return;}
        if(choice.equals(physical))return;
        boolean changedAfterInitial=seenPhysical; physical=choice; seenPhysical=true;
        setUnderlyingNetworks(new Network[]{choice});
        long now=android.os.SystemClock.elapsedRealtime();
        if(changedAfterInitial && now-lastPathChange>1500){lastPathChange=now;NativeBridge.pathChanged();}
    }

    private void poll() {
        if(ending.get())return;
        try {
            JSONObject s=new JSONObject(NativeBridge.status());
            String next=s.optString("state","error");
            if("error".equals(next)){fail(s.optString("code","native_start_failed"));return;}
            if("idle".equals(next)){requestStop(false);return;}
            if(!next.equals(loggedState)){loggedState=next;LogStore.event(this,"state "+next+" mode="+mode);}
            state=next;
            channels=s.optInt("active_connections",0); tx=s.optLong("tx_bytes",0);rx=s.optLong("rx_bytes",0);
            long now=System.currentTimeMillis();
            String speedTxt="";
            if(lastPollTime>0){
                long dt=now-lastPollTime;
                if(dt>0){
                    long txSpeed=Math.max(0L,((tx-lastTx)*1000L)/dt);
                    long rxSpeed=Math.max(0L,((rx-lastRx)*1000L)/dt);
                    txBps=txSpeed; rxBps=rxSpeed;
                    speedTxt=" · ↑"+fmtSpeed(txSpeed)+"/s ↓"+fmtSpeed(rxSpeed)+"/s";
                }
            }
            lastTx=tx;lastRx=rx;lastPollTime=now;
            String text;
            if("KZ".equals(mode)){
                text="connected".equals(next)?"Подключено"+speedTxt:("reconnecting".equals(next)?"Восстановление соединения…":"Подключение…");
            } else {
                text="connected".equals(next)?"Подключено · каналы "+channels+"/4"+speedTxt:("reconnecting".equals(next)?"Восстановление соединения…":"Подключение…");
            }
            if(!text.equals(notified)){notified=text;getSystemService(NotificationManager.class).notify(21,notification(text));}
        } catch(Exception e){fail("service_failed");}
    }

    private static String fmtSpeed(long bps){if(bps<1024)return bps+" Б";if(bps<1024*1024)return String.format(Locale.US,"%.1f КБ",bps/1024.0);return String.format(Locale.US,"%.1f МБ",bps/1048576.0);}

    private void fail(String code) { errorCode=code;state="error";LogStore.event(this,"error "+code+" mode="+mode);requestStop(true); }
    private void requestStop(boolean keepError) {
        if(ending.compareAndSet(false,true))worker.execute(()->cleanup(keepError));
    }
    private void cleanup(boolean keepError) {
        if(pollTask!=null){pollTask.cancel(false);pollTask=null;}
        if(callback!=null && connectivity!=null){try{connectivity.unregisterNetworkCallback(callback);}catch(Exception ignored){}callback=null;}
        try{NativeBridge.stop();}catch(Exception ignored){}
        if(activeInstance==this)activeInstance=null;
        if(tunnel!=null){try{tunnel.close();}catch(Exception ignored){}tunnel=null;}
        running=false;channels=0;txBps=0;rxBps=0;loggedState="";notified="";
        VpnTileService.refresh(this);
        LogStore.event(this,"stopped mode="+mode+(errorCode.isEmpty()?"":" error="+errorCode));
        if(!keepError){state="idle";errorCode="";}
        stopForeground(STOP_FOREGROUND_REMOVE);
        stopSelf();
    }
    @Override public void onRevoke(){requestStop(false);}
    @Override public void onDestroy(){
        if(ending.compareAndSet(false,true))worker.execute(()->cleanup(false));
        worker.shutdown();
        super.onDestroy();
    }
}
