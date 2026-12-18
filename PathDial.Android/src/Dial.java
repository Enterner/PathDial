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
    private final ExecutorService tests = Executors.newFixedThreadPool(8);
    private final Map<String,Integer> delays = new ConcurrentHashMap<>();
    private final Map<String, Core.GroupHit> groupHits = new ConcurrentHashMap<>();
    private volatile String lastActiveHit = "";
    private volatile int generation;
    private volatile int probe;
    private final ExecutorService healthWorker = Executors.newSingleThreadExecutor();
    private final Deque<String> events = new ArrayDeque<>();
    volatile String health = "";
    volatile long checkedAt;
    private final Set<String> pendingTests = ConcurrentHashMap.newKeySet();
    Listener listener;
    private final Runnable reportTests = () -> {
        if (listener != null) listener.update(true);
    };
    private volatile JSONObject state = new JSONObject();
    private Vault vault;
    private Core core;
    volatile Tunnel service;
    volatile String busy = "读取本机配置";
    volatile String error = "";
    volatile int remaining;
    volatile long connectedAt;
    volatile long txBytes, rxBytes, upSpeed, downSpeed;
    private long lastSampleAt;
    volatile boolean ready;

    @Override public void onCreate() {
        super.onCreate();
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
        main.post(() -> { if (listener != null) listener.update(partial); });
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
    void checkHealth() {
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
            int ms = active.delay(wire);
            serial.execute(() -> {
                if (probe != id || !connected() || core != active || !node().equals(currentNode) || !selectedGroupId().isEmpty()) return;
                health = ms > 0 ? "检测通过" : "检测失败";
                checkedAt = SystemClock.elapsedRealtime();
                if (!pendingTests.contains(currentNode)) delays.put(currentNode, ms > 0 ? ms : -1);
                event(ms > 0 ? "节点检测通过 · " + ms + " ms" : "节点检测失败");
                changed(true);
                Tunnel t = service;
                if (t != null) main.post(t::notifyState);
            });
        });
    }

    void pollGroupHits() {
        Core active = core;
        JSONArray gList = groups();
        if (!connected() || active == null || gList.length() == 0) return;
        healthWorker.execute(() -> {
            Map<String, Core.GroupHit> fresh = active.queryGroupHits(gList);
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
    void job(String label, Job action) {
        if (locked()) { hint("请等待当前操作完成"); return; }
        busy = label;
        error = "";
        changed(false);
        serial.execute(() -> {
            try { action.run(); }
            catch (Exception e) { fail(e, label + "失败，请检查网络或配置"); }
            finally { busy = ""; changed(false); }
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
                return ag.optString("name") + " → " + hit.nodeName;
            return ag.optString("name");
        }
        return node();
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

    Set<String> targets() {
        Set<String> result = new LinkedHashSet<>();
        for (String pkg : apps()) if (!route(pkg).isEmpty()) result.add(route(pkg));
        return result;
    }

    String effectiveRoute(String pkg) {
        if (apps().contains(pkg)) return route(pkg);
        Set<String> choices = new HashSet<>();
        for (String owner : owners(pkg)) choices.add(route(owner));
        return choices.size() == 1 ? choices.iterator().next() : "";
    }

    void saveApp(String pkg, boolean keep, String wire) {
        job("保存应用", () -> {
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

    void updateTraffic(long tx, long rx) {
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
        job("更新应用", () -> {
            Set<String> set = apps();
            if (selected) set.add(pkg); else set.remove(pkg);
            JSONArray nextPresets = copyPresetsWith(currentPresetId(), null, set);
            commit(profiles(), current(), nextPresets, currentPresetId(), appDepsMap());
            applyLiveRoutesIfNeeded(false);
        });
    }

    enum Scope { GLOBAL, PRESET, INHERIT }

    void setAppDeps(String pkg, Collection<String> deps, boolean alsoSelectApp, Scope scope) {
        job("保存依赖", () -> {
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
        job("切换预设", () -> {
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
        job("导入订阅", () -> {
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

    void refresh(String id, String name, String url) {
        job("更新订阅", () -> {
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
        try (Core candidate = new Core(this, raw)) {
            JSONArray list = candidate.nodes;
            String selected = list.getJSONObject(0).getString("name");
            for (int i = 0; i < list.length(); i++) {
                if (list.getJSONObject(i).getString("name").equals(p.optString("node"))) selected = p.getString("node");
            }
            candidate.select(selected);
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
        hint("已保存 " + p.getString("name"));
    }

    void choose(String id) {
        job("切换订阅", () -> {
            if (!profile(id).has("cache")) throw new Core.Problem("请先更新该订阅");
            commit(profiles(), id, presets(), currentPresetId(), appDepsMap());
            resetCore();
            applyLiveRoutesIfNeeded(true);
        });
    }

    void remove(String id) {
        job("删除订阅", () -> {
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
        job("切换节点", () -> {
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
        job("切换策略组", () -> {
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
        job(isNew ? "新建策略组" : "更新策略组", () -> {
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
        job("添加策略组", () -> {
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
        job("删除策略组", () -> {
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
        delays.clear();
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

    private void cancelTests() {
        generation++;
        remaining = 0;
        pendingTests.clear();
    }

    void test(Collection<String> requested) {
        if (remaining != 0) { hint("正在测速"); return; }
        if (requested.isEmpty()) { hint("没有可测速的节点"); return; }
        Set<String> queue = new LinkedHashSet<>(requested);
        job("准备测速", () -> {
            Core engine = engine();
            int batch = ++generation;
            pendingTests.addAll(queue);
            remaining = queue.size();
            changed(true);
            for (String name : queue) tests.execute(() -> {
                if (batch != generation) return;
                int delay = engine.delay(Core.prefixFor(current()) + name);
                serial.execute(() -> {
                    if (batch != generation) return;
                    pendingTests.remove(name);
                    delays.put(name, delay <= 0 ? -1 : delay);
                    if (connected() && core == engine && node().equals(name)) {
                        probe++;
                        checkedAt = SystemClock.elapsedRealtime();
                        health = delay > 0 ? "检测通过" : "检测失败";
                        event("手动测速 · " + (delay > 0 ? delay + " ms" : "检测失败"));
                        Tunnel t = service;
                        if (t != null) main.post(t::notifyState);
                    }
                    if (--remaining == 0 && service == null) release();
                    changed(true);
                });
            });
        });
    }

    void endSession() {
        probe++;
        health = "";
        lastActiveHit = "";
        groupHits.clear();
        cancelTests();
        release();
        connectedAt = 0;
        txBytes = 0;
        rxBytes = 0;
        upSpeed = 0;
        downSpeed = 0;
        lastSampleAt = 0;
    }
}
