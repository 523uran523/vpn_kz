package local.kzvk.android;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.pm.PackageInstaller;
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
import android.text.InputType;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.widget.EditText;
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
    private boolean updatePending;

    /** Android сообщает итог PackageInstaller только этим broadcast-приёмником. */
    private final BroadcastReceiver installResult=new BroadcastReceiver(){
        @Override public void onReceive(Context context,Intent intent){
            int status=intent.getIntExtra(PackageInstaller.EXTRA_STATUS,PackageInstaller.STATUS_FAILURE);
            if(status==PackageInstaller.STATUS_PENDING_USER_ACTION){
                Intent confirm=intent.getParcelableExtra(Intent.EXTRA_INTENT);
                if(confirm!=null){try{startActivity(confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK));}catch(Exception ignored){}}
                return;
            }
            if(!updatePending)return;
            updatePending=false;
            boolean ok=status==PackageInstaller.STATUS_SUCCESS;
            String detail=intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE);
            LogStore.event(MainActivity.this,"update install status="+status+(detail==null||detail.isEmpty()?"":" "+detail));
            if(ok)return;
            String problem=UpdateChecker.message(status==PackageInstaller.STATUS_FAILURE_BLOCKED?"install_denied":"install_failed");
            runOnUiThread(()->new AlertDialog.Builder(MainActivity.this).setTitle("Обновление не установлено")
                .setMessage(problem).setPositiveButton("Понятно",null).show());
        }
    };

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
        boolean enrolled=ProfileStore.hasKzProfile(this)&&ProfileStore.hasProfile(this);
        View connectRow=settingsRow(R.drawable.ic_key,0xFF8B5CF6,0xFF6D28D9,"Подключение",
            enrolled?"Профили KZ и VK получены":"Ключ активации, ссылка VK или файл конфигурации",null);
        card.addView(connectRow,rowGap);

        final MiniToggleView toggle=new MiniToggleView(this);
        toggle.setLayoutParams(new LinearLayout.LayoutParams(dp(52),dp(30)));
        toggle.setChecked(ProfileStore.autoMode(this),false);
        View autoRow=settingsRow(R.drawable.ic_auto,0xFF34D399,0xFF0E9F6E,"Авто переключение режима","Wi-Fi → KZ · мобильная сеть → VK",toggle);
        LinearLayout.LayoutParams autoGap=new LinearLayout.LayoutParams(-1,-2);autoGap.setMargins(0,dp(10),0,0);
        card.addView(autoRow,autoGap);

        View benchRow=settingsRow(R.drawable.ic_speed,0xFFF59E0B,0xFFD97706,"Проверка сети","Прямой канал: задержка, DNS, скорость",null);
        LinearLayout.LayoutParams benchGap=new LinearLayout.LayoutParams(-1,-2);benchGap.setMargins(0,dp(10),0,0);
        card.addView(benchRow,benchGap);

        final LinearLayout updateRow=(LinearLayout)settingsRow(R.drawable.ic_update,0xFF38BDF8,0xFF0284C7,"Обновление",UpdateChecker.summary(this),null);
        LinearLayout.LayoutParams updateGap=new LinearLayout.LayoutParams(-1,-2);updateGap.setMargins(0,dp(10),0,0);
        card.addView(updateRow,updateGap);

        final AlertDialog dialog=new AlertDialog.Builder(this).setView(card).create();
        connectRow.setOnClickListener(v->{dialog.dismiss();showConnectionDialog();});
        benchRow.setOnClickListener(v->{dialog.dismiss();showBenchDialog();});
        autoRow.setOnClickListener(v->setAutoMode(!ProfileStore.autoMode(this),toggle));
        toggle.setOnToggleListener(value->setAutoMode(value,toggle));
        updateRow.setOnClickListener(v->checkUpdate(updateRow,dialog));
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
    private LinearLayout dialogCard(String heading){
        LinearLayout card=new LinearLayout(this);card.setOrientation(LinearLayout.VERTICAL);
        GradientDrawable bg=new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,new int[]{0xFF17263D,0xFF0D182A});
        bg.setCornerRadius(dp(22));bg.setStroke(dp(1),0xFF2A3D58);
        card.setBackground(bg);card.setPadding(dp(18),dp(18),dp(18),dp(18));card.setMinimumWidth(dp(300));
        TextView title=new TextView(this);title.setText(heading);title.setTextSize(12);title.setLetterSpacing(0.18f);
        title.setTextColor(0xFF7C93B1);title.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));
        card.addView(title);
        return card;
    }
    private TextView fieldLabel(String text){
        TextView label=new TextView(this);label.setText(text);label.setTextSize(12);label.setTextColor(0xFF9FB2CC);
        LinearLayout.LayoutParams params=new LinearLayout.LayoutParams(-1,-2);params.setMargins(0,dp(14),0,dp(6));
        label.setLayoutParams(params);
        return label;
    }
    private EditText field(String hint,int inputType){
        EditText input=new EditText(this);input.setHint(hint);input.setTextSize(14);input.setInputType(inputType);
        input.setTextColor(0xFFE7EEF8);input.setHintTextColor(0xFF61738D);
        GradientDrawable bg=new GradientDrawable();bg.setColor(0xFF0F1B2E);bg.setCornerRadius(dp(12));bg.setStroke(dp(1),0xFF2A3D58);
        input.setBackground(bg);input.setPadding(dp(12),dp(12),dp(12),dp(12));
        input.setLayoutParams(new LinearLayout.LayoutParams(-1,dp(48)));
        return input;
    }
    private TextView note(String text,int color){
        TextView view=new TextView(this);view.setText(text);view.setTextSize(12);view.setTextColor(color);view.setLineSpacing(dp(2),1f);
        LinearLayout.LayoutParams params=new LinearLayout.LayoutParams(-1,-2);params.setMargins(0,dp(10),0,0);
        view.setLayoutParams(params);
        return view;
    }
    private TextView action(String text,int top,int bottom){
        TextView button=new TextView(this);button.setText(text);button.setTextSize(15);button.setGravity(Gravity.CENTER);
        button.setTypeface(Typeface.create("sans-serif-medium",Typeface.NORMAL));button.setTextColor(0xFFFFFFFF);
        GradientDrawable bg=new GradientDrawable(GradientDrawable.Orientation.TOP_BOTTOM,new int[]{top,bottom});
        bg.setCornerRadius(dp(12));button.setBackground(bg);
        LinearLayout.LayoutParams params=new LinearLayout.LayoutParams(-1,dp(48));params.setMargins(0,dp(18),0,0);
        button.setLayoutParams(params);button.setClickable(true);button.setFocusable(true);
        return button;
    }
    /** Раздел «Подключение»: либо регистрация по ключу, либо готовые конфиги. */
    private void showConnectionDialog(){
        LinearLayout card=dialogCard("ПОДКЛЮЧЕНИЕ");

        final LinearLayout enrollForm=new LinearLayout(this);enrollForm.setOrientation(LinearLayout.VERTICAL);
        enrollForm.addView(note("Получите ключ на сайте, вставьте его здесь вместе со ссылкой на свой звонок VK. Ключ одноразовый.",0xFF7C93B1));

        enrollForm.addView(fieldLabel("КЛЮЧ АКТИВАЦИИ"));
        final EditText keyInput=field("KZVK-XXXX-XXXX-XXXX",InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_FLAG_CAP_CHARACTERS|InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        enrollForm.addView(keyInput);

        enrollForm.addView(fieldLabel("ССЫЛКА НА ЗВОНОК VK"));
        final EditText linkInput=field("https://vk.com/call/join/…",InputType.TYPE_CLASS_TEXT|InputType.TYPE_TEXT_VARIATION_URI|InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        enrollForm.addView(linkInput);

        final TextView status=note("",0xFF9FB2CC);
        enrollForm.addView(status);

        final TextView submit=action("Зарегистрировать",0xFF4C8DFF,0xFF2563EB);
        enrollForm.addView(submit);
        final TextView openSite=action("Получить ключ на сайте",0xFF24344E,0xFF17263D);
        LinearLayout.LayoutParams siteParams=new LinearLayout.LayoutParams(-1,dp(46));siteParams.setMargins(0,dp(10),0,0);
        openSite.setLayoutParams(siteParams);openSite.setTextColor(0xFF9FB2CC);
        enrollForm.addView(openSite);
        card.addView(enrollForm);

        final LinearLayout configPane=new LinearLayout(this);configPane.setOrientation(LinearLayout.VERTICAL);
        final TextView configNote=note("",0xFF9FB2CC);
        configPane.addView(configNote);

        LinearLayout buttons=new LinearLayout(this);buttons.setOrientation(LinearLayout.HORIZONTAL);
        LinearLayout.LayoutParams buttonsParams=new LinearLayout.LayoutParams(-1,-2);buttonsParams.setMargins(0,dp(18),0,0);
        buttons.setLayoutParams(buttonsParams);
        final TextView load=action("Загрузить",0xFF4C8DFF,0xFF2563EB);
        LinearLayout.LayoutParams loadParams=new LinearLayout.LayoutParams(0,dp(48),1f);loadParams.setMargins(0,0,dp(6),0);
        load.setLayoutParams(loadParams);
        final TextView download=action("Скачать конфиги",0xFF24344E,0xFF17263D);
        LinearLayout.LayoutParams downloadParams=new LinearLayout.LayoutParams(0,dp(48),1f);downloadParams.setMargins(dp(6),0,0,0);
        download.setLayoutParams(downloadParams);download.setTextColor(0xFF9FB2CC);
        buttons.addView(load);buttons.addView(download);
        configPane.addView(buttons);

        final TextView again=note("Ввести новый ключ",0xFF61738D);
        again.setGravity(Gravity.CENTER);again.setClickable(true);
        configPane.addView(again);
        card.addView(configPane);

        final AlertDialog dialog=new AlertDialog.Builder(this).setView(card).create();
        final Runnable showConfig=new Runnable(){public void run(){
            enrollForm.setVisibility(View.GONE);configPane.setVisibility(View.VISIBLE);
            boolean hasKz=ProfileStore.hasKzProfile(MainActivity.this),hasVk=ProfileStore.hasProfile(MainActivity.this);
            configNote.setTextColor(0xFF9FB2CC);
            configNote.setText(hasKz&&hasVk?"Профили KZ и VK готовы. «Скачать конфиги» сохранит копии в Download/VK Tunnel.":
                "Профили получены не полностью. Загрузите JSON-файл конфигурации.");
        }};
        final Runnable showForm=new Runnable(){public void run(){
            enrollForm.setVisibility(View.VISIBLE);configPane.setVisibility(View.GONE);
        }};
        if(ProfileStore.hasKzProfile(this)&&ProfileStore.hasProfile(this))showConfig.run();else showForm.run();

        again.setOnClickListener(v->showForm.run());
        openSite.setOnClickListener(v->openEnrollSite());
        load.setOnClickListener(v->{dialog.dismiss();pickProfile();});
        download.setOnClickListener(v->saveProfiles(configNote));
        submit.setOnClickListener(v->{
            String key=keyInput.getText().toString().trim().toUpperCase(Locale.US);
            String link=linkInput.getText().toString().trim();
            if(!EnrollClient.validKey(key)){status.setText("Ключ должен выглядеть как KZVK-XXXX-XXXX-XXXX.");status.setTextColor(0xFFFF8F8F);return;}
            if(!EnrollClient.validCallUrl(link)){status.setText("Нужна ссылка вида https://vk.com/call/join/…");status.setTextColor(0xFFFF8F8F);return;}
            submit.setEnabled(false);submit.setAlpha(0.6f);submit.setText("Регистрируем…");
            status.setTextColor(0xFF9FB2CC);status.setText("Сервер добавит это устройство в KZ и VK. KZ перезапустится на 1–3 секунды.");
            final String deviceName=deviceName();
            io.execute(()->{
                String error=null;String address="";String kzPath="";String vkPath="";
                try {
                    EnrollClient.Enrolled result=EnrollClient.activate(key,link,ProfileStore.publicKey(this),deviceName);
                    ProfileStore.importKzProfile(this,result.kzProfile);
                    ProfileStore.importProfile(this,result.vkProfile);
                    address=result.address;
                    kzPath=EnrollClient.saveCopy(this,"kz-profile.json",result.kzProfile);
                    vkPath=EnrollClient.saveCopy(this,"vk-profile.json",result.vkProfile);
                    LogStore.event(this,"enrolled address "+address);
                } catch(EnrollClient.Failure failure){error=EnrollClient.message(failure.code);LogStore.event(this,"enroll failed "+failure.code);}
                catch(Exception|LinkageError e){error="Не удалось сохранить профили.";}
                final String problem=error,finalAddress=address,finalKz=kzPath,finalVk=vkPath;
                runOnUiThread(()->{
                    submit.setEnabled(true);submit.setAlpha(1f);submit.setText("Зарегистрировать");
                    if(problem!=null){status.setText(problem);status.setTextColor(0xFFFF8F8F);return;}
                    keyInput.setText("");linkInput.setText("");
                    modeInitialized=false;render();
                    showConfig.run();
                    configNote.setTextColor(0xFF34D399);
                    configNote.setText("Готово. Адрес устройства "+finalAddress+". Ключ больше не действует."
                        +(finalKz!=null||finalVk!=null?" Копии уже сохранены в Download/VK Tunnel.":""));
                });
            });
        });
        dialog.show();
        if(dialog.getWindow()!=null){
            dialog.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            dialog.getWindow().setLayout(dp(340),-2);
        }
    }
    private void saveProfiles(TextView status){
        io.execute(()->{
            String message;
            try {
                String kzPath=EnrollClient.saveCopy(this,"kz-profile.json",ProfileStore.kzProfile(this));
                String vkPath=EnrollClient.saveCopy(this,"vk-profile.json",ProfileStore.profile(this));
                boolean ok=kzPath!=null&&vkPath!=null;
                LogStore.event(this,"profiles saved kz="+(kzPath!=null)+" vk="+(vkPath!=null));
                message=ok?"Профили сохранены в Download/VK Tunnel.":"Не удалось сохранить копии профилей.";
                final String text=message;
                runOnUiThread(()->{status.setTextColor(ok?0xFF34D399:0xFFFF8F8F);status.setText(text);});
            } catch(Exception e) {
                runOnUiThread(()->{status.setTextColor(0xFFFF8F8F);status.setText("Профили ещё не получены.");});
            }
        });
    }
    private String deviceName(){
        String model=Build.MODEL==null?"":Build.MODEL.trim();
        return model.isEmpty()?"android":model;
    }
    private void openEnrollSite(){
        try{startActivity(new Intent(Intent.ACTION_VIEW,android.net.Uri.parse(EnrollClient.SITE)));}
        catch(Exception ignored){new AlertDialog.Builder(this).setTitle("Сайт регистрации").setMessage(EnrollClient.SITE).setPositiveButton("Понятно",null).show();}
    }
    /** Минималистичная круглая кнопка журнала в углу раздела. */
    private View logButton(){
        ImageView button=new ImageView(this);button.setImageResource(R.drawable.ic_logs);
        button.setColorFilter(0xFF7C93B1);button.setPadding(dp(8),dp(8),dp(8),dp(8));
        GradientDrawable bg=new GradientDrawable();bg.setShape(GradientDrawable.OVAL);
        bg.setColor(0xFF0F1B2E);bg.setStroke(dp(1),0xFF2A3D58);
        button.setBackground(bg);button.setClickable(true);button.setFocusable(true);
        button.setContentDescription("Логи");
        button.setOnClickListener(v->openLogsFolder());
        return button;
    }
    private void showBenchDialog(){
        LinearLayout card=dialogCard("ПРОВЕРКА СЕТИ");
        View logs=logButton();
        LinearLayout.LayoutParams logsParams=new LinearLayout.LayoutParams(dp(34),dp(34));
        logsParams.setMargins(0,dp(10),0,0);
        card.addView(logs,logsParams);
        card.addView(note("Прямой канал: приложение исключено из своего VPN, поэтому замер идёт мимо туннеля. Один и тот же канал используется режимами KZ (TCP 443) и VK (UDP 56001).",0xFF7C93B1));

        final TextView result=note("Нажмите «Начать проверку».",0xFF9FB2CC);
        card.addView(result);

        final TextView run=action("Начать проверку",0xFFF59E0B,0xFFD97706);
        card.addView(run);
        final TextView close=action("Закрыть",0xFF24344E,0xFF17263D);
        LinearLayout.LayoutParams closeParams=new LinearLayout.LayoutParams(-1,dp(46));closeParams.setMargins(0,dp(10),0,0);
        close.setLayoutParams(closeParams);close.setTextColor(0xFF9FB2CC);
        card.addView(close);

        final AlertDialog dialog=new AlertDialog.Builder(this).setView(card).create();
        close.setOnClickListener(v->dialog.dismiss());
        run.setOnClickListener(v->{
            run.setEnabled(false);run.setAlpha(0.6f);run.setText("Проверяем…");
            result.setTextColor(0xFF9FB2CC);result.setText("Подготовка…");
            io.execute(()->{
                BenchClient.Result measured=BenchClient.run(stage->runOnUiThread(()->result.setText(stage)));
                LogStore.event(this,"bench rtt="+measured.rttMs+" jitter="+measured.jitterMs+" down="+measured.downBps+" up="+measured.upBps+(measured.error.isEmpty()?"":" error="+measured.error));
                runOnUiThread(()->{
                    run.setEnabled(true);run.setAlpha(1f);run.setText("Повторить проверку");
                    if(!measured.error.isEmpty()){
                        result.setTextColor(0xFFFF8F8F);
                        result.setText("Проверка не завершена: "+measured.error);
                        return;
                    }
                    result.setTextColor(0xFFE7EEF8);
                    StringBuilder text=new StringBuilder();
                    text.append("DNS: ").append(BenchClient.latency(measured.dnsMs)).append('\n');
                    text.append("TCP 443 (KZ): ").append(BenchClient.latency(measured.tcp443Ms)).append('\n');
                    text.append("TLS 443 (KZ): ").append(BenchClient.latency(measured.tlsMs)).append('\n');
                    text.append("UDP 56001 (VK): ").append(measured.udpVkMs<0?"нет отклика":BenchClient.latency(measured.udpVkMs)).append('\n');
                    text.append("Задержка: ").append(BenchClient.latency(measured.rttMs)).append(" · джиттер ").append(BenchClient.latency(measured.jitterMs)).append('\n');
                    text.append("Скачивание: ").append(BenchClient.speed(measured.downBps)).append(" (").append(BenchClient.volume(measured.downBytes)).append(")\n");
                    text.append("Отправка: ").append(BenchClient.speed(measured.upBps)).append(" (").append(BenchClient.volume(measured.upBytes)).append(')');
                    result.setText(text.toString());
                });
            });
        });
        dialog.show();
        if(dialog.getWindow()!=null){
            dialog.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            dialog.getWindow().setLayout(dp(340),-2);
        }
    }
    /** Раздел «Обновление»: проверка, скачивание с контролем SHA-256 и установка. */
    private void checkUpdate(final LinearLayout row,final AlertDialog settings){
        setRowSubtitle(row,"Проверяем сервер обновлений…",0xFF9FB2CC);
        io.execute(()->{
            UpdateChecker.Info info=null;String problem=null;
            try { info=UpdateChecker.check(this,true); }
            catch(UpdateChecker.Failure failure){problem=UpdateChecker.message(failure.code);LogStore.event(this,"update check failed "+failure.code);}
            final UpdateChecker.Info found=info;final String error=problem;
            runOnUiThread(()->{
                if(error!=null){setRowSubtitle(row,error,0xFFFF8F8F);return;}
                renderUpdateRow(row);
                settings.dismiss();
                showUpdateDialog(found);
            });
        });
    }
    private void renderUpdateRow(LinearLayout row){
        UpdateChecker.Info info=UpdateChecker.cached(this);
        setRowSubtitle(row,UpdateChecker.summary(this),info!=null&&info.force?0xFFFF8F8F:info!=null&&info.update?0xFF38BDF8:0xFF7C93B1);
    }
    /** Подзаголовок строки настроек — второй TextView вложенного блока с текстами. */
    private void setRowSubtitle(View row,String text,int color){
        if(!(row instanceof LinearLayout))return;
        View block=((LinearLayout)row).getChildAt(1);
        if(!(block instanceof LinearLayout))return;
        View subtitle=((LinearLayout)block).getChildAt(1);
        if(subtitle instanceof TextView){((TextView)subtitle).setText(text);((TextView)subtitle).setTextColor(color);}
    }
    private void showUpdateDialog(final UpdateChecker.Info info){
        LinearLayout card=dialogCard("ОБНОВЛЕНИЕ");
        StringBuilder text=new StringBuilder();
        text.append("Установлено: ").append(UpdateChecker.versionName(this))
            .append(" (").append(UpdateChecker.versionCode(this)).append(")\n");
        if(info.update)text.append("Доступно: ").append(info.latestName)
            .append(" (").append(info.latestCode).append(")\n");
        if(!info.changelog.isEmpty())text.append('\n').append(info.changelog);
        card.addView(note(info.update?text.toString():"Установлена актуальная версия "+UpdateChecker.versionName(this)+".",
            info.update?0xFFE7EEF8:0xFF9FB2CC));

        final TextView hint=note("",0xFF9FB2CC);
        if(info.update)card.addView(hint);

        final TextView actionButton;
        if(!info.update){
            actionButton=action("Закрыть",0xFF24344E,0xFF17263D);
            actionButton.setTextColor(0xFF9FB2CC);
        } else {
            actionButton=action(info.force?"Обновить обязательно":"Обновить до "+info.latestName,0xFF38BDF8,0xFF0284C7);
        }
        card.addView(actionButton);

        final AlertDialog dialog=new AlertDialog.Builder(this).setView(card)
            .setCancelable(!info.force).create();
        if(!info.update)actionButton.setOnClickListener(v->dialog.dismiss());
        else {
            final Runnable install=new Runnable(){public void run(){
                if(!UpdateChecker.canInstall(MainActivity.this)){
                    hint.setText("Android требует разрешить установку из неизвестных источников для VK Tunnel.");
                    hint.setTextColor(0xFFFF8F8F);
                    actionButton.setText("Открыть настройки");
                    // Обязательное обновление нельзя заблокировать намертво: без
                    // системного экрана настроек владелец не выбрал бы разрешение.
                    dialog.setCancelable(true);
                    actionButton.setOnClickListener(w->{dialog.dismiss();
                        try{startActivity(UpdateChecker.permissionIntent(MainActivity.this));}catch(Exception ignored){}});
                    return;
                }
                startInstall(info,actionButton,hint,dialog);
            }};
            actionButton.setOnClickListener(v->install.run());
        }
        dialog.show();
        if(dialog.getWindow()!=null){
            dialog.getWindow().setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
            dialog.getWindow().setLayout(dp(340),-2);
        }
    }
    /** Скачивание идёт в фоне: прогресс в той же строке, установка — через PackageInstaller. */
    private void startInstall(final UpdateChecker.Info info,final TextView button,final TextView status,final AlertDialog dialog){
        button.setEnabled(false);button.setAlpha(0.6f);button.setText("Скачиваем…");
        status.setTextColor(0xFF9FB2CC);status.setText("Перед установкой проверим контрольную сумму APK.");
        io.execute(()->{
            String problem=null;
            try {
                java.io.File apk=UpdateChecker.download(this,info,(done,total)->runOnUiThread(()->
                    status.setText("Загружено "+UpdateChecker.volume(done)+(total>0?" из "+UpdateChecker.volume(total):"…"))));
                updatePending=true;
                UpdateChecker.install(this,apk,UpdateChecker.installToken(this));
                LogStore.event(this,"update install committed v"+info.latestName);
            } catch(UpdateChecker.Failure failure){
                problem=UpdateChecker.message(failure.code);updatePending=false;
                LogStore.event(this,"update failed "+failure.code);
            }
            final String error=problem;
            runOnUiThread(()->{
                button.setEnabled(true);button.setAlpha(1f);
                if(error==null){
                    button.setText("Установка запущена");
                    status.setText("Подтвердите установку в системном окне.");
                    dialog.setCancelable(true);
                    return;
                }
                button.setText("Повторить");
                status.setTextColor(0xFFFF8F8F);status.setText(error);
            });
        });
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
    @Override protected void onResume(){
        super.onResume();
        if(Build.VERSION.SDK_INT>=33)registerReceiver(installResult,new IntentFilter(UpdateChecker.INSTALL_ACTION),Context.RECEIVER_NOT_EXPORTED);
        else registerReceiver(installResult,new IntentFilter(UpdateChecker.INSTALL_ACTION));
        consumeUsbSettings();
        if(ProfileStore.autoMode(this)){applyAutoMode();startAutoWatch();}
        handler.post(refresh);
    }
    @Override protected void onPause(){
        try{unregisterReceiver(installResult);}catch(Exception ignored){}
        stopAutoWatch();handler.removeCallbacks(refresh);super.onPause();
    }
    @Override protected void onDestroy(){stopAutoWatch();io.shutdown();super.onDestroy();}
}
