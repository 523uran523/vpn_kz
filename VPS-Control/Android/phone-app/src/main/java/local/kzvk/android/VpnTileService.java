package local.kzvk.android;

import android.app.PendingIntent;
import android.content.ComponentName;
import android.content.Context;
import android.content.Intent;
import android.graphics.drawable.Icon;
import android.net.VpnService;
import android.os.Build;
import android.service.quicksettings.Tile;
import android.service.quicksettings.TileService;

/** Плитка в шторке: включает и выключает туннель без открытия приложения. */
public final class VpnTileService extends TileService {
    static void refresh(Context c){
        try{TileService.requestListeningState(c,new ComponentName(c,VpnTileService.class));}catch(Exception ignored){}
    }

    @Override public void onStartListening(){update();}
    @Override public void onTileAdded(){update();}

    @Override public void onClick(){
        if(VkVpnService.running){
            try{startService(new Intent(this,VkVpnService.class).setAction(VkVpnService.STOP));}catch(Exception ignored){}
            update();
            return;
        }
        if(VpnService.prepare(this)!=null){
            // Согласие Android спрашивается только из окна приложения.
            openApp();
            return;
        }
        String mode=ProfileStore.autoMode(this)?ProfileStore.autoTargetMode(this):VkVpnService.mode;
        boolean configured="KZ".equals(mode)?ProfileStore.hasKzProfile(this):ProfileStore.hasProfile(this);
        if(!configured){openApp();return;}
        Intent service=new Intent(this,VkVpnService.class);service.putExtra(VkVpnService.MODE,mode);
        try{startForegroundService(service);}catch(Exception ignored){}
        update();
    }

    private void openApp(){
        Intent open=new Intent(this,MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        PendingIntent pending=PendingIntent.getActivity(this,20,open,PendingIntent.FLAG_IMMUTABLE|PendingIntent.FLAG_UPDATE_CURRENT);
        try{
            if(Build.VERSION.SDK_INT>=34)startActivityAndCollapse(pending);
            else startActivityAndCollapse(open);
        } catch(Exception ignored){}
    }

    private void update(){
        Tile tile=getQsTile();
        if(tile==null)return;
        boolean active=VkVpnService.running;
        tile.setState(active?Tile.STATE_ACTIVE:Tile.STATE_INACTIVE);
        tile.setIcon(Icon.createWithResource(this,R.drawable.ic_vpn));
        tile.setLabel("VK Tunnel");
        if(Build.VERSION.SDK_INT>=29){
            String subtitle;
            if(active)subtitle="connected".equals(VkVpnService.state)?("Включено · "+VkVpnService.mode):"Подключение · "+VkVpnService.mode;
            else {
                String mode=ProfileStore.autoMode(this)?ProfileStore.autoTargetMode(this):VkVpnService.mode;
                boolean configured="KZ".equals(mode)?ProfileStore.hasKzProfile(this):ProfileStore.hasProfile(this);
                subtitle=configured?("Выключено · "+mode):"Нужна настройка";
            }
            tile.setSubtitle(subtitle);
        }
        tile.updateTile();
    }
}
