package io.pathdial.android;

import android.content.Context;
import android.net.Uri;
import android.os.SystemClock;
import org.json.*;
import java.io.*;
import java.net.*;
import java.nio.file.Files;
import java.util.*;
import static java.nio.charset.StandardCharsets.UTF_8;

/** One private, short-lived Mihomo process. Only the provider comes from the user. */
final class Core implements AutoCloseable {
    static final int LIMIT = 8 * 1024 * 1024;
    static final String GROUP = "PathDial";
    static final String RULE_PREFIX = "rule:";
    interface RuleSource { InputStream open(String file) throws IOException; }
    private RuleSource ruleSource;
    final File dir;
    final int socks, controller;
    final String secret = UUID.randomUUID().toString();
    private Process process;
    final Map<String,Integer> routePorts = new LinkedHashMap<>();
    private final Set<String> rulePins = new HashSet<>();
    private final Map<String,String> pinned = new LinkedHashMap<>();
    JSONArray nodes;
    private final Map<String, String> prefixToSubId = new LinkedHashMap<>();
    private final Map<String, String> subIdToProvider = new LinkedHashMap<>();
    private final Map<String, String> helperToWire = new LinkedHashMap<>();
    private String activeProviderKey = "source";

    static final class GroupHit {
        final String subId;
        final String nodeName;
        final int delayMs;
        GroupHit(String subId, String nodeName, int delayMs) {
            this.subId = subId; this.nodeName = nodeName; this.delayMs = delayMs;
        }
    }

    static String prefixFor(String subId) {
        return "s_" + subId.replace("-", "") + "__";
    }

    static String groupWireName(String groupId) {
        return "grp_" + groupId.replace("-", "");
    }

    static class Problem extends IOException {
        Problem(String message) { super(message); }
    }

    private static final class HttpStatusException extends IOException {
        final int code;
        HttpStatusException(int code) { super("HTTP " + code); this.code = code; }
    }

    static byte[] read(InputStream input) throws IOException {
        if (input == null) throw new Problem("无法打开文件");
        try (InputStream in = input; ByteArrayOutputStream out = new ByteArrayOutputStream()) {
            byte[] buf = new byte[16384];
            int n;
            while ((n = in.read(buf)) != -1) {
                if (out.size() + n > LIMIT) throw new Problem("订阅文件超过 8 MB");
                out.write(buf, 0, n);
            }
            return out.toByteArray();
        }
    }

    static URL validate(String address) throws Problem {
        try {
            URL url = new URL(address);
            if (("https".equals(url.getProtocol()) || "http".equals(url.getProtocol()))
                    && !url.getHost().isEmpty()) return url;
        } catch (MalformedURLException ignored) {}
        throw new Problem("请输入完整的 HTTPS 或 HTTP 订阅地址");
    }

    static final class DownloadResult {
        final byte[] data;
        final JSONObject usage;
        DownloadResult(byte[] data, JSONObject usage) { this.data = data; this.usage = usage; }
    }

    static JSONObject parseUserinfo(String header) {
        if (header == null || header.trim().isEmpty()) return null;
        long upload = -1, download = -1, total = -1, expire = -1;
        for (String part : header.split(";")) {
            int eq = part.indexOf('=');
            if (eq <= 0) continue;
            String key = part.substring(0, eq).trim().toLowerCase(java.util.Locale.ROOT);
            String val = part.substring(eq + 1).trim();
            if (val.isEmpty()) continue;
            long num;
            try { num = (long) Double.parseDouble(val); }
            catch (NumberFormatException ignored) { continue; }
            if (num < 0) continue;
            switch (key) {
                case "upload": upload = num; break;
                case "download": download = num; break;
                case "total": total = num; break;
                case "expire": expire = num; break;
            }
        }
        if (upload < 0 && download < 0 && total < 0 && expire < 0) return null;
        try {
            return new JSONObject()
                    .put("upload", Math.max(0L, upload))
                    .put("download", Math.max(0L, download))
                    .put("total", Math.max(0L, total))
                    .put("expire", Math.max(0L, expire));
        } catch (JSONException e) { return null; }
    }

    static DownloadResult download(String url) throws IOException {
        HttpURLConnection http = (HttpURLConnection) validate(url).openConnection(Proxy.NO_PROXY);
        try {
            http.setRequestProperty("User-Agent", "ClashMeta/1.19.34 mihomo/1.19.34");
            http.setConnectTimeout(8000);
            http.setReadTimeout(15000);
            int code = http.getResponseCode();
            if (code != 200) throw new Problem("订阅服务器返回 HTTP " + code);
            JSONObject usage = parseUserinfo(http.getHeaderField("Subscription-Userinfo"));
            return new DownloadResult(read(http.getInputStream()), usage);
        } finally { http.disconnect(); }
    }

    Core(Context app, byte[] raw) throws Exception {
        InetAddress local = InetAddress.getByName("127.0.0.1");
        try (ServerSocket a = new ServerSocket(0, 1, local);
             ServerSocket b = new ServerSocket(0, 1, local)) {
            socks = a.getLocalPort();
            controller = b.getLocalPort();
        }
        dir = Files.createTempDirectory(app.getCacheDir().toPath(), "dial-").toFile();
        try {
            JSONObject provider = new JSONObject().put("type", "file").put("path", "nodes.yaml");
            JSONObject group = new JSONObject().put("name", GROUP).put("type", "select")
                    .put("use", new JSONArray().put("source"));
            JSONObject config = baseConfig(new JSONObject().put("source", provider), new JSONArray().put(group));
            File conf = new File(dir, "config.yaml");
            File sub = new File(dir, "nodes.yaml");
            Files.write(conf.toPath(), config.toString().replace("\\/", "/").getBytes(UTF_8));
            Files.write(sub.toPath(), raw);
            startProcess(app, conf);
            waitForProvider("source", "", raw);
        } catch (Exception e) {
            close();
            throw e;
        }
    }

    Core(Context app, Map<String, byte[]> subs, Map<String, Set<String>> knownNodes,
         String activeSubId, JSONArray strategyGroups, Set<String> routes) throws Exception {
        this(app, subs, knownNodes, activeSubId, strategyGroups, routes, file -> app.getAssets().open(file));
    }

    Core(Context app, Map<String, byte[]> subs, Map<String, Set<String>> knownNodes,
         String activeSubId, JSONArray strategyGroups, Set<String> routes, RuleSource source) throws Exception {
        InetAddress local = InetAddress.getByName("127.0.0.1");
        try (ServerSocket a = new ServerSocket(0, 1, local);
             ServerSocket b = new ServerSocket(0, 1, local)) {
            socks = a.getLocalPort();
            controller = b.getLocalPort();
        }
        dir = Files.createTempDirectory(app.getCacheDir().toPath(), "dial-").toFile();
        try {
            ruleSource = source;
            String activeProvider = writeMultiConfig(subs, knownNodes, activeSubId, strategyGroups, routes);
            File conf = new File(dir, "config.yaml");
            startProcess(app, conf);
            byte[] activeRaw = subs.get(activeSubId);
            waitForProvider(activeProvider, prefixFor(activeSubId), activeRaw == null ? new byte[0] : activeRaw);
            selectPinned();
        } catch (Exception e) {
            close();
            throw e;
        }
    }

    void reload(Map<String, byte[]> subs, Map<String, Set<String>> knownNodes,
                String activeSubId, JSONArray strategyGroups, Set<String> routes) throws Exception {
        String activeProvider = writeMultiConfig(subs, knownNodes, activeSubId, strategyGroups, routes);
        nodes = null;
        File conf = new File(dir, "config.yaml");
        request("/configs?force=true", new JSONObject().put("path", conf.getPath()), 5000);
        byte[] activeRaw = subs.get(activeSubId);
        waitForProvider(activeProvider, prefixFor(activeSubId), activeRaw == null ? new byte[0] : activeRaw);
        selectPinned();
    }

    private JSONObject baseConfig(JSONObject providers, JSONArray proxyGroups) throws JSONException {
        JSONObject dns = new JSONObject()
                .put("enable", true)
                .put("ipv6", true)
                .put("default-nameserver", new JSONArray().put("223.5.5.5").put("119.29.29.29"))
                .put("nameserver", new JSONArray().put("223.5.5.5").put("119.29.29.29")
                        .put("https://dns.alidns.com/dns-query"));
        JSONArray rules = new JSONArray()
                // Reject QUIC (UDP 443) so Cronet/Gemini falls back immediately to stable HTTP/2 TCP.
                .put("AND,((NETWORK,UDP),(DST-PORT,443)),REJECT")
                .put("MATCH," + GROUP);
        return new JSONObject()
                .put("socks-port", socks).put("allow-lan", false).put("bind-address", "127.0.0.1")
                .put("authentication", new JSONArray().put("pathdial:" + secret))
                .put("external-controller", "127.0.0.1:" + controller).put("secret", secret)
                .put("mode", "rule").put("log-level", "warning").put("unified-delay", true)
                .put("tcp-concurrent", true)
                .put("ipv6", true).put("find-process-mode", "off")
                .put("dns", dns)
                .put("proxy-providers", providers)
                .put("proxy-groups", proxyGroups)
                .put("rules", rules);
    }

    private static String escapeRegex(String literal) {
        StringBuilder sb = new StringBuilder(literal.length() + 16);
        for (int i = 0; i < literal.length(); i++) {
            char c = literal.charAt(i);
            if ("\\.^$|?*+()[]{}".indexOf(c) >= 0) sb.append('\\');
            sb.append(c);
        }
        return sb.toString();
    }

    private String loadRules(JSONObject config) throws Exception {
        JSONObject providers = new JSONObject();
        for (String name : new String[]{"cn-domain", "cn-ip"}) {
            File file = new File(dir, name + ".mrs");
            if (!file.exists()) {
                try (InputStream input = ruleSource.open(file.getName())) {
                    Files.copy(input, file.toPath());
                }
            }
            providers.put(name, new JSONObject().put("type", "file").put("format", "mrs")
                    .put("behavior", name.equals("cn-ip") ? "ipcidr" : "domain").put("path", "./" + file.getName()));
        }
        config.put("rule-providers", providers);
        return new String(read(ruleSource.open("direct.rule")), UTF_8).trim();
    }

    private String writeMultiConfig(Map<String, byte[]> subs, Map<String, Set<String>> knownNodes,
                                    String activeSubId, JSONArray strategyGroups, Set<String> routes) throws Exception {
        prefixToSubId.clear();
        subIdToProvider.clear();
        helperToWire.clear();
        JSONObject providers = new JSONObject();
        JSONArray useProviders = new JSONArray();
        activeProviderKey = "sub_0";
        int idx = 0;
        for (Map.Entry<String, byte[]> entry : subs.entrySet()) {
            String subId = entry.getKey();
            String key = "sub_" + idx;
            String fileName = key + ".yaml";
            String prefix = prefixFor(subId);
            prefixToSubId.put(prefix, subId);
            subIdToProvider.put(subId, key);
            if (subId.equals(activeSubId)) activeProviderKey = key;
            Files.write(new File(dir, fileName).toPath(), entry.getValue());
            JSONObject overrideObj = new JSONObject().put("additional-prefix", prefix);
            JSONObject provider = new JSONObject()
                    .put("type", "file")
                    .put("path", fileName)
                    .put("override", overrideObj);
            providers.put(key, provider);
            useProviders.put(key);
            idx++;
        }

        JSONArray helperGroups = new JSONArray();
        Map<String, String> wireToHelper = new LinkedHashMap<>();
        JSONArray builtGroups = new JSONArray();
        JSONArray mainProxies = new JSONArray();
        if (strategyGroups != null) {
            for (int i = 0; i < strategyGroups.length(); i++) {
                JSONObject g = strategyGroups.optJSONObject(i);
                if (g == null) continue;
                String gId = g.optString("id");
                String mode = "url-test".equals(g.optString("mode")) ? "url-test" : "fallback";
                JSONArray members = g.optJSONArray("members");
                if (gId.isEmpty() || members == null || members.length() == 0) continue;
                JSONArray memberRefs = new JSONArray();
                Set<String> seen = new HashSet<>();
                for (int j = 0; j < members.length(); j++) {
                    JSONObject m = members.optJSONObject(j);
                    if (m == null) continue;
                    String mSub = m.optString("subId");
                    String mName = m.optString("name");
                    String provKey = subIdToProvider.get(mSub);
                    if (provKey == null || mName.isEmpty()) continue;
                    Set<String> validNames = knownNodes == null ? null : knownNodes.get(mSub);
                    if (validNames != null && !validNames.contains(mName)) continue;
                    String wire = prefixFor(mSub) + mName;
                    if (!seen.add(wire)) continue;
                    String helperName = wireToHelper.get(wire);
                    if (helperName == null) {
                        helperName = "m_" + wireToHelper.size();
                        wireToHelper.put(wire, helperName);
                        helperToWire.put(helperName, wire);
                        JSONObject helper = new JSONObject()
                                .put("name", helperName)
                                .put("type", "select")
                                .put("hidden", true)
                                .put("use", new JSONArray().put(provKey))
                                .put("filter", "^" + escapeRegex(wire) + "$");
                        helperGroups.put(helper);
                    }
                    memberRefs.put(helperName);
                }
                if (memberRefs.length() == 0) continue;
                String wireGroup = groupWireName(gId);
                JSONObject sg = new JSONObject()
                        .put("name", wireGroup)
                        .put("type", mode)
                        .put("proxies", memberRefs)
                        .put("url", "https://www.gstatic.com/generate_204")
                        .put("interval", Math.max(15, Math.min(600, g.optInt("interval", 60))))
                        .put("lazy", false)
                        .put("timeout", 5000);
                if ("url-test".equals(mode)) sg.put("tolerance", Math.max(0, Math.min(2000, g.optInt("tolerance", 150))));
                else sg.put("max-failed-times", 3);
                builtGroups.put(sg);
                mainProxies.put(wireGroup);
            }
        }

        JSONObject mainGroup = new JSONObject().put("name", GROUP).put("type", "select").put("use", useProviders);
        if (mainProxies.length() > 0) mainGroup.put("proxies", mainProxies);
        JSONArray allGroups = new JSONArray().put(mainGroup);
        for (int i = 0; i < helperGroups.length(); i++) allGroups.put(helperGroups.getJSONObject(i));
        for (int i = 0; i < builtGroups.length(); i++) allGroups.put(builtGroups.getJSONObject(i));

        JSONObject config = baseConfig(providers, allGroups);
        JSONArray listeners = new JSONArray();
        JSONArray rules = config.getJSONArray("rules");
        rules.remove(rules.length() - 1);
        routePorts.keySet().retainAll(routes);
        pinned.clear();
        rulePins.clear();
        String direct = null;
        for (String keyName : routes) {
            boolean ruleMode = keyName.startsWith(RULE_PREFIX);
            String wire = ruleMode ? keyName.substring(RULE_PREFIX.length()) : keyName;
            Integer port = routePorts.get(keyName);
            if (port == null) {
                do {
                    try (ServerSocket s = new ServerSocket(0, 1, InetAddress.getByName("127.0.0.1"))) {
                        port = s.getLocalPort();
                    }
                } while (port == controller || port == socks || routePorts.containsValue(port));
                routePorts.put(keyName, port);
            }
            String id = "app_" + port;
            listeners.put(new JSONObject().put("type", "socks").put("name", id)
                    .put("listen", "127.0.0.1").put("port", port).put("udp", true)
                    .put("users", new JSONArray().put(new JSONObject().put("username", "pathdial").put("password", secret))));
            String target = "REJECT";
            if (wire.isEmpty()) target = GROUP;
            else if (wire.startsWith("grp_")) {
                for (int i = 0; i < mainProxies.length(); i++)
                    if (wire.equals(mainProxies.getString(i))) target = wire;
            } else {
                String key = providerForWire(wire);
                if (providers.has(key) && prefixToSubId.keySet().stream().anyMatch(wire::startsWith)) {
                    allGroups.put(new JSONObject().put("name", id).put("type", "select")
                            .put("proxies", new JSONArray().put("REJECT"))
                            .put("use", new JSONArray().put(key)).put("filter", "^" + escapeRegex(wire) + "$"));
                    pinned.put(id, wire);
                    target = id;
                }
            }
            if (ruleMode && !target.equals("REJECT")) {
                if (direct == null) direct = loadRules(config);
                String bypass = "DIRECT";
                // A removed pinned node must block local destinations as well.
                if (pinned.containsKey(id)) {
                    rulePins.add(id);
                    bypass = id + "_direct";
                    allGroups.put(new JSONObject().put("name", bypass).put("type", "select")
                            .put("proxies", new JSONArray().put("REJECT").put("DIRECT")));
                }
                rules.put("AND,((IN-PORT," + port + "),(" + direct + "))," + bypass);
            }
            rules.put("IN-PORT," + port + "," + target);
        }
        rules.put("MATCH," + GROUP);
        config.put("listeners", listeners);
        File conf = new File(dir, "config.yaml");
        Files.write(conf.toPath(), config.toString().replace("\\/", "/").getBytes(UTF_8));
        return activeProviderKey;
    }

    private void selectPinned() throws Exception {
        for (Map.Entry<String,String> pin : pinned.entrySet()) {
            String path = "/proxies/" + pin.getKey();
            JSONArray choices = request(path, null, 2500).getJSONArray("all");
            String target = "REJECT";
            for (int i = 0; i < choices.length(); i++)
                if (pin.getValue().equals(choices.getString(i))) target = pin.getValue();
            request(path, new JSONObject().put("name", target), 2500);
            if (!target.equals(request(path, null, 2500).optString("now")))
                throw new Problem("独立线路切换失败");
            if (rulePins.contains(pin.getKey()))
                request(path + "_direct", new JSONObject().put("name", target.equals("REJECT") ? "REJECT" : "DIRECT"), 2500);
        }
    }

    private void startProcess(Context app, File conf) throws IOException {
        String bin = app.getApplicationInfo().nativeLibraryDir + "/libmihomo.so";
        File coreLog = new File(dir, "core.log");
        process = new ProcessBuilder(bin, "-d", dir.getPath(), "-f", conf.getPath())
                .directory(dir).redirectErrorStream(true).redirectOutput(coreLog).start();
    }

    private void waitForProvider(String providerKey, String stripPrefix, byte[] raw) throws Exception {
        File coreLog = new File(dir, "core.log");
        long until = SystemClock.elapsedRealtime() + 10000;
        String lastErr = "";
        nodes = null;
        while (alive() && SystemClock.elapsedRealtime() < until) {
            try {
                JSONArray list = request("/providers/proxies/" + providerKey, null, 1200)
                        .optJSONArray("proxies");
                if (list != null && list.length() > 0) {
                    nodes = new JSONArray();
                    for (int i = 0; i < list.length(); i++) {
                        JSONObject node = list.getJSONObject(i);
                        String name = node.getString("name");
                        if (!stripPrefix.isEmpty() && name.startsWith(stripPrefix))
                            name = name.substring(stripPrefix.length());
                        if (!name.trim().isEmpty()) nodes.put(new JSONObject().put("name", name)
                                .put("type", node.optString("type")));
                    }
                    break;
                }
            } catch (IOException pending) { lastErr = pending.getMessage(); }
            Thread.sleep(100);
        }
        if (nodes == null || nodes.length() == 0) {
            boolean hasProxies = new String(raw, 0, Math.min(raw.length, 4096), UTF_8).contains("proxies");
            String logSnippet = "";
            try {
                byte[] lb = Files.readAllBytes(coreLog.toPath());
                logSnippet = new String(lb, 0, Math.min(lb.length, 512), UTF_8).replace('\n', ' ');
            } catch (Exception ignored) {}
            android.util.Log.w("PathDial", "Core load failed: rawBytes=" + raw.length
                    + " hasProxies=" + hasProxies + " alive=" + alive()
                    + " lastErr=" + lastErr + " coreLog=" + logSnippet);
            throw new Problem("未加载到节点，请检查订阅格式或内核兼容性");
        }
    }

    Map<String, GroupHit> queryGroupHits(JSONArray groups) {
        Map<String, GroupHit> out = new HashMap<>();
        if (groups == null || groups.length() == 0 || !alive()) return out;
        try {
            JSONObject proxies = request("/proxies", null, 2000).optJSONObject("proxies");
            if (proxies == null) return out;
            for (int i = 0; i < groups.length(); i++) {
                JSONObject g = groups.optJSONObject(i);
                if (g == null) continue;
                String gId = g.optString("id");
                JSONObject entry = proxies.optJSONObject(groupWireName(gId));
                if (entry == null) continue;
                String now = entry.optString("now");
                int delayMs = 0;
                if (!now.isEmpty()) {
                    JSONObject target = proxies.optJSONObject(now);
                    delayMs = lastDelay(target);
                    if (helperToWire.containsKey(now)) {
                        String inner = target == null ? "" : target.optString("now");
                        now = inner.isEmpty() ? helperToWire.get(now) : inner;
                        if (delayMs <= 0 && !now.isEmpty()) delayMs = lastDelay(proxies.optJSONObject(now));
                    }
                }
                String hitSubId = "", hitName = now;
                if (!now.isEmpty()) {
                    for (Map.Entry<String, String> p : prefixToSubId.entrySet()) {
                        if (now.startsWith(p.getKey())) {
                            hitSubId = p.getValue();
                            hitName = now.substring(p.getKey().length());
                            break;
                        }
                    }
                }
                if (delayMs <= 0) delayMs = lastDelay(entry);
                out.put(gId, new GroupHit(hitSubId, hitName, delayMs));
            }
        } catch (Exception ignored) {}
        return out;
    }

    private static int lastDelay(JSONObject entry) {
        if (entry == null) return 0;
        JSONArray history = entry.optJSONArray("history");
        if (history == null) return 0;
        int last = 0;
        for (int i = 0; i < history.length(); i++) {
            JSONObject h = history.optJSONObject(i);
            int d = h == null ? 0 : h.optInt("delay", 0);
            if (d > 0) last = d;
        }
        return last;
    }

    private JSONObject request(String path, JSONObject data, int timeout) throws Exception {
        return request(path, data, timeout, false);
    }

    private JSONObject request(String path, JSONObject data, int timeout, boolean delete) throws Exception {
        HttpURLConnection http = (HttpURLConnection) new URL("http://127.0.0.1:" + controller + path)
                .openConnection(Proxy.NO_PROXY);
        try {
            http.setRequestProperty("Authorization", "Bearer " + secret);
            http.setInstanceFollowRedirects(false);
            http.setConnectTimeout(600);
            http.setReadTimeout(timeout);
            if (data != null) {
                http.setRequestMethod("PUT");
                http.setDoOutput(true);
                http.setRequestProperty("Content-Type", "application/json");
                try (OutputStream out = http.getOutputStream()) { out.write(data.toString().getBytes(UTF_8)); }
            } else if (delete) http.setRequestMethod("DELETE");
            int code = http.getResponseCode();
            if (code == 204) return new JSONObject();
            if (code != 200) throw new HttpStatusException(code);
            return new JSONObject(new String(read(http.getInputStream()), UTF_8));
        } finally { http.disconnect(); }
    }

    void select(String name) throws Exception {
        request("/proxies/" + GROUP, new JSONObject().put("name", name), 2500);
        if (!name.equals(request("/proxies/" + GROUP, null, 2500).optString("now")))
            throw new Problem("节点切换失败");
    }

    String connectionReport(Map<String,String> labels) throws Exception {
        JSONArray open = request("/connections", null, 2000).optJSONArray("connections");
        if (open == null || open.length() == 0) return "暂无活跃连接";
        StringBuilder report = new StringBuilder("共 " + open.length() + " 条活跃连接，最多显示 100 条。共享线路无法区分应用。\n");
        for (int i = 0; i < Math.min(open.length(), 100); i++) {
            JSONObject item = open.optJSONObject(i);
            if (item == null) continue;
            JSONObject meta = item.optJSONObject("metadata");
            if (meta == null) continue;
            String host = meta.optString("host");
            if (host.isEmpty()) host = meta.optString("destinationIP");
            JSONArray chains = item.optJSONArray("chains");
            String node = "未知节点";
            for (int j = 0; chains != null && j < chains.length(); j++) {
                String key = chains.optString(j);
                if ("DIRECT".equals(key)) node = "直连";
                if (key.startsWith("s_") && labels.containsKey(key)) { node = labels.get(key); break; }
            }
            report.append("\n").append(meta.optString("network").toUpperCase(Locale.ROOT))
                    .append("  ").append(host).append(":").append(meta.optString("destinationPort"))
                    .append("\n").append(node).append("\n↑ ").append(Dial.formatBytes(item.optLong("upload")))
                    .append("   ↓ ").append(Dial.formatBytes(item.optLong("download"))).append("\n");
        }
        return report.toString();
    }

    void resetConnections() {
        try { request("/connections", null, 1500, true); } catch (Exception ignored) {}
    }

    void resetGlobal() {
        if (routePorts.isEmpty()) { resetConnections(); return; }
        try {
            JSONArray open = request("/connections", null, 1500).optJSONArray("connections");
            for (int i=0; open != null && i<open.length(); i++) {
                JSONObject item = open.getJSONObject(i);
                JSONArray chains = item.optJSONArray("chains");
                for (int j=0; chains != null && j<chains.length(); j++) {
                    if (!GROUP.equals(chains.optString(j))) continue;
                    try { request("/connections/" + item.getString("id"), null, 1500, true); }
                    catch (IOException expired) { /* Connection already gone. */ }
                    break;
                }
            }
        } catch (Exception ignored) {}
    }

    private String providerForWire(String wireName) {
        for (Map.Entry<String, String> p : prefixToSubId.entrySet()) {
            if (wireName.startsWith(p.getKey())) {
                String key = subIdToProvider.get(p.getValue());
                if (key != null) return key;
            }
        }
        return activeProviderKey;
    }

    int delay(String name) { return delay(name, "https://www.gstatic.com/generate_204"); }

    int delay(String name, String probeUrl) {
        try {
            String encoded = URLEncoder.encode(name, "UTF-8").replace("+", "%20");
            String query = "?timeout=3000&url=" + URLEncoder.encode(probeUrl, "UTF-8");
            try {
                return request("/proxies/" + encoded + "/delay" + query, null, 4000).getInt("delay");
            } catch (HttpStatusException status) {
                if (status.code != 404) return -1;
                String prov = providerForWire(name);
                return request("/providers/proxies/" + prov + "/" + encoded + "/healthcheck" + query, null, 4000).getInt("delay");
            }
        } catch (Exception e) {
            return -1;
        }
    }

    boolean alive() { return process != null && process.isAlive(); }

    static void clear(File file) {
        File[] children = file.listFiles();
        if (children != null) for (File child : children) clear(child);
        file.delete();
    }

    @Override public void close() {
        if (alive()) {
            process.destroy();
            try {
                if (!process.waitFor(500, java.util.concurrent.TimeUnit.MILLISECONDS)) process.destroyForcibly();
            } catch (InterruptedException e) { process.destroyForcibly(); }
        }
        clear(dir);
    }
}
