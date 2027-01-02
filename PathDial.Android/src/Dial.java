package io.pathdial.android;

import android.app.Application;
import android.net.Uri;
import android.os.*;
import android.widget.Toast;
import org.json.*;
import java.io.*;
import java.util.*;
import java.util.concurrent.*;
import static java.nio.charset.StandardCharsets.UTF_8;

public final class Dial extends Application {
    interface Job { void run() throws Exception; }
    interface Listener { void update(boolean delaysOnly); }
    final Handler main = new Handler(Looper.getMainLooper());
    final ExecutorService serial = Executors.newSingleThreadExecutor();
    private final ExecutorService tests = Executors.newFixedThreadPool(16);
    private final Map<String,Deque<Integer>> historyByNode = new LinkedHashMap<>();
    synchronized String latencyHistory(String name) {
        Deque<Integer> recent = historyByNode.get(name);
        if (recent == null) return "暂无测速记录";
        List<String> labels = new ArrayList<>();
        int failures = 0;
        for (int ms : recent) {
            if (ms <= 0) failures++;
            labels.add(ms <= 0 ? "超时" : ms + " ms");
        }
        return "最近 " + labels.size() + " 次 · " + failures + " 次失败\n" + String.join(" / ", labels);
    }
    private synchronized void recordDelay(String name, int ms) {
        Deque<Integer> recent = historyByNode.computeIfAbsent(name, key -> new ArrayDeque<>());
        if (recent.size() >= 8) recent.removeFirst();
        recent.addLast(ms);
        delays.put(name, ms > 0 ? ms : -1);
    }
    private synchronized void clearDelays() {
        historyByNode.clear();
        delays.clear();
    }
    private final Map<String,Integer> delays = new ConcurrentHashMap<>();
    private final Map<String, Core.GroupHit> groupHits = new ConcurrentHashMap<>();
    private volatile String lastActiveHit = "";
    private volatile int generation;
    private volatile int probe;
    private final ExecutorService healthWorker = Executors.newSingleThreadExecutor();
    private final ExecutorService updateWorker = Executors.newSingleThreadExecutor();
    private static final long UPDATE_CHECK_INTERVAL_MS = 6L * 3600L * 1000L;
    volatile AppUpdate.Release availableUpdate;
    volatile boolean checkingUpdate;
    volatile boolean downloadingUpdate;
    volatile int updatePercent = -1;
    volatile long updateReceived;
    volatile long updateTotal;
    volatile long updateSpeed;
    volatile String updateStatus = "";
    private volatile long lastUpdateCheckAt;
    private final Deque<String> events = new ArrayDeque<>();
    volatile String health = "";
    volatile long checkedAt;
    private final Set<String> pendingTests = ConcurrentHashMap.newKeySet();
    Listener listener;
    QuickTile tile;
    static final String[] PROBES = {"https://www.gstatic.com/generate_204",
            "https://cp.cloudflare.com/generate_204", "https://www.google.com/generate_204"};

    int probeIndex() {
        int index = getSharedPreferences("options", 0).getInt("probe", 0);
        return index >= 0 && index < PROBES.length ? index : 0;
    }

    int themeIndex() {
        int index = getSharedPreferences("options", 0).getInt("theme", 0);
        return index >= 0 && index <= 2 ? index : 0;
    }

    void setThemeIndex(int index) {
        int clamped = Math.max(0, Math.min(2, index));
        getSharedPreferences("options", 0).edit().putInt("theme", clamped).apply();
        Design.applyPalette(clamped);
        changed(false);
    }

    boolean compactNodeNames() {
        return getSharedPreferences("options", 0).getBoolean("compact_node_names", false);
    }

    void setCompactNodeNames(boolean enabled) {
        getSharedPreferences("options", 0).edit().putBoolean("compact_node_names", enabled).apply();
        changed(false);
        Tunnel t = service;
        if (t != null) main.post(t::notifyState);
    }

    String displayNodeName(String raw) {
        return formatNodeName(raw, compactNodeNames());
    }

    static String formatNodeName(String raw, boolean compact) {
        if (raw == null) return "";
        if (!compact) return raw;
        String text = raw.trim();
        if (text.isEmpty()) return raw;
        // Strip bracketed tags like [推荐], (IPLC), 【高速】
        text = text.replaceAll("\\s*[\\(\\[（【\\{][^\\)\\]）】\\}]*[\\)\\]）】\\}]", "");
        // Strip trailing separator and descriptor like " | 推荐", " · 高速", " - 专线", " / 倍率"
        text = text.replaceAll("\\s*(?:[|｜·•/]|\\s[-—–_]+\\s).*$", "");
        // Strip common trailing promo/tag keywords when separated or appended
        text = text.replaceAll("(?:\\s+|(?<=\\d))(?:推荐|优选|高速|低延迟|稳定|解锁|原生|家宽|专线|直连|中转|备用|免费|VIP|Pro|Plus|IPLC|IEPL|BGP|CN2|GIA|\\d+(?:\\.\\d+)?[xX倍]|[xX]\\d+(?:\\.\\d+)?).*$", "");
        text = text.trim();
        return text.isEmpty() ? raw : text;
    }

    void changeProbe(int index) {
        job("切换测速地址", () -> {
            getSharedPreferences("options", 0).edit().putInt("probe", index).apply();
            probe++;
            cancelTests();
            clearDelays();
            if (service == null) release();
            health = "";
            checkHealth();
        });
    }
    private final Runnable reportTests = () -> {
        if (listener != null) listener.update(true);
    };
    private volatile JSONObject state = new JSONObject();
    private Vault vault;
    private volatile Core core;
    volatile Tunnel service;
    volatile String busy = "读取本机配置";
    volatile String error = "";
    volatile int remaining;
    volatile long connectedAt;
    volatile long txBytes, rxBytes, upSpeed, downSpeed;
    final long[] downHistory = new long[24];
    final long[] upHistory = new long[24];
    int historyCursor;
    private long lastSampleAt;
    volatile boolean ready;

    @Override public void onCreate() {
        super.onCreate();
        System.setProperty("http.maxConnections", "32");
        serial.execute(() -> {
            try {
                File[] old = getCacheDir().listFiles(f -> f.getName().startsWith("dial-"));
                if (old != null) for (File file : old) Core.clear(file);
                vault = new Vault(getNoBackupFilesDir());
                try { state = normalize(new JSONObject(new String(vault.load("settings"), UTF_8))); }
                catch (FileNotFoundException firstRun) { state = normalize(new JSONObject()); }
                ready = true;
            } catch (Exception e) { error = "无法读取加密配置，请解锁设备后重启应用"; }
            finally { busy = ""; changed(false); }
        });
    }

    private JSONObject normalize(JSONObject raw) throws JSONException {
        JSONObject next = new JSONObject(raw.toString());
        JSONArray presets = next.optJSONArray("presets");
        if (presets == null || presets.length() == 0) {
            presets = new JSONArray();
            JSONArray legacyApps = next.optJSONArray("apps");
            if (legacyApps == null) legacyApps = new JSONArray();
            presets.put(new JSONObject().put("id", "default").put("name", "默认").put("apps", legacyApps));
            next.put("presets", presets);
            next.put("currentPreset", "default");
        }
        String currentPreset = next.optString("currentPreset");
        boolean found = false;
        for (int i = 0; i < presets.length(); i++) {
            if (currentPreset.equals(presets.optJSONObject(i).optString("id"))) { found = true; break; }
        }
        if (!found) next.put("currentPreset", presets.getJSONObject(0).getString("id"));
        if (next.optJSONObject("appDeps") == null) next.put("appDeps", new JSONObject());
        return next;
    }

    void changed(boolean partial) {
        if (partial) {
            if (!main.hasCallbacks(reportTests)) main.postDelayed(reportTests, 120);
            return;
        }
        main.post(() -> {
            if (listener != null) listener.update(false);
            if (tile != null) tile.refresh();
        });
    }

    synchronized void event(String message) {
        if (events.size() >= 20) events.removeFirst();
        events.addLast(new java.text.SimpleDateFormat("HH:mm:ss", Locale.CHINA).format(new Date())
                + "   " + message);
    }

    synchronized String history() {
        return events.isEmpty() ? "本次运行暂无记录" : String.join("\n", events);
    }

    // All session changes and result publication run on serial. The request itself
    // must never block stop, a node switch, or a route change.
    void checkHealth() { checkHealth(0); }

    void checkHealth(int retries) {
        Core active = core;
        if (!connected() || active == null) return;
        int id = ++probe;
        String activeGroupId = selectedGroupId();
        if (!activeGroupId.isEmpty()) {
            pollGroupHits();
            return;
        }
        String currentNode = node();
        String wire = Core.prefixFor(current()) + currentNode;
        health = "检测中";
        checkedAt = SystemClock.elapsedRealtime();
        changed(true);
        healthWorker.execute(() -> {
            if (probe != id) return;
            int ms = active.delay(wire, PROBES[probeIndex()]);
            serial.execute(() -> {
                if (probe != id || !connected() || core != active || !node().equals(currentNode) || !selectedGroupId().isEmpty()) return;
                health = ms > 0 ? "检测通过" : "检测失败";
                checkedAt = SystemClock.elapsedRealtime();
                if (!pendingTests.contains(currentNode)) recordDelay(currentNode, ms);
                event(ms > 0 ? "节点检测通过 · " + ms + " ms" : "节点检测失败");
                if (ms <= 0 && retries > 0) main.postDelayed(() -> serial.execute(() -> {
                    if (probe == id && core == active && connected()) checkHealth(retries - 1);
                }), 5000);
                changed(true);
                Tunnel t = service;
                if (t != null) main.post(t::notifyState);
            });
        });
    }

    volatile boolean readingConnections;
    volatile String diagnosing = "";

    void connections(Map<String,String> labels, java.util.function.Consumer<String> display) {
        Core active = core;
        if (!connected() || active == null || readingConnections) return;
        readingConnections = true;
        changed(true);
        tests.execute(() -> {
            try {
                String report = active.connectionReport(labels);
                main.post(() -> { if (active == core && connected()) display.accept(report); });
            } catch (Exception e) { hint("读取活跃连接失败，请重试"); }
            finally { readingConnections = false; changed(true); }
        });
    }

    void diagnoseApp(String pkg, java.util.function.Consumer<String> display) {
        Core active = core;
        if (locked() || !connected() || active == null) { hint("请先连接 VPN"); return; }
        if (!apps().contains(pkg)) { hint("该应用的代理开关已关闭"); return; }
        String route = route(pkg);
        String target = route.isEmpty() ? activeWireTarget() : route;
        String url = PROBES[probeIndex()];
        if (!diagnosing.isEmpty()) { hint("正在检测应用线路"); return; }
        diagnosing = pkg;
        changed(true);
        tests.execute(() -> {
            int ms;
            try { ms = active.delay(target, url); }
            finally { diagnosing = ""; changed(true); }
            main.post(() -> {
                if (core != active || !connected() || !apps().contains(pkg) || !route.equals(route(pkg))
                        || (route.isEmpty() && !target.equals(activeWireTarget()))) return;
                display.accept("VPN 已连接 · 应用已启用\n" + Uri.parse(url).getHost()
                        + (ms > 0 ? " 可达 · " + ms + " ms" : " 检测失败")
                        + "\n仅检测配置线路到测速地址的连通性，无法证明应用实际请求成功。");
            });
        });
    }

    private final java.util.concurrent.atomic.AtomicBoolean polling = new java.util.concurrent.atomic.AtomicBoolean();
    void pollGroupHits() {
        Core active = core;
        JSONArray gList = groups();
        if (!connected() || active == null || gList.length() == 0 || !polling.compareAndSet(false, true)) return;
        healthWorker.execute(() -> {
            Map<String, Core.GroupHit> fresh;
            try { fresh = active.queryGroupHits(gList); }
            finally { polling.set(false); }
            serial.execute(() -> {
                if (!connected() || core != active) return;
                boolean uiChanged = false;
                for (Map.Entry<String, Core.GroupHit> e : fresh.entrySet()) {
                    Core.GroupHit prev = groupHits.put(e.getKey(), e.getValue());
                    if (prev == null || !prev.nodeName.equals(e.getValue().nodeName)
                            || prev.delayMs != e.getValue().delayMs) uiChanged = true;
                }
                String activeGid = selectedGroupId();
                if (!activeGid.isEmpty()) {
                    Core.GroupHit hit = fresh.get(activeGid);
                    if (hit != null && !hit.nodeName.isEmpty()) {
                        String key = hit.subId + ":" + hit.nodeName;
                        if (!lastActiveHit.isEmpty() && !lastActiveHit.equals(key)) {
                            active.resetGlobal();
                            JSONObject ag = activeGroup();
                            String gName = ag == null ? "策略组" : ag.optString("name", "策略组");
                            event("策略组「" + gName + "」自动切换至 " + hit.nodeName);
                        }
                        lastActiveHit = key;
                        checkedAt = SystemClock.elapsedRealtime();
                        health = hit.delayMs > 0 ? "检测通过" : "";
                    }
                }
                if (uiChanged) {
                    changed(true);
                    Tunnel t = service;
                    if (t != null) main.post(t::notifyState);
                }
            });
        });
    }

    void markOffline() {
        probe++;
        health = "网络中断";
        checkedAt = SystemClock.elapsedRealtime();
        changed(true);
    }

    void hint(String msg) {
        main.post(() -> Toast.makeText(this, msg, Toast.LENGTH_SHORT).show());
    }

    void fail(Exception e, String fallback) {
        error = e instanceof Core.Problem ? e.getMessage() : fallback;
        android.util.Log.w("PathDial", fallback + " (" + e.getClass().getSimpleName() + ")");
        hint(error);
    }

    boolean locked() { return !ready || !busy.isEmpty(); }
    boolean connected() { return connectedAt != 0; }
    private volatile String busyTarget = "";

    boolean working(String target) {
        return !busy.isEmpty() && busyTarget.equals(target);
    }

    void job(String label, Job action) { job(label, "", action); }

    private void job(String label, String target, Job action) {
        if (locked()) { hint("请等待当前操作完成"); return; }
        busyTarget = target;
        busy = label;
        error = "";
        changed(false);
        serial.execute(() -> {
            try { action.run(); }
            catch (Exception e) { fail(e, label + "失败，请检查网络或配置"); }
            finally { busyTarget = ""; busy = ""; changed(false); }
        });
    }

    JSONArray profiles() { return state.optJSONArray("profiles") == null ? new JSONArray() : state.optJSONArray("profiles"); }
    String current() { return state.optString("current"); }
    JSONObject profile(String id) {
        JSONArray all = profiles();
        for (int i = 0; i < all.length(); i++) {
            JSONObject p = all.optJSONObject(i);
            if (p.optString("id").equals(id)) return p;
        }
        return new JSONObject();
    }
    JSONObject active() { return profile(current()); }
    JSONArray nodes() {
        JSONArray items = active().optJSONArray("nodes");
        return items == null ? new JSONArray() : items;
    }
    String node() { return active().optString("node"); }

    JSONArray presets() {
        JSONArray items = state.optJSONArray("presets");
        return items == null ? new JSONArray() : items;
    }
    String currentPresetId() { return state.optString("currentPreset", "default"); }
    JSONObject preset(String id) {
        JSONArray all = presets();
        for (int i = 0; i < all.length(); i++) {
            JSONObject p = all.optJSONObject(i);
            if (p.optString("id").equals(id)) return p;
        }
        return all.length() > 0 ? all.optJSONObject(0) : new JSONObject();
    }
    JSONObject currentPreset() { return preset(currentPresetId()); }
    String presetName() { return currentPreset().optString("name", "默认"); }

    JSONArray groups() {
        JSONArray g = currentPreset().optJSONArray("groups");
        return g == null ? new JSONArray() : g;
    }

    String selectedGroupId() {
        String id = currentPreset().optString("selectedGroup");
        if (id.isEmpty()) return "";
        JSONArray g = groups();
        for (int i = 0; i < g.length(); i++) {
            if (id.equals(g.optJSONObject(i).optString("id"))) return id;
        }
        return "";
    }

    JSONObject activeGroup() {
        String id = selectedGroupId();
        if (id.isEmpty()) return null;
        JSONArray g = groups();
        for (int i = 0; i < g.length(); i++) {
            JSONObject item = g.optJSONObject(i);
            if (id.equals(item.optString("id"))) return item;
        }
        return null;
    }

    Core.GroupHit groupHit(String groupId) {
        return groupHits.get(groupId);
    }

    String profileName(String subId) {
        JSONObject p = profile(subId);
        String name = p.optString("name");
        return name.isEmpty() ? "未知订阅" : name;
    }

    String activeDisplayLabel() {
        JSONObject ag = activeGroup();
        if (ag != null) {
            Core.GroupHit hit = groupHits.get(ag.optString("id"));
            if (hit != null && !hit.nodeName.isEmpty())
                return ag.optString("name") + " → " + displayNodeName(hit.nodeName);
            return ag.optString("name");
        }
        return displayNodeName(node());
    }

    Integer activeDelay() {
        JSONObject ag = activeGroup();
        if (ag != null) {
            Core.GroupHit hit = groupHits.get(ag.optString("id"));
            return (hit != null && hit.delayMs > 0) ? Integer.valueOf(hit.delayMs) : null;
        }
        return latency(node());
    }

    private String activeWireTarget() {
        String gid = selectedGroupId();
        if (!gid.isEmpty()) return Core.groupWireName(gid);
        return Core.prefixFor(current()) + node();
    }

    boolean hasOtherPresetGroups() {
        JSONArray all = presets();
        String cur = currentPresetId();
        for (int i = 0; i < all.length(); i++) {
            JSONObject p = all.optJSONObject(i);
            if (p == null || cur.equals(p.optString("id"))) continue;
            JSONArray g = p.optJSONArray("groups");
            if (g != null && g.length() > 0) return true;
        }
        return false;
    }

    /** User-selected primary apps in the active preset. */
    Set<String> apps() {
        Set<String> chosen = new LinkedHashSet<>();
        JSONArray array = currentPreset().optJSONArray("apps");
        if (array != null) for (int i = 0; i < array.length(); i++) {
            String pkg = array.optString(i);
            if (!pkg.isEmpty()) chosen.add(pkg);
        }
        return chosen;
    }

    Set<String> library() {
        Set<String> saved = names(currentPreset().optJSONArray("library"));
        saved.addAll(apps());
        return saved;
    }

    String route(String pkg) {
        JSONObject config = currentPreset().optJSONObject("routes");
        return config == null ? "" : config.optString(pkg);
    }

    boolean ruleMode(String pkg) {
        JSONObject modes = currentPreset().optJSONObject("ruleModes");
        return modes != null && modes.optBoolean(pkg);
    }

    private String routeKey(String pkg) {
        return (ruleMode(pkg) ? Core.RULE_PREFIX : "") + route(pkg);
    }

    Set<String> targets() {
        Set<String> result = new LinkedHashSet<>();
        for (String pkg : apps()) if (!routeKey(pkg).isEmpty()) result.add(routeKey(pkg));
        return result;
    }

    String effectiveRoute(String pkg) {
        if (apps().contains(pkg)) return routeKey(pkg);
        Set<String> choices = new HashSet<>();
        for (String owner : owners(pkg)) choices.add(routeKey(owner));
        return choices.size() == 1 ? choices.iterator().next() : "";
    }

    void saveApp(String pkg, boolean keep, String wire) {
        saveApp(pkg, keep, wire, false);
    }

    void saveApp(String pkg, boolean keep, String wire, boolean rules) {
        job("保存应用", (library().contains(pkg) && keep ? "route:" : "app:") + pkg, () -> {
            Set<String> saved = library();
            Set<String> active = apps();
            if (keep) saved.add(pkg);
            else { saved.remove(pkg); active.remove(pkg); }
            JSONArray next = copyPresetsWith(currentPresetId(), null, active);
            for (int i = 0; i < next.length(); i++) {
                JSONObject p = next.getJSONObject(i);
                if (!p.getString("id").equals(currentPresetId())) continue;
                p.put("library", new JSONArray(saved));
                JSONObject routes = p.optJSONObject("routes");
                if (routes == null) routes = new JSONObject();
                if (!keep || wire.isEmpty()) routes.remove(pkg);
                else routes.put(pkg, wire);
                p.put("routes", routes);
                JSONObject modes = p.optJSONObject("ruleModes");
                if (modes == null) modes = new JSONObject();
                if (keep && rules) modes.put(pkg, true);
                else modes.remove(pkg);
                p.put("ruleModes", modes);
            }
            commit(profiles(), current(), next, currentPresetId(), appDepsMap());
            applyLiveRoutesIfNeeded(false);
        });
    }

    JSONObject appDepsMap() {
        JSONObject map = state.optJSONObject("appDeps");
        return map == null ? new JSONObject() : map;
    }

    boolean localDeps(String pkg) {
        JSONObject overrides = currentPreset().optJSONObject("overrides");
        return overrides != null && overrides.has(pkg);
    }

    boolean hasDepsConfig(String pkg) {
        return localDeps(pkg) || appDepsMap().has(pkg);
    }

    Set<String> globalDeps(String pkg) { return names(appDepsMap().optJSONArray(pkg)); }

    Set<String> depsOf(String pkg) {
        return localDeps(pkg) ? names(currentPreset().optJSONObject("overrides").optJSONArray(pkg))
                : globalDeps(pkg);
    }

    List<String> owners(String dep) {
        List<String> result = new ArrayList<>();
        for (String pkg : apps()) if (depsOf(pkg).contains(dep)) result.add(pkg);
        return result;
    }

    /** All configured apps (active or inactive in current preset) whose dependency list contains dep. */
    List<String> allOwners(String dep) {
        LinkedHashSet<String> result = new LinkedHashSet<>(owners(dep));
        Set<String> candidates = new LinkedHashSet<>();
        JSONObject overrides = currentPreset().optJSONObject("overrides");
        if (overrides != null) {
            Iterator<String> it = overrides.keys();
            while (it.hasNext()) candidates.add(it.next());
        }
        Iterator<String> it = appDepsMap().keys();
        while (it.hasNext()) candidates.add(it.next());
        for (String pkg : candidates) {
            if (!pkg.equals(dep) && depsOf(pkg).contains(dep)) result.add(pkg);
        }
        return new ArrayList<>(result);
    }

    private long txBase, rxBase;

    synchronized void restartTrafficCounters() {
        txBase = txBytes;
        rxBase = rxBytes;
        lastSampleAt = 0;
    }

    synchronized void updateTraffic(long tx, long rx) {
        tx += txBase;
        rx += rxBase;
        long now = SystemClock.elapsedRealtime();
        if (lastSampleAt > 0 && now > lastSampleAt) {
            long elapsed = now - lastSampleAt;
            upSpeed = Math.max(0L, tx - txBytes) * 1000L / elapsed;
            downSpeed = Math.max(0L, rx - rxBytes) * 1000L / elapsed;
        } else {
            upSpeed = 0;
            downSpeed = 0;
        }
        txBytes = Math.max(0L, tx);
        rxBytes = Math.max(0L, rx);
        downHistory[historyCursor] = downSpeed;
        upHistory[historyCursor] = upSpeed;
        historyCursor = (historyCursor + 1) % downHistory.length;
        lastSampleAt = now;
    }

    static String formatBytes(long b) {
        if (b < 1024) return b + " B";
        if (b < 1048576) return String.format(Locale.US, "%.1f KB", b / 1024f);
        if (b < 1073741824) return String.format(Locale.US, "%.1f MB", b / 1048576f);
        return String.format(Locale.US, "%.2f GB", b / 1073741824f);
    }

    static String formatSpeed(long bps) {
        return formatBytes(bps).replace(" ", "") + "/s";
    }

    private static Set<String> names(JSONArray list) {
        Set<String> result = new LinkedHashSet<>();
        if (list != null) for (int i = 0; i < list.length(); i++) {
            String s = list.optString(i);
            if (!s.isEmpty()) result.add(s);
        }
        return result;
    }

    /** Companion dependency packages activated by the currently selected primary apps (excluding primary apps). */
    Set<String> activeDeps() {
        Set<String> primary = apps();
        Set<String> deps = new LinkedHashSet<>();
        Set<String> saved = library();
        for (String pkg : primary) {
            for (String dep : depsOf(pkg)) {
                if (!saved.contains(dep)) deps.add(dep);
            }
        }
        return deps;
    }

    /** Full package set routed through VPN: primary apps in current preset + their configured dependencies. */
    Set<String> effectiveApps() {
        Set<String> all = new LinkedHashSet<>(apps());
        all.addAll(activeDeps());
        return all;
    }

    private void commit(JSONArray profiles, String current, JSONArray presets, String currentPreset, JSONObject appDeps) throws Exception {
        JSONObject next = new JSONObject()
                .put("profiles", profiles)
                .put("current", current)
                .put("presets", presets)
                .put("currentPreset", currentPreset)
                .put("appDeps", appDeps);
        vault.save("settings", next.toString().getBytes(UTF_8));
        state = next;
    }

    private void replaceProfile(JSONObject p, String current) throws Exception {
        JSONArray next = new JSONArray();
        JSONArray old = profiles();
        boolean found = false;
        for (int i = 0; i < old.length(); i++) {
            JSONObject item = old.getJSONObject(i);
            if (item.getString("id").equals(p.getString("id"))) {
                next.put(p);
                found = true;
            } else next.put(item);
        }
        if (!found) next.put(p);
        commit(next, current, presets(), currentPresetId(), appDepsMap());
    }

    private JSONArray copyPresetsWith(String targetId, String newName, Set<String> newApps) throws JSONException {
        JSONArray old = presets();
        JSONArray next = new JSONArray();
        for (int i = 0; i < old.length(); i++) {
            JSONObject item = new JSONObject(old.getJSONObject(i).toString());
            if (targetId.equals(item.getString("id"))) {
                if (newName != null) item.put("name", newName);
                if (newApps != null) {
                    Set<String> saved = names(item.optJSONArray("library"));
                    saved.addAll(names(item.optJSONArray("apps")));
                    saved.addAll(newApps);
                    item.put("library", new JSONArray(saved)).put("apps", new JSONArray(newApps));
                }
            }
            next.put(item);
        }
        return next;
    }

    private void applyLiveRoutesIfNeeded(boolean rebuildCore) throws Exception {
        Tunnel tunnel = service;
        if (tunnel == null) return;
        if (effectiveApps().isEmpty()) {
            hint("当前预设未选择应用，已断开连接");
            tunnel.disconnect();
            return;
        }
        if (node().isEmpty()) {
            hint("没有可用节点，已断开连接");
            tunnel.disconnect();
            return;
        }
        try {
            if (!rebuildCore && core != null && !core.routePorts.keySet().equals(targets()))
                hotReloadCoreIfAlive();
            tunnel.reload(rebuildCore);
        } catch (Exception e) {
            tunnel.disconnect();
            throw e;
        }
    }

    void setAppSelected(String pkg, boolean selected) {
        job("更新应用", "app:" + pkg, () -> {
            Set<String> set = apps();
            if (selected) set.add(pkg); else set.remove(pkg);
            JSONArray nextPresets = copyPresetsWith(currentPresetId(), null, set);
            commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            applyLiveRoutesIfNeeded(false);
        });
    }

    enum Scope { GLOBAL, PRESET, INHERIT }

    void setAppDeps(String pkg, Collection<String> deps, boolean alsoSelectApp, Scope scope) {
        job("保存依赖", "app:" + pkg, () -> {
            JSONObject nextDeps = new JSONObject(appDepsMap().toString());
            LinkedHashSet<String> clean = new LinkedHashSet<>(deps);
            clean.remove(pkg);
            clean.remove(getPackageName());
            clean.remove("");
            Set<String> set = apps();
            if (alsoSelectApp) set.add(pkg);
            JSONArray next = copyPresetsWith(currentPresetId(), null, set);
            for (int i = 0; i < next.length(); i++) {
                JSONObject preset = next.getJSONObject(i);
                if (!currentPresetId().equals(preset.getString("id"))) continue;
                JSONObject overrides = preset.optJSONObject("overrides");
                if (overrides == null) overrides = new JSONObject();
                if (scope == Scope.PRESET) overrides.put(pkg, new JSONArray(clean));
                else overrides.remove(pkg);
                preset.put("overrides", overrides);
            }
            if (scope == Scope.GLOBAL) nextDeps.put(pkg, new JSONArray(clean));
            commit(profiles(), current(), next, currentPresetId(), nextDeps);
            if (set.contains(pkg)) applyLiveRoutesIfNeeded(false);
        });
    }

    boolean presetEmpty(String id) {
        return names(preset(id).optJSONArray("apps")).isEmpty();
    }

    void switchPreset(String id, boolean allowDisconnect) {
        if (id.equals(currentPresetId())) return;
        job("切换预设", "preset", () -> {
            if (connected() && presetEmpty(id) && !allowDisconnect) throw new Core.Problem("请先断开连接");
            commit(profiles(), current(), presets(), id, appDepsMap());
            lastActiveHit = "";
            groupHits.clear();
            hotReloadCoreIfAlive();
            applyLiveRoutesIfNeeded(false);
        });
    }

    void createPreset(String name, boolean copyCurrent, boolean switchNow) {
        String trimmed = name.trim();
        if (trimmed.isEmpty()) { hint("请输入预设名称"); return; }
        job("新建预设", () -> {
            String id = UUID.randomUUID().toString();
            JSONArray nextPresets = new JSONArray(presets().toString());
            JSONArray initialApps = copyCurrent ? new JSONArray(apps()) : new JSONArray();
            JSONObject created = new JSONObject().put("id", id).put("name", trimmed).put("apps", initialApps);
            if (copyCurrent) {
                if (currentPreset().has("overrides"))
                    created.put("overrides", new JSONObject(currentPreset().getJSONObject("overrides").toString()));
                created.put("library", new JSONArray(library()));
                JSONObject routes = new JSONObject();
                for (String pkg : library()) if (!route(pkg).isEmpty()) routes.put(pkg, route(pkg));
                created.put("routes", routes);
                JSONObject modes = new JSONObject();
                for (String pkg : library()) if (ruleMode(pkg)) modes.put(pkg, true);
                created.put("ruleModes", modes);
                JSONArray srcGroups = groups();
                JSONArray copiedGroups = new JSONArray();
                for (int i = 0; i < srcGroups.length(); i++) {
                    JSONObject g = new JSONObject(srcGroups.getJSONObject(i).toString());
                    String oldWire = Core.groupWireName(g.getString("id"));
                    g.put("id", UUID.randomUUID().toString());
                    for (String pkg : library()) if (oldWire.equals(routes.optString(pkg)))
                        routes.put(pkg, Core.groupWireName(g.getString("id")));
                    copiedGroups.put(g);
                }
                created.put("groups", copiedGroups);
            }
            nextPresets.put(created);
            boolean activate = switchNow && (!connected() || initialApps.length() > 0);
            commit(profiles(), current(), nextPresets, activate ? id : currentPresetId(), appDepsMap());
            if (activate) {
                lastActiveHit = "";
                groupHits.clear();
                hotReloadCoreIfAlive();
                applyLiveRoutesIfNeeded(false);
            }
            hint((activate ? "已切换到" : "已创建") + "预设「" + trimmed + "」");
        });
    }

    void renamePreset(String id, String name) {
        String trimmed = name.trim();
        if (trimmed.isEmpty()) { hint("请输入预设名称"); return; }
        job("重命名预设", () -> {
            JSONArray nextPresets = copyPresetsWith(id, trimmed, null);
            commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            Tunnel tunnel = service;
            if (tunnel != null) main.post(tunnel::notifyState);
        });
    }

    void deletePreset(String id) {
        job("删除预设", () -> {
            JSONArray old = presets();
            if (old.length() <= 1) throw new Core.Problem("至少保留一个预设");
            JSONArray nextPresets = new JSONArray();
            for (int i = 0; i < old.length(); i++) {
                JSONObject item = old.getJSONObject(i);
                if (!id.equals(item.getString("id"))) nextPresets.put(item);
            }
            boolean switched = id.equals(currentPresetId());
            String nextCurrent = switched ? nextPresets.getJSONObject(0).getString("id") : currentPresetId();
            if (switched && connected() && presetEmpty(nextCurrent)) throw new Core.Problem("请先切换到有应用的预设或断开连接");
            commit(profiles(), current(), nextPresets, nextCurrent, appDepsMap());
            if (switched) { hotReloadCoreIfAlive(); applyLiveRoutesIfNeeded(false); }
        });
    }

    void add(String name, String url, Uri file) {
        job("导入订阅", "import", () -> {
            if (file == null) Core.validate(url);
            String id = UUID.randomUUID().toString();
            JSONObject p = new JSONObject().put("id", id).put("name", name).put("url", url);
            if (file == null) {
                replaceProfile(p, current().isEmpty() ? id : current());
                fetch(p);
            } else {
                accept(p, Core.read(getContentResolver().openInputStream(file)), null);
            }
        });
    }

    private long nextRefreshCheck;
    int refreshHours() {
        return getSharedPreferences("options", 0).getInt("hours", 0);
    }

    void setRefreshHours(int hours) {
        getSharedPreferences("options", 0).edit().putInt("hours", hours).apply();
        nextRefreshCheck = 0;
    }

    void refreshIfDue() {
        long now = SystemClock.elapsedRealtime();
        if (now < nextRefreshCheck || locked() || remaining != 0 || service != null) return;
        nextRefreshCheck = now + 60000;
        int hours = refreshHours();
        if (hours <= 0) return;
        JSONObject p = active();
        if (!p.has("cache") || p.optString("url").isEmpty() ||
                !RuntimePolicy.refreshDue(hours, p.optLong("updated"), System.currentTimeMillis())) return;
        nextRefreshCheck = now + 900000;
        refresh(current(), p.optString("name"), p.optString("url"));
    }

    void refresh(String id, String name, String url) {
        job("更新订阅", "refresh:" + id, () -> {
            Core.validate(url);
            JSONObject p = new JSONObject(profile(id).toString()).put("name", name).put("url", url);
            replaceProfile(p, current());
            fetch(p);
        });
    }

    private void fetch(JSONObject p) throws Exception {
        try {
            Core.DownloadResult res = Core.download(p.getString("url"));
            accept(p, res.data, res.usage);
        } catch (Exception e) {
            String msg = e instanceof Core.Problem ? e.getMessage() : "下载失败，请检查网络和地址";
            replaceProfile(new JSONObject(p.toString()).put("issue", msg), current());
            throw new Core.Problem(msg + (p.has("cache") ? "，已保留旧节点" : "，地址已保存"));
        }
    }

    private void accept(JSONObject p, byte[] raw, JSONObject usage) throws Exception {
        String id = p.getString("id");
        String cache = UUID.randomUUID().toString();
        String previous = p.optString("cache");
        boolean activate = current().isEmpty() || id.equals(current()) || node().isEmpty();
        String changes = "";
        try (Core candidate = new Core(this, raw)) {
            JSONArray list = candidate.nodes;
            String selected = list.getJSONObject(0).getString("name");
            for (int i = 0; i < list.length(); i++) {
                if (list.getJSONObject(i).getString("name").equals(p.optString("node"))) selected = p.getString("node");
            }
            candidate.select(selected);
            if (!previous.isEmpty()) {
                Set<String> removed = new HashSet<>();
                JSONArray old = p.optJSONArray("nodes");
                for (int i = 0; old != null && i < old.length(); i++) removed.add(old.getJSONObject(i).getString("name"));
                int added = 0;
                for (int i = 0; i < list.length(); i++) if (!removed.remove(list.getJSONObject(i).getString("name"))) added++;
                int affected = 0;
                String prefix = Core.prefixFor(id);
                for (String pkg : library()) {
                    String wire = route(pkg);
                    if (wire.startsWith(prefix) && removed.contains(wire.substring(prefix.length()))) affected++;
                }
                changes = " · 新增 " + added + "，移除 " + removed.size()
                        + (affected == 0 ? "" : "，" + affected + " 个应用线路失效");
            }
            JSONObject valid = new JSONObject(p.toString()).put("cache", cache)
                    .put("updated", System.currentTimeMillis()).put("nodes", list).put("node", selected);
            if (usage != null) valid.put("usage", usage);
            else valid.remove("usage");
            valid.remove("issue");
            vault.save(cache, raw);
            try { replaceProfile(valid, activate ? id : current()); }
            catch (Exception e) { vault.remove(cache); throw e; }
            if (activate) {
                resetCore();
                applyLiveRoutesIfNeeded(true);
            }
            if (!activate) hotReloadCoreIfAlive();
            vault.remove(previous);
        }
        if (!changes.isEmpty()) event("订阅更新" + changes);
        hint("已保存 " + p.getString("name") + changes);
    }

    void choose(String id) {
        job("切换订阅", "use:" + id, () -> {
            if (!profile(id).has("cache")) throw new Core.Problem("请先更新该订阅");
            commit(profiles(), id, presets(), currentPresetId(), appDepsMap());
            resetCore();
            applyLiveRoutesIfNeeded(true);
        });
    }

    void remove(String id) {
        job("删除订阅", "delete:" + id, () -> {
            JSONArray next = new JSONArray();
            JSONArray old = profiles();
            for (int i = 0; i < old.length(); i++) {
                JSONObject item = old.getJSONObject(i);
                if (!id.equals(item.getString("id"))) next.put(item);
            }
            String cache = profile(id).optString("cache");
            boolean selected = id.equals(current());
            String target = current();
            if (selected) {
                target = "";
                for (int i = 0; i < next.length(); i++) {
                    JSONObject item = next.getJSONObject(i);
                    target = item.getString("id");
                    if (item.has("cache")) break;
                }
            }
            commit(next, target, presets(), currentPresetId(), appDepsMap());
            if (selected) {
                resetCore();
                applyLiveRoutesIfNeeded(true);
            }
            if (!selected) hotReloadCoreIfAlive();
            vault.remove(cache);
        });
    }

    Set<String> favorites() { return names(active().optJSONArray("favorites")); }

    void favorite(String name) {
        job("更新收藏", () -> {
            Set<String> fav = favorites();
            if (!fav.remove(name)) fav.add(name);
            replaceProfile(new JSONObject(active().toString()).put("favorites", new JSONArray(fav)), current());
        });
    }

    void select(String name) {
        if (name.equals(node()) && selectedGroupId().isEmpty()) return;
        job("切换节点", "node:" + name, () -> {
            JSONObject old = active();
            JSONObject p = new JSONObject(old.toString()).put("node", name);
            String wire = Core.prefixFor(current()) + name;
            if (core != null && core.alive()) core.select(wire);
            JSONArray nextPresets = updatePresetSelectedGroup(currentPresetId(), "");
            try {
                JSONArray nextProfiles = replaceProfileArray(p);
                commit(nextProfiles, current(), nextPresets, currentPresetId(), appDepsMap());
            } catch (Exception e) {
                if (core != null && core.alive()) core.select(activeWireTarget());
                throw e;
            }
            lastActiveHit = "";
            if (connected() && core != null) {
                core.resetGlobal();
                event("已切换节点 · " + name);
                checkHealth();
                main.post(() -> { if (service != null) service.notifyState(); });
            }
        });
    }

    void selectGroup(String groupId) {
        if (groupId.equals(selectedGroupId())) return;
        job("切换策略组", "group:" + groupId, () -> {
            String wire = Core.groupWireName(groupId);
            if (core != null && core.alive()) core.select(wire);
            JSONArray nextPresets = updatePresetSelectedGroup(currentPresetId(), groupId);
            commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            lastActiveHit = "";
            if (connected() && core != null) {
                core.resetGlobal();
                JSONObject ag = activeGroup();
                event("已切换策略组 · " + (ag == null ? groupId : ag.optString("name")));
                pollGroupHits();
                main.post(() -> { if (service != null) service.notifyState(); });
            }
        });
    }

    void saveGroup(JSONObject group, boolean isNew) {
        job(isNew ? "新建策略组" : "更新策略组", isNew ? "newGroup" : "editGroup:" + group.optString("id"), () -> {
            JSONArray nextPresets = new JSONArray(presets().toString());
            String gId = group.getString("id");
            for (int i = 0; i < nextPresets.length(); i++) {
                JSONObject p = nextPresets.getJSONObject(i);
                if (!currentPresetId().equals(p.getString("id"))) continue;
                JSONArray gList = p.optJSONArray("groups");
                if (gList == null) gList = new JSONArray();
                JSONArray updated = new JSONArray();
                boolean replaced = false;
                for (int j = 0; j < gList.length(); j++) {
                    JSONObject item = gList.getJSONObject(j);
                    if (gId.equals(item.optString("id"))) {
                        updated.put(group);
                        replaced = true;
                    } else updated.put(item);
                }
                if (!replaced) updated.put(group);
                p.put("groups", updated);
            }
            commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            hotReloadCoreIfAlive();
            hint((isNew ? "已创建" : "已更新") + "策略组「" + group.optString("name") + "」");
        });
    }

    void importGroupFromPreset(JSONObject source) {
        job("添加策略组", "importGroup", () -> {
            JSONObject copy = new JSONObject(source.toString());
            copy.put("id", UUID.randomUUID().toString());
            Set<String> existingNames = new HashSet<>();
            JSONArray curGroups = groups();
            for (int i = 0; i < curGroups.length(); i++)
                existingNames.add(curGroups.optJSONObject(i).optString("name").toLowerCase(Locale.ROOT));
            String baseName = copy.optString("name", "策略组");
            String finalName = baseName;
            for (int idx = 2; existingNames.contains(finalName.toLowerCase(Locale.ROOT)); idx++)
                finalName = baseName + " (" + idx + ")";
            copy.put("name", finalName);

            JSONArray nextPresets = new JSONArray(presets().toString());
            for (int i = 0; i < nextPresets.length(); i++) {
                JSONObject p = nextPresets.getJSONObject(i);
                if (!currentPresetId().equals(p.getString("id"))) continue;
                JSONArray gList = p.optJSONArray("groups");
                if (gList == null) gList = new JSONArray();
                gList.put(copy);
                p.put("groups", gList);
            }
            commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            hotReloadCoreIfAlive();
            hint("已复制策略组「" + finalName + "」到当前预设");
        });
    }

    void deleteGroup(String groupId) {
        job("删除策略组", "removeGroup:" + groupId, () -> {
            JSONArray nextPresets = new JSONArray(presets().toString());
            for (int i = 0; i < nextPresets.length(); i++) {
                JSONObject p = nextPresets.getJSONObject(i);
                if (!currentPresetId().equals(p.getString("id"))) continue;
                JSONArray gList = p.optJSONArray("groups");
                JSONArray updated = new JSONArray();
                if (gList != null) {
                    for (int j = 0; j < gList.length(); j++) {
                        JSONObject item = gList.getJSONObject(j);
                        if (!groupId.equals(item.optString("id"))) updated.put(item);
                    }
                }
                p.put("groups", updated);
                if (groupId.equals(p.optString("selectedGroup"))) p.put("selectedGroup", "");
            }
            commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            groupHits.remove(groupId);
            hotReloadCoreIfAlive();
            hint("策略组已删除");
        });
    }

    private JSONArray replaceProfileArray(JSONObject p) throws JSONException {
        JSONArray next = new JSONArray();
        JSONArray old = profiles();
        boolean found = false;
        for (int i = 0; i < old.length(); i++) {
            JSONObject item = old.getJSONObject(i);
            if (item.getString("id").equals(p.getString("id"))) { next.put(p); found = true; }
            else next.put(item);
        }
        if (!found) next.put(p);
        return next;
    }

    private JSONArray updatePresetSelectedGroup(String presetId, String groupId) throws JSONException {
        JSONArray next = new JSONArray(presets().toString());
        for (int i = 0; i < next.length(); i++) {
            JSONObject item = next.getJSONObject(i);
            if (presetId.equals(item.getString("id"))) item.put("selectedGroup", groupId);
        }
        return next;
    }

    private Map<String, byte[]> loadAllCachedSubs() throws Exception {
        Map<String, byte[]> subs = new LinkedHashMap<>();
        JSONArray all = profiles();
        for (int i = 0; i < all.length(); i++) {
            JSONObject p = all.optJSONObject(i);
            if (p == null || !p.has("cache")) continue;
            try { subs.put(p.getString("id"), vault.load(p.getString("cache"))); }
            catch (Exception ignored) {}
        }
        return subs;
    }

    private Map<String, Set<String>> knownNodesBySub() {
        Map<String, Set<String>> map = new HashMap<>();
        JSONArray all = profiles();
        for (int i = 0; i < all.length(); i++) {
            JSONObject p = all.optJSONObject(i);
            if (p == null) continue;
            Set<String> set = new HashSet<>();
            JSONArray list = p.optJSONArray("nodes");
            if (list != null) for (int j = 0; j < list.length(); j++) {
                String n = list.optJSONObject(j).optString("name");
                if (!n.isEmpty()) set.add(n);
            }
            map.put(p.optString("id"), set);
        }
        return map;
    }

    private void hotReloadCoreIfAlive() throws Exception {
        if (core == null || !core.alive()) return;
        Map<String, byte[]> subs = loadAllCachedSubs();
        if (subs.isEmpty() || !subs.containsKey(current())) {
            resetCore();
            applyLiveRoutesIfNeeded(true);
            return;
        }
        core.reload(subs, knownNodesBySub(), current(), groups(), targets());
        try {
            core.select(activeWireTarget());
        } catch (Exception fallback) {
            if (!selectedGroupId().isEmpty()) {
                JSONArray nextPresets = updatePresetSelectedGroup(currentPresetId(), "");
                commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            }
            if (!node().isEmpty()) core.select(Core.prefixFor(current()) + node());
        }
        core.resetConnections();
        if (connected()) {
            pollGroupHits();
            main.post(() -> { if (service != null) service.notifyState(); });
        }
    }

    Core engine() throws Exception {
        if (node().isEmpty()) throw new Core.Problem("请先导入可用订阅");
        if (core == null || !core.alive() || !core.routePorts.keySet().equals(targets())) {
            release();
            Map<String, byte[]> subs = loadAllCachedSubs();
            if (!subs.containsKey(current())) throw new Core.Problem("请先导入可用订阅");
            core = new Core(this, subs, knownNodesBySub(), current(), groups(), targets());
            try { core.select(activeWireTarget()); }
            catch (Exception e) {
                if (!selectedGroupId().isEmpty()) {
                    try {
                        core.select(Core.prefixFor(current()) + node());
                        JSONArray nextPresets = updatePresetSelectedGroup(currentPresetId(), "");
                        commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
                        return core;
                    } catch (Exception ignored) {}
                }
                release();
                throw e;
            }
        }
        return core;
    }

    private void resetCore() {
        probe++;
        cancelTests();
        clearDelays();
        release();
    }

    void release() {
        if (core != null) core.close();
        core = null;
    }

    Integer latency(String name) { return pendingTests.contains(name) ? Integer.valueOf(0) : delays.get(name); }

    void testNode(String requested) { test(Collections.singletonList(requested)); }

    void stopTests() {
        serial.execute(() -> {
            cancelTests();
            if (service == null) release();
            changed(true);
        });
    }

    synchronized void cancelTests() {
        generation++;
        remaining = 0;
        pendingTests.clear();
    }

    synchronized void test(Collection<String> requested) {
        if (locked()) { hint("请等待当前操作完成"); return; }
        if (requested.isEmpty()) { hint("没有可测速的节点"); return; }
        // Reserve before starting the core so another tap can join during startup.
        List<String> queue = new ArrayList<>();
        for (String name : requested) if (pendingTests.add(name)) queue.add(name);
        if (queue.isEmpty()) return;
        int batch = generation;
        remaining = pendingTests.size();
        error = "";
        changed(true);
        serial.execute(() -> {
            if (batch != generation) return;
            try {
                Core engine = engine();
                String prefix = Core.prefixFor(current());
                String url = PROBES[probeIndex()];
                for (String name : queue) tests.execute(() -> {
                    if (batch != generation) return;
                    int delay = engine.delay(prefix + name, url);
                    finishTest(batch, engine, name, delay);
                });
            } catch (Exception e) {
                cancelTests();
                if (service == null) release();
                fail(e, "准备测速失败");
                changed(false);
            }
        });
    }

    private void finishTest(int batch, Core engine, String name, int delay) {
        boolean done;
        synchronized (this) {
            if (batch != generation || !pendingTests.remove(name)) return;
            if (core == engine) recordDelay(name, delay);
            remaining = pendingTests.size();
            done = remaining == 0;
        }
        if (connected() && core == engine && node().equals(name)) {
            probe++;
            checkedAt = SystemClock.elapsedRealtime();
            health = delay > 0 ? "检测通过" : "检测失败";
            event("手动测速 · " + (delay > 0 ? delay + " ms" : "检测失败"));
            Tunnel t = service;
            if (t != null) main.post(t::notifyState);
        }
        if (done && service == null) {
            serial.execute(() -> {
                if (remaining == 0 && service == null) release();
            });
        }
        changed(true);
    }

    void endSession() {
        probe++;
        health = "";
        lastActiveHit = "";
        groupHits.clear();
        cancelTests();
        release();
        connectedAt = 0;
        txBase = rxBase = 0;
        txBytes = 0;
        rxBytes = 0;
        upSpeed = 0;
        downSpeed = 0;
        Arrays.fill(downHistory, 0L);
        Arrays.fill(upHistory, 0L);
        historyCursor = 0;
        lastSampleAt = 0;
    }

    String appVersion() {
        return AppUpdate.currentVersion(this);
    }

    String updateSummary() {
        if (!updateStatus.isEmpty()) return updateStatus;
        AppUpdate.Release release = availableUpdate;
        if (release != null) return "当前版本 " + appVersion() + " · 发现新版 " + release.version;
        return "当前版本 " + appVersion();
    }

    void checkUpdateIfDue() {
        if (checkingUpdate || downloadingUpdate) return;
        long now = SystemClock.elapsedRealtime();
        if (lastUpdateCheckAt != 0 && now - lastUpdateCheckAt < UPDATE_CHECK_INTERVAL_MS) return;
        checkUpdate(false);
    }

    private AppUpdate.ProxyConfig activeUpdateProxy() {
        Core active = core;
        if (connected() && active != null && active.alive() && active.socks > 0) {
            return new AppUpdate.ProxyConfig(active.socks, "pathdial", active.secret);
        }
        return null;
    }

    void checkUpdate(boolean manual) {
        if (checkingUpdate || downloadingUpdate) return;
        checkingUpdate = true;
        if (manual) updateStatus = "正在检查更新…";
        changed(true);
        updateWorker.execute(() -> {
            try {
                lastUpdateCheckAt = SystemClock.elapsedRealtime();
                AppUpdate.Release latest = AppUpdate.latestRelease(activeUpdateProxy());
                String current = appVersion();
                int[] currentParts = AppUpdate.parseVersion(current);
                if (latest != null && currentParts != null && AppUpdate.compareVersions(latest.parts, currentParts) > 0) {
                    availableUpdate = latest;
                    updateStatus = "当前版本 " + current + " · 发现新版 " + latest.version;
                } else {
                    availableUpdate = null;
                    if (manual) {
                        updateStatus = latest == null
                                ? "暂无 Android 正式版"
                                : "已是最新版本 " + current;
                    }
                }
            } catch (Exception e) {
                if (manual) updateStatus = "检查失败，请检查网络后重试";
            } finally {
                checkingUpdate = false;
                changed(true);
            }
        });
    }

    void applyUpdate() {
        AppUpdate.Release target = availableUpdate;
        if (target == null || checkingUpdate || downloadingUpdate) return;
        downloadingUpdate = true;
        updatePercent = -1;
        updateReceived = 0;
        updateTotal = target.size;
        updateSpeed = 0;
        updateStatus = "正在连接…";
        changed(true);
        updateWorker.execute(() -> {
            try {
                File apk = AppUpdate.downloadVerified(this, target, new AppUpdate.Progress() {
                    @Override public void onStatus(String message) {
                        updateStatus = message;
                        updatePercent = -1;
                        updateSpeed = 0;
                        changed(true);
                    }
                    @Override public void onProgress(String message, long received, long total, long speedBps) {
                        updateStatus = message;
                        updateReceived = Math.max(0L, received);
                        updateTotal = Math.max(0L, total);
                        updateSpeed = Math.max(0L, speedBps);
                        updatePercent = (total > 0 && received >= 0)
                                ? (int) Math.min(100L, Math.max(0L, received * 100L / total))
                                : -1;
                        changed(true);
                    }
                }, activeUpdateProxy());
                updatePercent = -1;
                updateSpeed = 0;
                updateStatus = "正在准备安装 " + target.version + "…";
                changed(true);
                AppUpdate.install(this, apk);
                updatePercent = -1;
                updateSpeed = 0;
                updateStatus = "请在系统弹窗中确认更新";
                changed(true);
            } catch (Exception e) {
                downloadingUpdate = false;
                updatePercent = -1;
                updateSpeed = 0;
                String msg = e.getMessage();
                updateStatus = "更新未完成：" + (msg == null || msg.isEmpty() ? e.getClass().getSimpleName() : msg);
                changed(true);
            }
        });
    }

    void onInstallPrompted() {
        downloadingUpdate = false;
        updatePercent = -1;
        if (availableUpdate != null) updateStatus = "请在系统弹窗中确认更新";
        changed(true);
    }

    void onInstallResult(boolean ok, String message) {
        downloadingUpdate = false;
        updatePercent = -1;
        if (ok) availableUpdate = null;
        updateStatus = message;
        changed(true);
    }
}
