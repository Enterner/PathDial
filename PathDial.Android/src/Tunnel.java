package io.pathdial.android;

import android.app.*;
import android.content.Intent;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.VpnService;
import android.os.*;
import android.view.View;
import android.widget.RemoteViews;
import java.io.*;
import java.nio.file.Files;
import java.util.Set;
import java.util.concurrent.atomic.AtomicBoolean;
import hev.htproxy.TProxyService;

public final class Tunnel extends VpnService {
    private static final String CHANNEL = "vpn";
    private static final String STOP = "io.pathdial.android.STOP";
    private final AtomicBoolean stopping = new AtomicBoolean();
    private volatile boolean reloading;
    private Dial dial;
    private volatile Core core;
    private Set<String> applied = java.util.Collections.emptySet();
    private File tunnelConfig;
    private ParcelFileDescriptor fd;
    private boolean started;
    private AppRouter router;
    private java.util.Map<Integer,Integer> appliedRoutes = java.util.Collections.emptyMap();

    private java.util.Map<Integer,Integer> resolveRoutes(Core engine) throws Exception {
        java.util.Map<Integer,Integer> table = new java.util.HashMap<>();
        if (dial.targets().isEmpty()) return table;
        for (String pkg : dial.effectiveApps()) {
            if (getPackageName().equals(pkg)) continue;
            try {
                int uid = getPackageManager().getPackageUid(pkg, 0);
                String wire = dial.effectiveRoute(pkg);
                int port = wire.isEmpty() ? engine.socks : engine.routePorts.getOrDefault(wire, -1);
                if (port < 0) throw new Core.Problem("独立线路未加载，请重新选择线路");
                Integer old = table.put(uid, port);
                if (old != null && old != port) throw new Core.Problem("共享 UID 的应用需要选择相同线路");
            } catch (PackageManager.NameNotFoundException ignored) {}
        }
        return table;
    }

    private void startForwarding() throws Exception {
        appliedRoutes = resolveRoutes(core);
        if (!appliedRoutes.isEmpty())
            router = new AppRouter(getSystemService(ConnectivityManager.class)::getConnectionOwnerUid, appliedRoutes);
        dial.restartTrafficCounters();
        started = TProxyService.TProxyStartService(tunnelConfig.getPath(), fd.getFd());
    }

    private void stopForwarding() {
        if (started) {
            if (TProxyService.TProxyIsRunning()) {
                long[] stats = TProxyService.TProxyGetStats();
                dial.updateTraffic(stats[1], stats[3]);
            }
            TProxyService.TProxyStopService();
        }
        started = false;
        if (router != null) { router.close(); router = null; }
    }
    private ConnectivityManager.NetworkCallback networkCallback;
    private volatile Network lastNetwork;

    private Notification notification() {
        PendingIntent open = PendingIntent.getActivity(this, 0, new Intent(this, MainActivity.class),
                PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this, 1, new Intent(this, Tunnel.class).setAction(STOP),
                PendingIntent.FLAG_IMMUTABLE);
        String label = dial.activeDisplayLabel();
        boolean connected = dial.connected();
        String title = connected ? "PathDial · " + label : "PathDial 正在启动";
        String body;
        RemoteViews views = new RemoteViews(getPackageName(), R.layout.notification_tunnel);
        views.setTextViewText(R.id.notif_title, connected ? label : "PathDial 正在启动");
        if (connected) {
            Integer ms = dial.activeDelay();
            String delayText = ms == null ? "延迟 --" : ms == 0 ? "测速中" : ms < 0 ? "超时" : ms + " ms";
            String downText = Dial.formatSpeed(dial.downSpeed);
            String upText = Dial.formatSpeed(dial.upSpeed);
            String totalText = "总计 " + Dial.formatBytes(dial.txBytes + dial.rxBytes);
            body = "下载 " + downText + " · 上传 " + upText + " · " + totalText + " · " + delayText;
            views.setViewVisibility(R.id.notif_delay, View.VISIBLE);
            views.setTextViewText(R.id.notif_delay, delayText);
            views.setViewVisibility(R.id.notif_metrics, View.VISIBLE);
            views.setViewVisibility(R.id.notif_starting, View.GONE);
            views.setTextViewText(R.id.notif_down, downText);
            views.setTextViewText(R.id.notif_up, upText);
            views.setTextViewText(R.id.notif_total, totalText);
        } else {
            body = dial.presetName() + " · " + label;
            views.setViewVisibility(R.id.notif_delay, View.GONE);
            views.setViewVisibility(R.id.notif_metrics, View.GONE);
            views.setViewVisibility(R.id.notif_starting, View.VISIBLE);
            views.setTextViewText(R.id.notif_starting, body);
        }
        return new Notification.Builder(this, CHANNEL).setContentIntent(open)
                .setSmallIcon(R.drawable.notification).setContentTitle(title)
                .setContentText(body)
                .setStyle(new Notification.DecoratedCustomViewStyle())
                .setCustomContentView(views)
                .setCustomBigContentView(views)
                .setVisibility(Notification.VISIBILITY_PRIVATE).setOngoing(true).setOnlyAlertOnce(true)
                .addAction(new Notification.Action.Builder(null, "断开", stop).build()).build();
    }

    void notifyState() {
        if (!stopping.get()) getSystemService(NotificationManager.class).notify(1, notification());
    }

    @Override public int onStartCommand(Intent intent, int flags, int id) {
        if (intent == null || STOP.equals(intent.getAction())) {
            if (dial == null) stopSelf(); else disconnect();
            return START_NOT_STICKY;
        }
        if (dial != null) return START_NOT_STICKY;
        dial = (Dial) getApplication();
        dial.service = this;
        getSystemService(NotificationManager.class).createNotificationChannel(
                new NotificationChannel(CHANNEL, "连接状态", NotificationManager.IMPORTANCE_LOW));
        startForeground(1, notification());
        dial.busy = "建立连接";
        dial.error = "";
        dial.changed(false);
        dial.serial.execute(() -> {
            try {
                startTunnel();
                if (!stopping.get()) {
                    dial.connectedAt = SystemClock.elapsedRealtime();
                    dial.busy = "";
                    registerNetworkWatch();
                    dial.event("VPN 已建立");
                    dial.checkHealth();
                    dial.main.post(this::notifyState);
                    dial.main.postDelayed(monitor, 1000);
                    dial.changed(false);
                }
            } catch (Exception | UnsatisfiedLinkError e) {
                dial.fail(e instanceof Exception ? (Exception)e : new IOException(), "VPN 启动失败，请检查授权及设备架构");
                disconnect();
            }
        });
        return START_NOT_STICKY;
    }

    private Builder createBuilder() throws Exception {
        if (VpnService.prepare(this) != null) throw new Core.Problem("需要授权才能建立 VPN");
        Builder builder = new Builder().setSession("PathDial").setMtu(1500).setMetered(false)
                .addAddress("198.18.0.1", 30).addAddress("fc00::1", 126)
                .addRoute("0.0.0.0", 0).addRoute("::", 0).addDnsServer("198.18.0.2");
        Set<String> effective = dial.effectiveApps();
        int count = 0;
        for (String pkg : effective) {
            if (getPackageName().equals(pkg)) continue;
            try { builder.addAllowedApplication(pkg); count++; }
            catch (PackageManager.NameNotFoundException ignored) {
                // Ignore uninstalled apps or companion dependencies instead of failing whole tunnel.
            }
        }
        // An empty Android allow list means every UID, never establish one.
        if (count == 0) throw new Core.Problem("当前预设没有可用的已安装应用");
        if (count < effective.size())
            dial.event("有 " + (effective.size() - count) + " 个应用或依赖不可用");
        applied = effective;
        return builder;
    }

    private File writeTunnelConfig(Core engine) throws IOException {
        File config = new File(engine.dir, "tunnel.yml");
        // Milliseconds. The library's 300 s default can expire a pooled
        // connection between chat turns while the VPN itself is still active.
        String yaml = "tunnel:\n  mtu: 1500\n  ipv4: 198.18.0.1\n  ipv6: 'fc00::1'\n"
                + "socks5:\n  address: 127.0.0.1\n  port: " + engine.socks
                + "\n  udp: 'udp'\n  username: 'pathdial'\n  password: '" + engine.secret + "'\n"
                + "mapdns:\n  address: 198.18.0.2\n  port: 53\n  network: 100.64.0.0\n"
                + "  netmask: 255.192.0.0\n  cache-size: 10000\n"
                + "misc:\n  tcp-buffer-size: 65536\n  connect-timeout: 10000\n"
                + "  tcp-read-write-timeout: 900000\n  udp-read-write-timeout: 60000\n"
                + "  limit-nofile: 65535\n";
        Files.write(config.toPath(), yaml.getBytes("UTF-8"));
        return config;
    }

    private void startTunnel() throws Exception {
        Builder builder = createBuilder();
        core = dial.engine();
        tunnelConfig = writeTunnelConfig(core);
        if (stopping.get()) return;
        fd = builder.establish();
        if (fd == null) throw new Core.Problem("VPN 授权已撤销");
        startForwarding();
        Thread.sleep(200);
        if (!started || !TProxyService.TProxyIsRunning()) throw new Core.Problem("转发服务启动失败");
    }

    /**
     * Hot-reloads the VPN interface (and optionally Mihomo core) while keeping VpnService alive.
     * Must be invoked on dial.serial.
     */
    void reload(boolean rebuildCore) throws Exception {
        if (stopping.get()) return;
        if (!rebuildCore && applied.equals(dial.effectiveApps()) && appliedRoutes.equals(resolveRoutes(core))) {
            dial.main.post(this::notifyState);
            return;
        }
        reloading = true;
        try {
            Builder builder = createBuilder();
            if (rebuildCore || core == null || !core.alive()) {
                core = dial.engine();
                tunnelConfig = writeTunnelConfig(core);
            }
            if (stopping.get()) return;
            stopForwarding();
            if (fd != null) {
                try { fd.close(); } catch (IOException ignored) {}
                fd = null;
            }
            fd = builder.establish();
            if (fd == null) {
                disconnect();
                throw new Core.Problem("VPN 授权已撤销");
            }
            startForwarding();
            Thread.sleep(150);
            if (!started || !TProxyService.TProxyIsRunning()) {
                disconnect();
                throw new Core.Problem("热更新路由失败，请重新连接");
            }
            dial.event(rebuildCore ? "订阅变更，重建隧道" : "代理范围变更，重建隧道");
            if (rebuildCore) dial.checkHealth();
            dial.main.post(this::notifyState);
        } catch (Exception e) {
            disconnect();
            throw e;
        } finally {
            reloading = false;
        }
    }

    private final RuntimePolicy policy = new RuntimePolicy();

    // Keep the VPN descriptor open during recovery. Never request new VPN consent here.
    private void recoverForwarding() {
        boolean authorized;
        try { authorized = VpnService.prepare(this) == null; }
        catch (RuntimeException e) { authorized = false; }
        if (!authorized || !policy.allowRecovery(SystemClock.elapsedRealtime())) {
            dial.error = "转发服务不可用，请重新连接";
            disconnect();
            return;
        }
        reloading = true;
        dial.busy = "恢复连接";
        dial.event("转发服务中断，尝试恢复");
        dial.changed(false);
        dial.serial.execute(() -> {
            try {
                if (stopping.get()) return;
                stopForwarding();
                dial.cancelTests();
                core = dial.engine();
                tunnelConfig = writeTunnelConfig(core);
                if (stopping.get()) return;
                startForwarding();
                Thread.sleep(200);
                if (stopping.get()) return;
                if (started && TProxyService.TProxyIsRunning() && core.alive()) {
                    dial.event("转发服务已恢复");
                    dial.checkHealth();
                }
            } catch (Exception e) {
                dial.event("恢复失败，等待复查");
            } finally {
                dial.main.post(() -> {
                    reloading = false;
                    if (stopping.get()) return;
                    dial.busy = "";
                    dial.changed(false);
                    dial.main.postDelayed(monitor, 1000);
                });
            }
        });
    }

    private int monitorTick;
    private final Runnable monitor = new Runnable() {
        @Override public void run() {
            if (stopping.get()) return;
            if (reloading) {
                dial.main.postDelayed(this, 1000);
                return;
            }
            if (++monitorTick % 2 == 0 && !dial.locked() &&
                    (core == null || !core.alive() || !started || !TProxyService.TProxyIsRunning())) {
                recoverForwarding();
                return;
            }
            boolean background = dial.listener == null;
            if (dial.connected() && started && (!background || monitorTick % 5 == 0) && TProxyService.TProxyIsRunning()) {
                long[] stats = TProxyService.TProxyGetStats();
                dial.updateTraffic(stats[1], stats[3]);
                if ((background || monitorTick % 2 == 0) && dial.groups().length() > 0) dial.pollGroupHits();
                notifyState();
            }
            dial.main.postDelayed(this, 1000);
        }
    };

    private void registerNetworkWatch() {
        try {
            ConnectivityManager cm = getSystemService(ConnectivityManager.class);
            if (cm == null) return;
            // PathDial is excluded from its own VPN. Only watch this process's
            // actual default network. A second available link is not a handover.
            networkCallback = new ConnectivityManager.NetworkCallback() {
                @Override public void onAvailable(Network network) {
                    Network prev = lastNetwork;
                    lastNetwork = network;
                    if (prev == null || stopping.get()) return;
                    dial.event("默认网络已切换");
                    // Leave usable streams alone. A probe never replays user requests.
                    dial.serial.execute(() -> {
                        if (dial.service == Tunnel.this && !stopping.get() && network.equals(lastNetwork)) dial.checkHealth(2);
                    });
                }
                @Override public void onLost(Network network) {
                    if (network.equals(lastNetwork) && !stopping.get()) {
                        dial.event("默认网络中断");
                        dial.serial.execute(() -> {
                            if (dial.service == Tunnel.this && network.equals(lastNetwork))
                                dial.markOffline();
                        });
                    }
                }
            };
            cm.registerDefaultNetworkCallback(networkCallback, dial.main);
        } catch (Exception ignored) {}
    }

    private void unregisterNetworkWatch() {
        ConnectivityManager.NetworkCallback cb = networkCallback;
        networkCallback = null;
        if (cb == null) return;
        try {
            ConnectivityManager cm = getSystemService(ConnectivityManager.class);
            if (cm != null) cm.unregisterNetworkCallback(cb);
        } catch (Exception ignored) {}
    }

    void disconnect() {
        if (!stopping.compareAndSet(false, true)) return;
        unregisterNetworkWatch();
        dial.busy = "断开连接";
        dial.changed(false);
        dial.serial.execute(() -> {
            stopForwarding();
            if (fd != null) {
                try { fd.close(); } catch (IOException ignored) {}
                fd = null;
            }
            dial.event("VPN 已断开");
            dial.endSession();
            dial.main.post(() -> {
                dial.main.removeCallbacks(monitor);
                stopForeground(STOP_FOREGROUND_REMOVE);
                stopSelf();
                dial.service = null;
                dial.busy = "";
                dial.changed(false);
            });
        });
    }

    @Override public void onRevoke() { if (dial != null) disconnect(); else stopSelf(); }
    @Override public void onDestroy() {
        if (dial != null) disconnect();
        super.onDestroy();
    }
}
