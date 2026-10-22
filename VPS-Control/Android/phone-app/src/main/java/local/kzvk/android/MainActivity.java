package local.kzvk.android;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.Intent;
import android.graphics.Color;
import android.graphics.Typeface;
import android.graphics.drawable.ColorDrawable;
import android.graphics.drawable.GradientDrawable;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.net.VpnService;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;
import org.json.JSONObject;
import java.io.InputStream;
import java.io.File;
import java.io.FileInputStream;
import java.nio.charset.StandardCharsets;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

public final class MainActivity extends Activity {
    private final Handler handler=new Handler(Looper.getMainLooper());
    private final ExecutorService io=Executors.newSingleThreadExecutor();
    private final Runnable refresh=new Runnable(){public void run(){render();handler.postDelayed(this,800);}};
    private boolean ready=false,initializing=true;

    private LinearLayout root;
    private ImageView gearIcon;
    private PowerButtonView powerButton;
    private TextView powerLabel;
    private LinearLayout modeContainer;
    private ModeSwitchView modeSwitch;
    private TextView statusText;
    private TextView detailText;
    private TextView statsHint;

    private String currentMode="VK";
    private boolean modeInitialized=false;
    private ConnectivityManager.NetworkCallback autoWatch;

    private int dp(int value){return Math.round(value*getResources().getDisplayMetrics().density);}

    @Override public void onCreate(Bundle stateBundle){
        super.onCreate(stateBundle);
        ScrollView scroll=new ScrollView(this);scroll.setFillViewport(true);scroll.setBackgroundColor(Color.rgb(12,20,35));
        root=new LinearLayout(this);root.setOrientation(LinearLayout.VERTICAL);root.setPadding(dp(28),dp(28),dp(28),dp(24));
        scroll.addView(root);setContentView(scroll);
        root.setOnApplyWindowInsetsListener((view,insets)->{
            int top=insets.getSystemWindowInsetTop(),bottom=insets.getSystemWindowInsetBottom();
            view.setPadding(dp(28),dp(28)+top,dp(28),dp(24)+bottom);return insets;
        });root.requestApplyInsets();

        LinearLayout topBar=new LinearLayout(this);topBar.setOrientation(LinearLayout.HORIZONTAL);topBar.setGravity(Gravity.CENTER_VERTICAL|Gravity.END);
        topBar.setLayoutParams(new LinearLayout.LayoutParams(-1,dp(56)));
        gearIcon=new ImageView(this);gearIcon.setImageResource(R.drawable.ic_settings);gearIcon.setColorFilter(0xFF9FB2CC);gearIcon.setPadding(dp(8),dp(8),dp(8),dp(8));
        gearIcon.setOnClickListener(v->openSettings());topBar.addView(gearIcon);
        root.addView(topBar);

        LinearLayout powerContainer=new LinearLayout(this);powerContainer.setOrientation(LinearLayout.VERTICAL);powerContainer.setGravity(Gravity.CENTER);
        powerContainer.setLayoutParams(new LinearLayout.LayoutParams(-1,-1,1f));
        powerButton=new PowerButtonView(this);powerButton.setLayoutParams(new LinearLayout.LayoutParams(dp(170),dp(170)));
        powerButton.setOnClickListener(v->toggle());
        powerContainer.addView(powerButton);
        powerLabel=new TextView(this);powerLabel.setText("ВКЛЮЧИТЬ");powerLabel.setTextSize(16);powerLabel.setTextColor(0xFF7C93B1);powerLabel.setGravity(Gravity.CENTER);
        powerContainer.addView(powerLabel);
        root.addView(powerContainer);

        modeContainer=new LinearLayout(this);modeContainer.setOrientation(LinearLayout.HORIZONTAL);modeContainer.setGravity(Gravity.CENTER);
        modeContainer.setLayoutParams(new LinearLayout.LayoutParams(-1,dp(64)));modeContainer.setVisibility(View.GONE);
        modeSwitch=new ModeSwitchView(this);
        LinearLayout.LayoutParams switchParams=new LinearLayout.LayoutParams(dp(236),dp(50));switchParams.setMargins(0,dp(6),0,dp(6));
        modeSwitch.setLayoutParams(switchParams);
        modeSwitch.setOnModeSelectedListener(this::onModeSelected);
        modeContainer.addView(modeSwitch);
        root.addView(modeContainer);

        statusText=new TextView(this);statusText.setText("Выключено");statusText.setTextSize(16);statusText.setTextColor(0xFFB0C0D5);statusText.setGravity(Gravity.CENTER);
        root.addView(statusText);
        detailText=new TextView(this);detailText.setText("Нажмите кнопку для подключения");detailText.setTextSize(13);detailText.setTextColor(0xFF7C93B1);detailText.setGravity(Gravity.CENTER);
        root.addView(detailText);

        statsHint=new TextView(this);statsHint.setText("Статистика");statsHint.setTextSize(12);statsHint.setTextColor(0xFF61738D);statsHint.setGravity(Gravity.CENTER);
        statsHint.setOnClickListener(v->showStatsDialog());root.addView(statsHint);

        io.execute(()->{boolean ok=false;try{ProfileStore.ensureIdentity(this);ok=true;}catch(Exception|LinkageError ignored){}
            final boolean result=ok;runOnUiThread(()->{initializing=false;ready=result;if(!result){statusText.setText("Ошибка подготовки");detailText.setText("Не удалось подготовить ядро");}render();});});
        LogStore.event(this,"app start v"+versionName());
    }

    private void onModeSelected(String mode){
        if(ProfileStore.autoMode(this)){render();return;}
        if(mode.equals(currentMode))return;
        currentMode=mode;
        boolean targetReady="KZ".equals(mode)?ProfileStore.hasKzProfile(this):ProfileStore.hasProfile(this);
        if(VkVpnService.running){
            startService(new Intent(this,VkVpnService.class).setAction(VkVpnService.STOP));
            if(targetReady)handler.postDelayed(()->{Intent svc=new Intent(this,VkVpnService.class);svc.putExtra(VkVpnService.MODE,currentMode);startForegroundService(svc);handler.postDelayed(this::render,100);},800);
        }
        render();
    }

    private void render(){
        if(initializing||!ready)return;
        boolean active=VkVpnService.running;
        if(active)currentMode=VkVpnService.mode;
        boolean hasVk=ProfileStore.hasProfile(this);
        boolean hasKz=ProfileStore.hasKzProfile(this);
        if(!modeInitialized){
            if(!hasVk&&hasKz)currentMode="KZ";
            else if(hasVk&&!hasKz)currentMode="VK";
            modeInitialized=true;
        }
        boolean configured="KZ".equals(currentMode)?hasKz:hasVk;
        powerButton.setEnabled(active||configured);powerButton.setAlpha(active||configured?1f:0.4f);powerButton.setActive(active);
        modeContainer.setVisibility((hasVk||hasKz)?View.VISIBLE:View.GONE);
        modeSwitch.setAvailability(hasVk,hasKz);
        modeSwitch.setConnected(active);
        modeSwitch.setMode(currentMode,true);
        if(active){powerLabel.setText("ОТКЛЮЧИТЬ");
            statusText.setText("connected".equals(VkVpnService.state)?"Подключено":"reconnecting".equals(VkVpnService.state)?"Восстановление…":"Подключение…");
            detailText.setText("KZ".equals(currentMode)?"Режим: KZ · через сервер KZ":"Режим: VK · "+VkVpnService.channels+"/4 каналов");
        } else {powerLabel.setText("ВКЛЮЧИТЬ");
            statusText.setText("Выключено");
            if(!hasVk&&!hasKz)detailText.setText("Ключ телефона создан · ожидаются настройки сервера");
            else if(!configured)detailText.setText("Нет профиля для режима "+currentMode);
            else detailText.setText(ProfileStore.autoMode(this)?"Авто по Wi-Fi · режим выбирается сам":"Нажмите кнопку для подключения");
        }
        String s=VkVpnService.state;
        if("error".equals(s))detailText.setText(errorMessage(VkVpnService.errorCode));
    }

    private void showStatsDialog(){
        AlertDialog.Builder builder=new AlertDialog.Builder(this);
        builder.setTitle("Статистика");
        String msg="Режим: "+currentMode+"\n"+("KZ".equals(currentMode)?"":"Каналы: "+VkVpnService.channels+"/4\n")+"Отправлено: "+bytes(VkVpnService.tx)+"\nПолучено: "+bytes(VkVpnService.rx)+"\nСостояние: "+VkVpnService.state;
        builder.setMessage(msg);builder.setPositiveButton("Закрыть",null);builder.show();
    }

    private static String bytes(long value){if(value<1024)return value+" Б";if(value<1024*1024)return String.format(Locale.US,"%.1f КБ",value/1024.0);return String.format(Locale.US,"%.1f МБ",value/1048576.0);}
    static String errorMessage(String code){
        if("manual_authentication_required".equals(code))return "VK запросил ручную авторизацию.";
        if("handshake_timeout".equals(code))return "Сервер не подтвердил ключ телефона.";
        if("bootstrap_timeout".equals(code)||"bootstrap_failed".equals(code))return "Не удалось установить связь через VK.";
        if("permission_required".equals(code))return "Android не разрешил создание VPN-подключения.";
        if("kz_config_failed".equals(code))return "Настройки sing-box не приняты ядром.";
        if("kz_start_failed".equals(code))return "Не удалось запустить туннель KZ.";
        if("invalid_profile".equals(code))return "Настройки подключения не прошли проверку.";
        return "Подключение остановлено. Попробуйте ещё раз.";
    }

    private void toggle(){
        if(VkVpnService.running){startService(new Intent(this,VkVpnService.class).setAction(VkVpnService.STOP));return;}
        new AlertDialog.Builder(this).setTitle("Включить VK Tunnel?")
            .setMessage("Android переключит VPN на этом телефоне. Текущие профили сохранятся.")
            .setNegativeButton("Отмена",null).setPositiveButton("Включить",(d,w)->prepareVpn()).show();
    }
    private void prepareVpn(){
        Intent permission=VpnService.prepare(this);
        if(permission!=null)startActivityForResult(permission,10);else startVpn();
    }
    private void startVpn(){
        if(Build.VERSION.SDK_INT>=33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)!=android.content.pm.PackageManager.PERMISSION_GRANTED){requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS},12);return;}
        Intent svc=new Intent(this,VkVpnService.class);svc.putExtra(VkVpnService.MODE,currentMode);startForegroundService(svc);
        handler.postDelayed(this::render,100);
    }
    private void openSettings(){
        LinearLayout card=new LinearLayout(this);card.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable cardBg=new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,new int[]{0xFF17263D,0xFF0D182A});
        cardBg.setCornerRadius(dp(22));cardBg.setStroke(dp(1),0xFF2A3D58);
        card.setBackground(cardBg);card.setPadding(dp(18),dp(18),dp(18),dp(18));card.setMinimumWidth(dp(300));
        TextView title=new TextView(this);title.setText("НАСТРОЙКИ");title.setTextSize(12);title.setLetterSpacing(0.18f);
        title.setTextColor(0xFF7C93B1);title.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));
        card.addView(title);

        LinearLayout.LayoutParams rowGap=new LinearLayout.LayoutParams(-1,-2);rowGap.setMargins(0,dp(12),0,0);
        View importRow=settingsRow(R.drawable.ic_import,0xFF4C8DFF,0xFF2563EB,"Загрузка конфигов","JSON-профиль VK Tunnel или sing-box",null);
        card.addView(importRow,rowGap);

        final MiniToggleView toggle=new MiniToggleView(this);
        toggle.setLayoutParams(new LinearLayout.LayoutParams(dp(52),dp(30)));
        toggle.setChecked(ProfileStore.autoMode(this),false);
        View autoRow=settingsRow(R.drawable.ic_auto,0xFF34D399,0xFF0E9F6E,"Авто переключение режима","Wi-Fi → KZ · мобильная сеть → VK",toggle);
        LinearLayout.LayoutParams autoGap=new LinearLayout.LayoutParams(-1,-2);autoGap.setMargins(0,dp(10),0,0);
        card.addView(autoRow,autoGap);

        View logsRow=settingsRow(R.drawable.ic_logs,0xFF6E8DB8,0xFF42597B,"Логи","Download/VK Tunnel · автоочистка раз в сутки",null);
        LinearLayout.LayoutParams logsGap=new LinearLayout.LayoutParams(-1,-2);logsGap.setMargins(0,dp(10),0,0);
        card.addView(logsRow,logsGap);

        final AlertDialog dialog=new AlertDialog.Builder(this).setView(card).create();
        importRow.setOnClickListener(v->{dialog.dismiss();pickProfile();});
        autoRow.setOnClickListener(v->setAutoMode(!ProfileStore.autoMode(this),toggle));
        toggle.setOnToggleListener(value->setAutoMode(value,toggle));
        logsRow.setOnClickListener(v->{dialog.dismiss();openLogsFolder();});
        dialog.show();
        if(dialog.getWindow()!=null){
            dialog.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            dialog.getWindow().setLayout(dp(320),-2);
        }
    }
    private View settingsRow(int iconRes,int gradientTop,int gradientBottom,String title,String subtitle,View trailing){
        LinearLayout row=new LinearLayout(this);row.setOrientation(LinearLayout.HORIZONTAL);row.setGravity(Gravity.CENTER_VERTICAL);
        GradientDrawable rowBg=new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,new int[]{0xFF14243A,0xFF0F1B2E});
        rowBg.setCornerRadius(dp(16));rowBg.setStroke(dp(1),0xFF24344E);
        row.setBackground(rowBg);row.setPadding(dp(14),dp(14),dp(14),dp(14));row.setClickable(true);
        ImageView icon=new ImageView(this);icon.setImageResource(iconRes);
        GradientDrawable circle=new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,new int[]{gradientTop,gradientBottom});
        circle.setShape(GradientDrawable.OVAL);icon.setBackground(circle);icon.setPadding(dp(10),dp(10),dp(10),dp(10));
        row.addView(icon,new LinearLayout.LayoutParams(dp(40),dp(40)));
        LinearLayout texts=new LinearLayout(this);texts.setOrientation(LinearLayout.VERTICAL);
        TextView primary=new TextView(this);primary.setText(title);primary.setTextSize(15);primary.setTextColor(0xFFE7EEF8);
        primary.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));
        TextView secondary=new TextView(this);secondary.setText(subtitle);secondary.setTextSize(12);secondary.setTextColor(0xFF7C93B1);
        texts.addView(primary);texts.addView(secondary);
        LinearLayout.LayoutParams textParams=new LinearLayout.LayoutParams(0,-2,1f);textParams.setMargins(dp(12),0,dp(8),0);
        row.addView(texts,textParams);
        if(trailing!=null)row.addView(trailing);
        else {
            TextView chevron=new TextView(this);chevron.setText("›");chevron.setTextSize(22);chevron.setTextColor(0xFF61738D);chevron.setGravity(Gravity.CENTER);
            row.addView(chevron,new LinearLayout.LayoutParams(dp(22),dp(30)));
        }
        return row;
    }
    private void setAutoMode(boolean value,MiniToggleView toggle){
        ProfileStore.setAutoMode(this,value);
        toggle.setChecked(value,true);
        LogStore.event(this,"auto mode "+(value?"on":"off"));
        if(value){applyAutoMode();startAutoWatch();}
        else {stopAutoWatch();render();}
    }
    private void applyAutoMode(){
        if(!ProfileStore.autoMode(this))return;
        String target=ProfileStore.autoTargetMode(this);
        if(VkVpnService.running){startService(new Intent(this,VkVpnService.class).setAction(VkVpnService.AUTO));render();return;}
        currentMode=target;render();
    }
    private void startAutoWatch(){
        if(autoWatch!=null)return;
        ConnectivityManager cm=(ConnectivityManager)getSystemService(CONNECTIVITY_SERVICE);
        if(cm==null)return;
        autoWatch=new ConnectivityManager.NetworkCallback(){
            @Override public void onAvailable(Network n){handler.post(MainActivity.this::applyAutoMode);}
            @Override public void onLost(Network n){handler.post(MainActivity.this::applyAutoMode);}
            @Override public void onCapabilitiesChanged(Network n,NetworkCapabilities c){handler.post(MainActivity.this::applyAutoMode);}
        };
        try{cm.registerNetworkCallback(new NetworkRequest.Builder().addCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET).addCapability(NetworkCapabilities.NET_CAPABILITY_NOT_VPN).build(),autoWatch);}
        catch(Exception ignored){autoWatch=null;}
    }
    private void stopAutoWatch(){
        if(autoWatch==null)return;
        try{((ConnectivityManager)getSystemService(CONNECTIVITY_SERVICE)).unregisterNetworkCallback(autoWatch);}catch(Exception ignored){}
        autoWatch=null;
    }
    private void openLogsFolder(){
        android.net.Uri folder=android.provider.DocumentsContract.buildDocumentUri("com.android.externalstorage.documents","primary:Download/VK Tunnel");
        try{startActivity(new Intent(Intent.ACTION_VIEW).setDataAndType(folder,"vnd.android.document/directory").addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION));return;}catch(Exception ignored){}
        try {
            Intent pick=new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*");
            pick.putExtra("android.provider.extra.INITIAL_URI",folder);
            startActivityForResult(pick,13);
            return;
        } catch(Exception ignored){}
        new AlertDialog.Builder(this).setTitle("Логи").setMessage("Папка журнала: Download/VK Tunnel").setPositiveButton("Понятно",null).show();
    }
    private String versionName(){try{return getPackageManager().getPackageInfo(getPackageName(),0).versionName;}catch(Exception e){return "";}}
    private void pickProfile(){
        Intent pick=new Intent(Intent.ACTION_OPEN_DOCUMENT).addCategory(Intent.CATEGORY_OPENABLE).setType("*/*");
        startActivityForResult(pick,11);
    }
    @Override protected void onActivityResult(int request,int result,Intent data){
        super.onActivityResult(request,result,data);
        if(request==10){if(result==RESULT_OK)startVpn();return;}
        if(request!=11||result!=RESULT_OK||data==null||data.getData()==null)return;
        final android.net.Uri uri=data.getData();
        io.execute(()->{boolean ok=false;try(InputStream in=getContentResolver().openInputStream(uri)){if(in==null)throw new Exception("missing_profile");String raw=new String(ProfileStore.readLimited(in,65536),StandardCharsets.UTF_8);ProfileStore.importProfile(this,raw);ok=true;}catch(Exception|LinkageError ignored){}
            final boolean success=ok;if(ok)LogStore.event(this,"imported profile");
            runOnUiThread(()->{render();if(!success)new AlertDialog.Builder(this).setTitle("Настройки не импортированы").setMessage("Нужен корректный JSON-профиль (VK Tunnel или sing-box) размером до 64 КБ.").setPositiveButton("Понятно",null).show();});});
    }
    private void consumeUsbSettings(){
        if((getApplicationInfo().flags&android.content.pm.ApplicationInfo.FLAG_DEBUGGABLE)==0)return;
        File pending=new File(getFilesDir(),"pending-settings.json");if(!pending.isFile())return;
        io.execute(()->{boolean ok=false;try(FileInputStream in=new FileInputStream(pending)){String raw=new String(ProfileStore.readLimited(in,65536),StandardCharsets.UTF_8);ProfileStore.importProfile(this,raw);ok=true;}catch(Exception|LinkageError ignored){}finally{pending.delete();}
            final boolean success=ok;if(ok)LogStore.event(this,"imported profile from pc");
            runOnUiThread(()->{render();if(!success)new AlertDialog.Builder(this).setTitle("Настройки с ПК не приняты").setMessage("Файл не прошёл проверку. Прежние настройки сохранены.").setPositiveButton("Понятно",null).show();});});
    }
    @Override protected void onResume(){super.onResume();consumeUsbSettings();if(ProfileStore.autoMode(this)){applyAutoMode();startAutoWatch();}handler.post(refresh);}
    @Override protected void onPause(){stopAutoWatch();handler.removeCallbacks(refresh);super.onPause();}
    @Override protected void onDestroy(){stopAutoWatch();io.shutdown();super.onDestroy();}
}
