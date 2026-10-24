package local.kzvk.android;

import org.json.JSONObject;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.HttpURLConnection;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.net.URL;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.SSLSocketFactory;

/**
 * Замер прямого канала телефона до сервера. Приложение исключено из
 * собственного VPN, поэтому цифры описывают физический канал, общий для
 * режимов KZ (TCP 443) и VK (UDP 56001), а не трафик внутри туннеля.
 */
final class BenchClient {
    interface Progress { void onStage(String text); }

    static final class Result {
        long dnsMs=-1,tcp443Ms=-1,tlsMs=-1,udpVkMs=-1;
        long rttMs=-1,jitterMs=-1,downBps=-1,upBps=-1;
        long downBytes=0,upBytes=0;
        int pingOk=0,pingTotal=0;
        String error="";
    }

    private static final int PINGS=6;
    private static final int DOWN_BYTES=1024*1024;
    private static final int UP_BYTES=256*1024;
    private static final String SERVER="212.19.134.251";
    private static final int KZ_PORT=443;
    private static final int VK_PORT=56001;

    static Result run(Progress progress) {
        Result r=new Result();
        try {
            progress.onStage("DNS…");
            long t0=System.nanoTime();
            InetAddress[] addresses=InetAddress.getAllByName(EnrollClient.HOST);
            r.dnsMs=ms(t0);
            if(addresses.length==0)throw new Exception("dns_failed");

            progress.onStage("KZ · TCP 443…");
            try(Socket socket=new Socket()){
                t0=System.nanoTime();
                socket.connect(new InetSocketAddress(SERVER,KZ_PORT),12000);
                r.tcp443Ms=ms(t0);
            }

            progress.onStage("KZ · TLS…");
            SSLSocketFactory factory=(SSLSocketFactory)SSLSocketFactory.getDefault();
            try(SSLSocket tls=(SSLSocket)factory.createSocket()){
                tls.connect(new InetSocketAddress(SERVER,KZ_PORT),12000);
                tls.setSoTimeout(12000);
                tls.setSSLParameters(sni(tls.getSSLParameters(),"www.microsoft.com"));
                t0=System.nanoTime();
                tls.startHandshake();
                r.tlsMs=ms(t0);
            }

            progress.onStage("VK · UDP 56001…");
            r.udpVkMs=udpProbe();

            progress.onStage("Задержка…");
            measureLatency(r);

            progress.onStage("Скачивание…");
            t0=System.nanoTime();
            HttpURLConnection down=(HttpURLConnection)new URL(EnrollClient.BASE+"/api/bench/down?bytes="+DOWN_BYTES).openConnection();
            down.setConnectTimeout(12000);down.setReadTimeout(30000);
            int downCode=down.getResponseCode();
            if(downCode!=200)throw new Exception("down_"+downCode);
            byte[] buf=new byte[16384];int n;long total=0;
            try(InputStream in=down.getInputStream()){while((n=in.read(buf))!=-1)total+=n;}
            down.disconnect();
            long downMs=Math.max(ms(t0),1);
            r.downBytes=total;
            r.downBps=total*1000/downMs;

            progress.onStage("Отправка…");
            t0=System.nanoTime();
            HttpURLConnection up=(HttpURLConnection)new URL(EnrollClient.BASE+"/api/bench/up").openConnection();
            up.setRequestMethod("POST");up.setConnectTimeout(12000);up.setReadTimeout(30000);
            up.setDoOutput(true);up.setFixedLengthStreamingMode(UP_BYTES);
            up.setRequestProperty("Content-Type","application/octet-stream");
            byte[] chunk=new byte[16384];
            try(OutputStream out=up.getOutputStream()){
                int left=UP_BYTES;
                while(left>0){int size=Math.min(left,chunk.length);out.write(chunk,0,size);left-=size;}
            }
            int upCode=up.getResponseCode();
            String body=upCode==200?EnrollClient.readAll(up.getInputStream()):"";
            up.disconnect();
            if(upCode!=200)throw new Exception("up_"+upCode);
            r.upBytes=new JSONObject(body).optLong("received",UP_BYTES);
            long upMs=Math.max(ms(t0),1);
            r.upBps=r.upBytes*1000/upMs;
        } catch(Exception e) {
            r.error=e.getMessage()==null?"network_error":e.getMessage();
        }
        return r;
    }

    private static void measureLatency(Result r) throws Exception {
        List<Long> samples=new ArrayList<>();
        r.pingTotal=PINGS;
        for(int i=0;i<PINGS;i++){
            HttpURLConnection c=(HttpURLConnection)new URL(EnrollClient.BASE+"/api/bench/ping").openConnection();
            c.setConnectTimeout(12000);c.setReadTimeout(12000);
            c.setRequestProperty("Connection","keep-alive");
            long start=System.nanoTime();
            int code=c.getResponseCode();
            drain(c.getInputStream());
            c.disconnect();
            if(code!=200)break;
            samples.add(ms(start));
            r.pingOk++;
        }
        if(samples.isEmpty())throw new Exception("ping_failed");
        r.rttMs=median(samples);
        r.jitterMs=jitter(samples);
    }

    /** WireGuard-релей не обязан отвечать на посторонний пакет: -1 значит «нет отклика». */
    private static long udpProbe(){
        try(DatagramSocket socket=new DatagramSocket()){
            socket.setSoTimeout(1500);
            byte[] probe=new byte[32];
            InetAddress target=InetAddress.getByName(SERVER);
            long start=System.nanoTime();
            socket.send(new DatagramPacket(probe,probe.length,target,VK_PORT));
            byte[] reply=new byte[512];
            socket.receive(new DatagramPacket(reply,reply.length));
            return ms(start);
        } catch(Exception ignored){return -1;}
    }

    private static javax.net.ssl.SSLParameters sni(javax.net.ssl.SSLParameters params,String name){
        try {
            javax.net.ssl.SNIHostName host=new javax.net.ssl.SNIHostName(name);
            params.setServerNames(Collections.singletonList(host));
        } catch(Exception ignored){}
        return params;
    }

    private static void drain(InputStream in) throws Exception {
        byte[] buf=new byte[512];while(in.read(buf)!=-1){}
        in.close();
    }
    private static long ms(long start){return (System.nanoTime()-start)/1000000L;}
    private static long median(List<Long> values){
        List<Long> copy=new ArrayList<>(values);Collections.sort(copy);
        return copy.get(copy.size()/2);
    }
    private static long jitter(List<Long> values){
        if(values.size()<2)return 0;
        long sum=0;int count=0;
        for(int i=1;i<values.size();i++){sum+=Math.abs(values.get(i)-values.get(i-1));count++;}
        return count==0?0:sum/count;
    }
    static String latency(long value){return value<0?"—":value+" мс";}
    static String speed(long bps){
        if(bps<0)return "—";
        if(bps*8<1000000)return String.format(Locale.US,"%.0f Кбит/с",bps*8.0/1000.0);
        return String.format(Locale.US,"%.1f Мбит/с",bps*8.0/1000000.0);
    }
    static String volume(long bytes){
        if(bytes<1024)return bytes+" Б";
        if(bytes<1024*1024)return String.format(Locale.US,"%.0f КБ",bytes/1024.0);
        return String.format(Locale.US,"%.1f МБ",bytes/1048576.0);
    }
}
