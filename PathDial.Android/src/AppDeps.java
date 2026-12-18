package io.pathdial.android;

import android.Manifest;
import android.content.Context;
import android.content.pm.ApplicationInfo;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.PermissionInfo;
import android.os.Bundle;
import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.*;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

/**
 * Automatically discovers network-capable companion apps and background services
 * required by a selected package using PackageManager metadata, permission owners,
 * APK manifest <queries> declarations, and minimal known-suite fallbacks.
 */
final class AppDeps {
    static final String GEMINI = "com.google.android.apps.bard";
    static final String GOOGLE = "com.google.android.googlequicksearchbox";
    static final String GMS = "com.google.android.gms";
    static final String GSF = "com.google.android.gsf";
    static final String VENDING = "com.android.vending";

    private static final int MAX_DEPTH = 2;
    private static final int MAX_RESULTS = 12;

    private static final Map<String, String[]> KNOWN = new HashMap<>();
    private static final Set<String> IGNORED = new HashSet<>(Arrays.asList(
            "android",
            "com.android.shell",
            "com.android.systemui",
            "com.android.phone",
            "com.android.settings",
            "com.android.providers.settings",
            "com.android.providers.downloads",
            "com.android.providers.media",
            "com.android.providers.contacts",
            "com.android.providers.calendar",
            "com.android.externalstorage",
            "com.android.nfc",
            "com.android.bluetooth",
            "com.android.se",
            "com.android.keychain",
            "com.android.certinstaller",
            "com.android.permissioncontroller",
            "com.google.android.permissioncontroller"
    ));

    static {
        KNOWN.put(GEMINI, new String[]{GOOGLE, GMS, GSF, VENDING});
        KNOWN.put(GOOGLE, new String[]{GMS, GSF});
        KNOWN.put(GMS, new String[]{GSF});
    }

    private AppDeps() {}

    static final class Match {
        final int rank;
        final String reason;
        Match(int rank, String reason) { this.rank = rank; this.reason = reason; }
    }

    /** These are static candidates, never evidence of a runtime call. */
    static Map<String, Match> resolve(Context context, String rootPkg) {
        PackageManager pm = context.getPackageManager();
        String self = context.getPackageName();
        Map<String, Match> found = new LinkedHashMap<>();
        Set<String> visited = new HashSet<>();
        ArrayDeque<String> queue = new ArrayDeque<>();
        Map<String, Integer> depth = new HashMap<>();

        visited.add(rootPkg);
        queue.add(rootPkg);
        depth.put(rootPkg, 0);

        while (!queue.isEmpty() && found.size() < MAX_RESULTS) {
            String current = queue.poll();
            int d = depth.get(current);
            if (d >= MAX_DEPTH) continue;

            for (Map.Entry<String, String> entry : directDependencies(pm, current).entrySet()) {
                String dep = entry.getKey();
                if (found.size() >= MAX_RESULTS) break;
                if (dep.equals(rootPkg) || dep.equals(self) || IGNORED.contains(dep)) continue;
                if (!isEligibleDependency(pm, dep)) continue;
                if (found.containsKey(dep)) continue;
                int rank = 0;
                String reason = entry.getValue();
                if (d > 0) reason = "由其他关联组件间接引用";
                else if (GEMINI.equals(rootPkg) && GOOGLE.equals(dep)) {
                    reason = "承载 Gemini 界面，也会代理 Google 搜索";
                    rank = 2;
                } else if (GMS.equals(dep) && (GEMINI.equals(rootPkg) || GOOGLE.equals(rootPkg))) {
                    reason = "可能参与账号认证，也会影响其他应用的服务请求";
                    rank = 1;
                }
                found.put(dep, new Match(rank, reason));
                if (visited.add(dep) && d + 1 < MAX_DEPTH) {
                    depth.put(dep, d + 1);
                    queue.add(dep);
                }
            }
        }
        return found;
    }

    private static Map<String, String> directDependencies(PackageManager pm, String pkg) {
        Map<String, String> deps = new LinkedHashMap<>();
        String[] known = KNOWN.get(pkg);
        if (known != null) for (String dep : known)
            deps.put(dep, VENDING.equals(dep) ? "同属 Google 应用套件，通常无需代理商店" : "同属 Google 应用套件");

        PackageInfo pi = null;
        try {
            pi = pm.getPackageInfo(pkg, PackageManager.GET_PERMISSIONS | PackageManager.GET_META_DATA);
        } catch (Exception ignored) {}
        if (pi == null) return deps;

        // 2. Permission owner reverse-lookup (e.g. GSF/GMS/Vending permissions -> owner package).
        if (pi.requestedPermissions != null) {
            for (String perm : pi.requestedPermissions) {
                if (perm == null || perm.startsWith("android.permission.")) continue;
                try {
                    PermissionInfo info = pm.getPermissionInfo(perm, 0);
                    if (info != null && info.packageName != null && !info.packageName.equals(pkg)) {
                        deps.putIfAbsent(info.packageName, "应用声明了此组件提供的权限");
                    }
                } catch (Exception ignored) {}
            }
        }

        // 3. Manifest <meta-data> SDK markers (e.g. Google Play Services version).
        ApplicationInfo ai = pi.applicationInfo;
        if (ai != null && ai.metaData != null) {
            Bundle meta = ai.metaData;
            for (String key : meta.keySet()) {
                if (key == null) continue;
                if (key.equals("com.google.android.gms.version") || key.startsWith("com.google.android.gms.")) {
                    deps.putIfAbsent(GMS, "应用包含 Google 服务 SDK 标记");
                    if (pkg.startsWith("com.google.")) deps.putIfAbsent(GSF, "可能使用 Google 服务框架");
                    break;
                }
            }
        }

        // 4. Parse APK binary AndroidManifest.xml <queries><package android:name="..."/>.
        if (ai != null && ai.sourceDir != null) {
            for (String queried : readQueriedPackages(ai.sourceDir)) {
                if (queried.equals(pkg) || IGNORED.contains(queried)) continue;
                if (isLikelyCompanion(pm, pkg, queried)) deps.putIfAbsent(queried, "安装包声明可查询此组件");
            }
        }

        return deps;
    }

    /**
     * Filters <queries><package> targets to avoid pulling unrelated share targets
     * (like messaging apps or browsers). Keeps same-vendor packages and headless
     * background service packages (no launcher activity).
     */
    private static boolean isLikelyCompanion(PackageManager pm, String owner, String target) {
        if (sameVendor(owner, target)) return true;
        try {
            return pm.getLaunchIntentForPackage(target) == null;
        } catch (Exception ignored) {
            return false;
        }
    }

    private static boolean sameVendor(String a, String b) {
        String[] pa = a.split("\\.");
        String[] pb = b.split("\\.");
        if (pa.length < 2 || pb.length < 2) return false;
        if (!pa[0].equals(pb[0]) || !pa[1].equals(pb[1])) return false;
        // Avoid treating all "com.android.*" packages as the same vendor suite.
        return !("com".equals(pa[0]) && "android".equals(pa[1]));
    }

    static boolean isEligibleDependency(PackageManager pm, String pkg) {
        try {
            ApplicationInfo info = pm.getApplicationInfo(pkg, 0);
            if (!info.enabled) return false;
            return pm.checkPermission(Manifest.permission.INTERNET, pkg) == PackageManager.PERMISSION_GRANTED;
        } catch (Exception ignored) {
            return false;
        }
    }

    /** Lightweight AXML reader that extracts <queries><package android:name="..."/> safely. */
    private static Set<String> readQueriedPackages(String apkPath) {
        LinkedHashSet<String> result = new LinkedHashSet<>();
        try (ZipFile zip = new ZipFile(apkPath)) {
            ZipEntry entry = zip.getEntry("AndroidManifest.xml");
            if (entry == null || entry.getSize() > 4 * 1024 * 1024) return result;
            byte[] data;
            try (InputStream in = zip.getInputStream(entry);
                 ByteArrayOutputStream out = new ByteArrayOutputStream()) {
                byte[] buf = new byte[8192];
                int n;
                while ((n = in.read(buf)) != -1) {
                    out.write(buf, 0, n);
                    if (out.size() > 4 * 1024 * 1024) return result;
                }
                data = out.toByteArray();
            }
            parseQueriesFromAxml(data, result);
        } catch (Exception ignored) {}
        return result;
    }

    private static void parseQueriesFromAxml(byte[] d, Set<String> out) {
        if (d.length < 8 || u16(d, 0) != 0x0003) return;
        int pos = u16(d, 2);
        String[] pool = null;
        int queriesDepth = 0;

        while (pos + 8 <= d.length) {
            int type = u16(d, pos);
            int headerSize = u16(d, pos + 2);
            int chunkSize = u32(d, pos + 4);
            if (chunkSize < 8 || pos + chunkSize > d.length) break;

            if (type == 0x0001 && pool == null) {
                pool = parseStringPool(d, pos, headerSize, chunkSize);
            } else if (type == 0x0102 && pool != null) {
                int body = pos + headerSize;
                if (body + 16 <= pos + chunkSize) {
                    String tag = str(pool, u32(d, body + 4));
                    if ("queries".equals(tag)) {
                        queriesDepth++;
                    } else if (queriesDepth > 0 && "package".equals(tag)) {
                        int attrStart = u16(d, body + 8);
                        int attrSize = u16(d, body + 10);
                        int attrCount = u16(d, body + 12);
                        int cursor = body + attrStart;
                        for (int i = 0; i < attrCount && cursor + 20 <= pos + chunkSize; i++) {
                            String attrName = str(pool, u32(d, cursor + 4));
                            if ("name".equals(attrName)) {
                                int raw = u32(d, cursor + 8);
                                String val = str(pool, raw);
                                if (val == null && (d[cursor + 15] & 0xff) == 3) {
                                    val = str(pool, u32(d, cursor + 16));
                                }
                                if (val != null && val.contains(".")) out.add(val);
                            }
                            cursor += Math.max(20, attrSize);
                        }
                    }
                }
            } else if (type == 0x0103 && pool != null) {
                int body = pos + headerSize;
                if (body + 8 <= pos + chunkSize) {
                    String tag = str(pool, u32(d, body + 4));
                    if ("queries".equals(tag) && queriesDepth > 0) queriesDepth--;
                }
            }
            pos += chunkSize;
        }
    }

    private static String[] parseStringPool(byte[] d, int start, int headerSize, int chunkSize) {
        if (headerSize < 28 || start + 28 > d.length) return null;
        int count = u32(d, start + 8);
        int flags = u32(d, start + 16);
        int stringsStart = u32(d, start + 20);
        boolean utf8 = (flags & 0x100) != 0;
        if (count <= 0 || count > 200000) return null;
        int offsetsBase = start + headerSize;
        int dataBase = start + stringsStart;
        if (offsetsBase + count * 4 > start + chunkSize || dataBase >= start + chunkSize) return null;

        String[] pool = new String[count];
        for (int i = 0; i < count; i++) {
            int off = dataBase + u32(d, offsetsBase + i * 4);
            if (off < dataBase || off >= start + chunkSize) continue;
            if (utf8) {
                int p = off;
                int charLen = d[p++] & 0xff;
                if ((charLen & 0x80) != 0) p++;
                if (p >= start + chunkSize) continue;
                int byteLen = d[p++] & 0xff;
                if ((byteLen & 0x80) != 0 && p < start + chunkSize) {
                    byteLen = ((byteLen & 0x7f) << 8) | (d[p++] & 0xff);
                }
                if (p + byteLen <= start + chunkSize) {
                    pool[i] = new String(d, p, byteLen, StandardCharsets.UTF_8);
                }
            } else {
                if (off + 2 > start + chunkSize) continue;
                int charLen = u16(d, off);
                int p = off + 2;
                if ((charLen & 0x8000) != 0 && p + 2 <= start + chunkSize) {
                    charLen = ((charLen & 0x7fff) << 16) | u16(d, p);
                    p += 2;
                }
                int byteLen = charLen * 2;
                if (byteLen >= 0 && p + byteLen <= start + chunkSize) {
                    pool[i] = new String(d, p, byteLen, StandardCharsets.UTF_16LE);
                }
            }
        }
        return pool;
    }

    private static String str(String[] pool, int index) {
        return index >= 0 && index < pool.length ? pool[index] : null;
    }

    private static int u16(byte[] d, int off) {
        return (d[off] & 0xff) | ((d[off + 1] & 0xff) << 8);
    }

    private static int u32(byte[] d, int off) {
        return (d[off] & 0xff)
                | ((d[off + 1] & 0xff) << 8)
                | ((d[off + 2] & 0xff) << 16)
                | ((d[off + 3] & 0xff) << 24);
    }
}
