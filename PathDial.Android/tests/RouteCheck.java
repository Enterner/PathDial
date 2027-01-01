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
    static final java.util.concurrent.CountDownLatch both = new java.util.concurrent.CountDownLatch(2);
    static volatile boolean overlap;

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
                                if (tag == 51 || tag == 52) {
                                    both.countDown();
                                    if (both.await(3, java.util.concurrent.TimeUnit.SECONDS)) overlap = true;
                                }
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
        probe(c, port, expected, "127.0.0.1", 12345);
    }
    static void probe(Core c, int port, int expected, String ip, int destination) throws Exception {
        try (Socket s = new Socket("127.0.0.1",port)) {
            s.setSoTimeout(4500);
            DataInputStream in = new DataInputStream(s.getInputStream());
            DataOutputStream out = new DataOutputStream(s.getOutputStream());
            out.write(new byte[]{5,1,2});
            if (in.readUnsignedShort()!=0x502) throw new IOException("auth method");
            out.writeByte(1); out.writeByte(8); out.writeBytes("pathdial");
            out.writeByte(c.secret.length()); out.writeBytes(c.secret);
            if (in.readUnsignedShort()!=0x100) throw new IOException("auth failed");
            out.write(new byte[]{5,1,0,1});
            out.write(InetAddress.getByName(ip).getAddress());
            out.writeShort(destination);
            in.readFully(new byte[10]);
            out.writeByte(7);
            int got = in.read();
            if (got!=expected) throw new IOException("expected "+expected+" got "+got);
            System.out.println("SOCKS -> "+got);
        }
    }
    private static void concurrentTests() throws Exception {
        android.os.Looper.prepareMainLooper();
        Dial dial = new Dial();
        RouteCheck context = new RouteCheck() {
            @Override public SharedPreferences getSharedPreferences(String name, int mode) {
                return (SharedPreferences) java.lang.reflect.Proxy.newProxyInstance(
                        getClass().getClassLoader(), new Class<?>[]{SharedPreferences.class},
                        (proxy, method, args) -> args[1]);
            }
        };
        java.lang.reflect.Method attach = ContextWrapper.class.getDeclaredMethod("attachBaseContext", Context.class);
        attach.setAccessible(true);
        attach.invoke(dial, context);
        java.lang.reflect.Field state = Dial.class.getDeclaredField("state");
        state.setAccessible(true);
        state.set(dial, new JSONObject("{current:'demo', profiles:[{id:'demo',node:'Alpha'}]}"));
        int a = fixture(51), b = fixture(52);
        byte[] raw = ("proxies:\n  - {name: Alpha, type: http, server: 127.0.0.1, port: "+a+"}\n"
                +"  - {name: Beta, type: http, server: 127.0.0.1, port: "+b+"}\n").getBytes();
        Core core = new Core(context, Collections.singletonMap("demo", raw), null, "demo",
                new JSONArray(), Collections.emptySet());
        java.lang.reflect.Field field = Dial.class.getDeclaredField("core");
        field.setAccessible(true);
        field.set(dial, core);
        Dial.PROBES[0] = "http://127.0.0.1:"+a+"/generate_204";
        dial.ready = true;
        dial.busy = "";
        dial.testNode("Alpha");
        dial.testNode("Alpha");
        if (dial.remaining != 1) throw new IOException("duplicate");
        dial.testNode("Beta");
        for (int i = 0; i < 200 && dial.remaining > 0; i++) Thread.sleep(50);
        dial.serial.submit(() -> {}).get();
        System.out.println("overlap="+overlap+" Alpha="+dial.latency("Alpha")+" Beta="+dial.latency("Beta"));
        if (!overlap || dial.remaining != 0 || dial.latency("Alpha") <= 0 || dial.latency("Beta") <= 0)
            throw new IOException("parallel probes");
    }

    public static void main(String[] args) throws Exception {
        RouteCheck ctx = new RouteCheck();
        int a=fixture(41), b=fixture(42);
        byte[] raw=("proxies:\n  - {name: Alpha, type: http, server: 127.0.0.1, port: "+a+"}\n  - {name: Beta, type: http, server: 127.0.0.1, port: "+b+"}\n").getBytes();
        Map<String,byte[]> subs=Collections.singletonMap("demo",raw);
        JSONArray groups=new JSONArray("[{id:'test', members:[{subId:'demo',name:'Alpha'}]}]");
        String alpha=Core.prefixFor("demo")+"Alpha", beta=Core.prefixFor("demo")+"Beta", group=Core.groupWireName("test");
        Set<String> routes=new LinkedHashSet<>(Arrays.asList(beta,group));
        String rules = Core.RULE_PREFIX;
        routes.add(rules);
        routes.add(rules + beta);
        routes.add(rules + group);
        try (Core c=new Core(ctx,subs,null,"demo",groups,routes, name -> new FileInputStream(new File(ctx.root, name)))) {
            if (c.nodes.length()!=2) throw new IOException("subscription");
            Process p=new ProcessBuilder(ctx.root+"/libmihomo.so","-t","-d",c.dir.getPath(),"-f",c.dir+"/config.yaml").inheritIO().start();
            if (p.waitFor()!=0) throw new IOException("config");
            c.select(alpha);
            int delay=c.delay(alpha,"http://127.0.0.1:"+a+"/generate_204");
            System.out.println("delay="+delay);
            if (delay<0) throw new IOException("delay");
            probe(c,c.socks,41);
            probe(c,c.routePorts.get(beta),42);
            probe(c,c.routePorts.get(rules),41,"8.8.8.8",12345);
            probe(c,c.routePorts.get(rules + beta),42,"8.8.8.8",12345);
            try (ServerSocket direct = new ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))) {
                direct.setSoTimeout(5000);
                Thread echo = new Thread(() -> {
                    try (Socket peer = direct.accept()) {
                        peer.getInputStream().read();
                        peer.getOutputStream().write(43);
                    } catch (IOException e) { throw new RuntimeException(e); }
                });
                echo.start();
                probe(c,c.routePorts.get(rules + beta),43,"127.0.0.1",direct.getLocalPort());
                echo.join();
            }
            c.select(beta);
            probe(c,c.routePorts.get(rules),42,"8.8.8.8",12345);
            probe(c,c.routePorts.get(rules + group),41,"8.8.8.8",12345);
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
        concurrentTests();
        System.out.println("PASS");
        System.exit(0);
    }
}