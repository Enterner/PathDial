package io.pathdial.android;

import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageInstaller;
import android.content.pm.PackageManager;
import android.os.Build;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.Authenticator;
import java.net.HttpURLConnection;
import java.net.InetSocketAddress;
import java.net.PasswordAuthentication;
import java.net.Proxy;
import java.net.URL;
import java.security.MessageDigest;
import java.util.Locale;
import static java.nio.charset.StandardCharsets.UTF_8;

final class AppUpdate {
    static final String REPOSITORY = "https://api.github.com/repos/Enterner/PathDial";
    static final String PACKAGES = REPOSITORY + "/contents/packages";
    private static final String USER_AGENT = "PathDial-Android/1.0";
    private static final String APK_CACHE_NAME = "update-download.apk";
    private static final int CONNECT_TIMEOUT_MS = 15000;
    private static final int READ_TIMEOUT_MS = 25000;

    static final class ProxyConfig {
        final int socksPort;
        final String user;
        final String password;
        ProxyConfig(int socksPort, String user, String password) {
            this.socksPort = socksPort;
            this.user = user;
            this.password = password;
        }
    }

    private static volatile ProxyConfig activeProxyAuth;

    private static void ensureAuthenticator(ProxyConfig proxy) {
        if (proxy == null) return;
        activeProxyAuth = proxy;
        Authenticator.setDefault(new Authenticator() {
            @Override protected PasswordAuthentication getPasswordAuthentication() {
                ProxyConfig cfg = activeProxyAuth;
                if (cfg != null && getRequestorType() == RequestorType.PROXY
                        && "127.0.0.1".equals(getRequestingHost())
                        && getRequestingPort() == cfg.socksPort) {
                    return new PasswordAuthentication(cfg.user, cfg.password.toCharArray());
                }
                return null;
            }
        });
    }

    interface Progress {
        void onStatus(String message);
        default void onProgress(String message, long received, long total, long speedBps) {
            onStatus(message);
        }
    }

    static final class Release {
        final String version;
        final int[] parts;
        final String name;
        final long assetId;
        final long size;
        final String sha256;

        Release(String version, int[] parts, String name, long assetId, long size, String sha256) {
            this.version = version;
            this.parts = parts;
            this.name = name;
            this.assetId = assetId;
            this.size = size;
            this.sha256 = sha256;
        }
    }

    static int[] parseVersion(String raw) {
        if (raw == null) return null;
        String text = raw.trim();
        if (text.startsWith("v") || text.startsWith("V")) text = text.substring(1);
        String[] segments = text.split("\\.", -1);
        if (segments.length != 3) return null;
        int[] parts = new int[3];
        for (int i = 0; i < 3; i++) {
            String s = segments[i];
            if (s.isEmpty() || s.length() > 9) return null;
            for (int j = 0; j < s.length(); j++) {
                char c = s.charAt(j);
                if (c < '0' || c > '9') return null;
            }
            parts[i] = Integer.parseInt(s);
        }
        return parts;
    }

    static int compareVersions(int[] a, int[] b) {
        for (int i = 0; i < 3; i++) {
            if (a[i] != b[i]) return Integer.compare(a[i], b[i]);
        }
        return 0;
    }

    private static boolean isHex64(String value) {
        if (value == null || value.length() != 64) return false;
        for (int i = 0; i < 64; i++) {
            char c = value.charAt(i);
            boolean ok = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!ok) return false;
        }
        return true;
    }

    static Release selectLatest(JSONArray releases) {
        if (releases == null) return null;
        Release best = null;
        for (int i = 0; i < releases.length(); i++) {
            JSONObject item = releases.optJSONObject(i);
            if (item == null || item.optBoolean("draft") || item.optBoolean("prerelease")) continue;
            int[] parts = parseVersion(item.optString("tag_name", ""));
            if (parts == null) continue;
            String version = parts[0] + "." + parts[1] + "." + parts[2];
            String expectedName = "PathDial-" + version + "-android.apk";
            JSONArray assets = item.optJSONArray("assets");
            if (assets == null) continue;
            for (int j = 0; j < assets.length(); j++) {
                JSONObject asset = assets.optJSONObject(j);
                if (asset == null || !expectedName.equals(asset.optString("name", ""))) continue;
                String digest = asset.optString("digest", "");
                if (digest.length() != 71 || !digest.regionMatches(true, 0, "sha256:", 0, 7)) continue;
                String sha = digest.substring(7).toLowerCase(Locale.ROOT);
                if (!isHex64(sha)) continue;
                long id = asset.optLong("id", -1);
                if (id <= 0) continue;
                long size = Math.max(0L, asset.optLong("size", 0L));
                Release candidate = new Release(version, parts, expectedName, id, size, sha);
                if (best == null || compareVersions(candidate.parts, best.parts) > 0) best = candidate;
                break;
            }
        }
        return best;
    }

    static Release latestRelease() throws Exception {
        return latestRelease(null);
    }

    static Release latestRelease(ProxyConfig proxy) throws Exception {
        if (proxy != null) {
            try {
                return fetchLatestRelease(proxy);
            } catch (IOException ignored) {
                // Fall back to direct connection if local proxy is unavailable.
            }
        }
        return fetchLatestRelease(null);
    }

    private static Release fetchLatestRelease(ProxyConfig proxy) throws Exception {
        HttpURLConnection conn = open(REPOSITORY + "/releases", "application/vnd.github+json", proxy);
        try {
            int code = conn.getResponseCode();
            if (code != 200) throw new IOException("GitHub 返回状态码 " + code);
            String body = readText(conn.getInputStream());
            return selectLatest(new JSONArray(body));
        } finally {
            conn.disconnect();
        }
    }

    static String currentVersion(Context context) {
        try {
            PackageInfo info = context.getPackageManager().getPackageInfo(context.getPackageName(), 0);
            return info.versionName != null ? info.versionName : "0.0.0";
        } catch (Exception e) {
            return "0.0.0";
        }
    }

    static File cachedApk(Context context) {
        return new File(context.getCacheDir(), APK_CACHE_NAME);
    }

    static void clearCache(Context context) {
        File apk = cachedApk(context);
        if (apk.exists()) apk.delete();
        File part = new File(context.getCacheDir(), APK_CACHE_NAME + ".part");
        if (part.exists()) part.delete();
    }

    static File downloadVerified(Context context, Release release, Progress progress) throws Exception {
        return downloadVerified(context, release, progress, null);
    }

    static File downloadVerified(Context context, Release release, Progress progress, ProxyConfig proxy) throws Exception {
        File target = cachedApk(context);
        if (target.isFile() && matchesSha256(target, release.sha256)) return target;
        File part = new File(context.getCacheDir(), APK_CACHE_NAME + ".part");
        if (part.exists()) part.delete();
        boolean verified = false;
        if (proxy != null) {
            try {
                downloadFile(release, part, false, progress, proxy);
                verified = matchesSha256(part, release.sha256);
            } catch (IOException ignored) {
                if (part.exists()) part.delete();
            }
        }
        if (!verified) {
            if (part.exists()) part.delete();
            try {
                downloadFile(release, part, false, progress, null);
                if (!matchesSha256(part, release.sha256)) throw new IOException("安装包校验不匹配");
            } catch (IOException primaryError) {
                if (part.exists()) part.delete();
                progress.onProgress("下载中断，正在尝试同版本仓库镜像…", -1L, -1L, 0L);
                downloadFile(release, part, true, progress, proxy);
                if (!matchesSha256(part, release.sha256)) {
                    part.delete();
                    throw new IOException("更新文件校验失败，已取消更新");
                }
            }
        }
        if (target.exists() && !target.delete()) throw new IOException("无法清理旧的安装包缓存");
        if (!part.renameTo(target)) throw new IOException("无法保存更新安装包");
        return target;
    }

    private static void downloadFile(Release release, File dest, boolean mirror, Progress progress, ProxyConfig proxy) throws IOException {
        String url = mirror
                ? PACKAGES + "/v" + release.version + "/" + release.name + "?ref=main"
                : REPOSITORY + "/releases/assets/" + release.assetId;
        String accept = mirror ? "application/vnd.github.raw+json" : "application/octet-stream";
        HttpURLConnection conn = open(url, accept, proxy);
        try {
            int code = conn.getResponseCode();
            if (code != 200) throw new IOException("下载失败（HTTP " + code + "）");
            String contentType = conn.getContentType();
            if (contentType != null && contentType.toLowerCase(Locale.ROOT).startsWith("application/json"))
                throw new IOException("GitHub 未返回更新文件");
            long total = conn.getContentLengthLong();
            if (total <= 0) total = release.size;
            if (total > 0) {
                progress.onProgress("正在下载 " + release.version, 0L, total, 0L);
            } else {
                progress.onProgress("正在下载 " + release.version + "…", -1L, -1L, 0L);
            }
            byte[] buffer = new byte[81920];
            long received = 0;
            long reported = 0;
            long lastReportAt = System.nanoTime();
            long speedBps = 0;
            try (InputStream in = conn.getInputStream(); FileOutputStream out = new FileOutputStream(dest)) {
                int read;
                while ((read = in.read(buffer)) != -1) {
                    out.write(buffer, 0, read);
                    received += read;
                    long now = System.nanoTime();
                    long elapsedNs = now - lastReportAt;
                    boolean done = total > 0 && received >= total;
                    if (done || (received - reported >= 131072 && elapsedNs >= 150_000_000L) || elapsedNs >= 400_000_000L) {
                        if (elapsedNs > 0) {
                            long instant = (received - reported) * 1_000_000_000L / elapsedNs;
                            speedBps = speedBps == 0 ? instant : (speedBps * 2 + instant) / 3;
                        }
                        reported = received;
                        lastReportAt = now;
                        if (total > 0) {
                            progress.onProgress("正在下载 " + release.version, received, total, speedBps);
                        } else {
                            progress.onProgress("已下载 " + formatSize(received), received, -1L, speedBps);
                        }
                    }
                }
            }
            if (total > 0 && reported < received) {
                progress.onProgress("正在下载 " + release.version, received, total, speedBps);
            }
        } finally {
            conn.disconnect();
        }
    }

    static String formatDownloadProgress(long received, long total) {
        int pct = (int) Math.min(100L, Math.max(0L, received * 100L / total));
        return "正在下载 " + pct + "%";
    }

    static String formatSize(long bytes) {
        if (bytes < 1024L) return bytes + " B";
        if (bytes < 1048576L) return String.format(Locale.US, "%.1f KB", bytes / 1024f);
        return String.format(Locale.US, "%.1f MB", bytes / 1048576f);
    }

    static boolean matchesSha256(File file, String expectedHex) throws Exception {
        return expectedHex != null && expectedHex.equalsIgnoreCase(sha256Hex(file));
    }

    static String sha256Hex(File file) throws Exception {
        MessageDigest digest = MessageDigest.getInstance("SHA-256");
        byte[] buffer = new byte[65536];
        try (FileInputStream in = new FileInputStream(file)) {
            int read;
            while ((read = in.read(buffer)) != -1) digest.update(buffer, 0, read);
        }
        byte[] hash = digest.digest();
        StringBuilder sb = new StringBuilder(hash.length * 2);
        for (byte b : hash) {
            sb.append(Character.forDigit((b >>> 4) & 0xf, 16));
            sb.append(Character.forDigit(b & 0xf, 16));
        }
        return sb.toString();
    }

    static void validateApk(Context context, File apk) throws Exception {
        PackageManager pm = context.getPackageManager();
        PackageInfo archive = pm.getPackageArchiveInfo(apk.getAbsolutePath(), 0);
        if (archive == null) throw new IOException("安装包已损坏或无法解析");
        if (!context.getPackageName().equals(archive.packageName))
            throw new IOException("安装包标识不匹配（" + archive.packageName + "）");
        PackageInfo current = pm.getPackageInfo(context.getPackageName(), 0);
        if (archive.getLongVersionCode() < current.getLongVersionCode())
            throw new IOException("安装包版本低于当前已安装版本");
    }

    static void install(Context context, File apk) throws Exception {
        validateApk(context, apk);
        PackageInstaller installer = context.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params = new PackageInstaller.SessionParams(
                PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        params.setAppPackageName(context.getPackageName());
        params.setSize(apk.length());
        int sessionId = installer.createSession(params);
        PackageInstaller.Session session = null;
        boolean committed = false;
        try {
            session = installer.openSession(sessionId);
            byte[] buffer = new byte[65536];
            try (FileInputStream in = new FileInputStream(apk);
                 OutputStream out = session.openWrite("base.apk", 0, apk.length())) {
                int read;
                while ((read = in.read(buffer)) != -1) out.write(buffer, 0, read);
                session.fsync(out);
            }
            Intent callback = new Intent(context, InstallReceiver.class);
            int flags = PendingIntent.FLAG_UPDATE_CURRENT
                    | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
            PendingIntent sender = PendingIntent.getBroadcast(context, sessionId, callback, flags);
            session.commit(sender.getIntentSender());
            committed = true;
        } finally {
            if (session != null) {
                if (!committed) session.abandon();
                session.close();
            }
        }
    }

    private static HttpURLConnection open(String url, String accept, ProxyConfig proxy) throws IOException {
        HttpURLConnection conn;
        if (proxy != null && proxy.socksPort > 0) {
            ensureAuthenticator(proxy);
            Proxy socks = new Proxy(Proxy.Type.SOCKS, new InetSocketAddress("127.0.0.1", proxy.socksPort));
            conn = (HttpURLConnection) new URL(url).openConnection(socks);
        } else {
            conn = (HttpURLConnection) new URL(url).openConnection(Proxy.NO_PROXY);
        }
        conn.setInstanceFollowRedirects(true);
        conn.setConnectTimeout(CONNECT_TIMEOUT_MS);
        conn.setReadTimeout(READ_TIMEOUT_MS);
        conn.setRequestProperty("User-Agent", USER_AGENT);
        conn.setRequestProperty("Accept", accept);
        return conn;
    }

    private static String readText(InputStream in) throws IOException {
        ByteArrayOutputStream out = new ByteArrayOutputStream();
        byte[] buffer = new byte[16384];
        try (InputStream stream = in) {
            int read;
            while ((read = stream.read(buffer)) != -1) out.write(buffer, 0, read);
        }
        return new String(out.toByteArray(), UTF_8);
    }
}
