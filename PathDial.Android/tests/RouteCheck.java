package io.pathdial.android;
import java.io.*;
import java.net.*;
import java.util.*;
import org.json.*;
import android.content.*;
import android.content.pm.ApplicationInfo;

public class RouteCheck extends ContextWrapper {
    final File root = new File("/data/local/tmp/pdcheck4");
    RouteCheck() { super(null); }
    public File getCacheDir() { return root; }
    public ApplicationInfo getApplicationInfo() {
        ApplicationInfo a = new ApplicationInfo();
        a.nativeLibraryDir = root.getPath();
        return a;
    }
    static int fixture(int tag) throws Exception {
        ServerSocket server = new ServerSocket(0, 10, InetAddress.getByName("127.0.0.1"));
        Thread t = new Thread(() -> {
            while (!server.isClosed()) try {
                Socket s = server.accept();
                new Thread(() -> {
                    try (Socket c = s) {
                        c.setSoTimeout(3000);
                        BufferedReader in = new BufferedReader(new InputStreamReader(c.getInputStream()));
                        String line = in.readLine();
                        if (line == null) return;
                        while (!"".equals(in.readLine())) {}
                        OutputStream out = c.getOutputStream();
                        if (line.startsWith("CONNECT")) {
                            out.write("HTTP/1.1 200 OK\r\n\r\n".getBytes());
                            if (!line.contains(":12345")) {
                                if (line.contains(":443")) return;
                                while (!"".equals(in.readLine())) {}
                                Thread.sleep(25);
                                out.write("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n".getBytes());
                                return;
                            }
                            c.getInputStream().read();
                            out.write(tag);
                        } else out.write("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n".getBytes());
                    } catch (Exception ignored) {}
                }).start();
            } catch (Exception ignored) {}
        });
        t.setDaemon(true);
        t.start();
        return server.getLocalPort();
    }
    static void probe(Core c, int port, int expected) throws Exception {
        try (Socket s = new Socket("127.0.0.1",port)) {
            s.setSoTimeout(4500);
            DataInputStream in = new DataInputStream(s.getInputStream());
            DataOutputStream out = new DataOutputStream(s.getOutputStream());
            out.write(new byte[]{5,1,2});
            if (in.readUnsignedShort()!=0x502) throw new IOException("auth method");
            out.writeByte(1); out.writeByte(8); out.writeBytes("pathdial");
            out.writeByte(c.secret.length()); out.writeBytes(c.secret);
            if (in.readUnsignedShort()!=0x100) throw new IOException("auth failed");
            out.write(new byte[]{5,1,0,1,127,0,0,1,48,57});
            in.readFully(new byte[10]);
            out.writeByte(7);
            int got = in.read();
            if (got!=expected) throw new IOException("expected "+expected+" got "+got);
            System.out.println("SOCKS -> "+got);
        }
    }
    public static void main(String[] args) throws Exception {
        RouteCheck ctx = new RouteCheck();
        int a=fixture(41), b=fixture(42);
        byte[] raw=("proxies:\n  - {name: Alpha, type: http, server: 127.0.0.1, port: "+a+"}\n  - {name: Beta, type: http, server: 127.0.0.1, port: "+b+"}\n").getBytes();
        Map<String,byte[]> subs=Collections.singletonMap("demo",raw);
        JSONArray groups=new JSONArray("[{id:'test', members:[{subId:'demo',name:'Alpha'}]}]");
        String alpha=Core.prefixFor("demo")+"Alpha", beta=Core.prefixFor("demo")+"Beta", group=Core.groupWireName("test");
        Set<String> routes=new LinkedHashSet<>(Arrays.asList(beta,group));
        try (Core c=new Core(ctx,subs,null,"demo",groups,routes)) {
            if (c.nodes.length()!=2) throw new IOException("subscription");
            Process p=new ProcessBuilder(ctx.root+"/libmihomo.so","-t","-d",c.dir.getPath(),"-f",c.dir+"/config.yaml").inheritIO().start();
            if (p.waitFor()!=0) throw new IOException("config");
            c.select(alpha);
            int delay=c.delay(alpha,"http://127.0.0.1:"+a+"/generate_204");
            System.out.println("delay="+delay);
            if (delay<0) throw new IOException("delay");
            probe(c,c.socks,41);
            probe(c,c.routePorts.get(beta),42);
            c.select(beta);
            c.resetGlobal();
            probe(c,c.socks,42);
            probe(c,c.routePorts.get(group),41);
            c.select(group);
            probe(c,c.socks,41);
            c.reload(subs,null,"demo",groups,Collections.emptySet());
            c.select(alpha);
            probe(c,c.socks,41);
            c.reload(subs,null,"demo",groups,routes);
            probe(c,c.routePorts.get(beta),42);
        }
        System.out.println("PASS");
        System.exit(0);
    }
}