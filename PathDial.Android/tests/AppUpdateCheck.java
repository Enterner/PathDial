package io.pathdial.android;

import org.json.JSONArray;
import java.io.File;
import java.io.FileOutputStream;
import static java.nio.charset.StandardCharsets.UTF_8;

public final class AppUpdateCheck {
    public static void main(String[] args) throws Exception {
        int[] v1 = AppUpdate.parseVersion("0.1.3");
        int[] v2 = AppUpdate.parseVersion("v0.1.4");
        int[] v3 = AppUpdate.parseVersion("0.2.0");
        if (v1 == null || v2 == null || v3 == null) throw new AssertionError("Valid versions failed to parse");
        if (AppUpdate.compareVersions(v1, v2) >= 0 || AppUpdate.compareVersions(v2, v3) >= 0)
            throw new AssertionError("Version ordering mismatch");
        if (AppUpdate.parseVersion("0.1") != null || AppUpdate.parseVersion("0.1.4-beta") != null
                || AppUpdate.parseVersion("0.1.4.1") != null || AppUpdate.parseVersion("") != null)
            throw new AssertionError("Invalid version accepted");

        String sha = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        String json = "["
                + "{\"tag_name\":\"v0.1.6\",\"draft\":true,\"prerelease\":false,\"assets\":[{\"id\":1,\"name\":\"PathDial-0.1.6-android.apk\",\"size\":10,\"digest\":\"sha256:" + sha + "\"}]},"
                + "{\"tag_name\":\"v0.1.5\",\"draft\":false,\"prerelease\":true,\"assets\":[{\"id\":2,\"name\":\"PathDial-0.1.5-android.apk\",\"size\":10,\"digest\":\"sha256:" + sha + "\"}]},"
                + "{\"tag_name\":\"v0.1.4\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"id\":3,\"name\":\"PathDial-0.1.4-android.apk\",\"size\":20,\"digest\":\"sha256:bad\"}]},"
                + "{\"tag_name\":\"v0.1.4\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"id\":4,\"name\":\"PathDial-0.1.4-android.apk\",\"size\":20,\"digest\":\"sha256:" + sha + "\"}]},"
                + "{\"tag_name\":\"v0.1.3\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"id\":5,\"name\":\"PathDial-0.1.3-android.apk\",\"size\":15,\"digest\":\"sha256:" + sha + "\"}]}"
                + "]";
        AppUpdate.Release latest = AppUpdate.selectLatest(new JSONArray(json));
        if (latest == null || !"0.1.4".equals(latest.version) || latest.assetId != 4 || !sha.equals(latest.sha256))
            throw new AssertionError("Unexpected release selected: " + (latest == null ? "null" : latest.version));

        File temp = File.createTempFile("pathdial-sha-", ".bin");
        try {
            try (FileOutputStream out = new FileOutputStream(temp)) {
                out.write("hello".getBytes(UTF_8));
            }
            String expectedHello = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
            if (!AppUpdate.matchesSha256(temp, expectedHello))
                throw new AssertionError("SHA-256 verification failed");
        } finally {
            temp.delete();
        }
        if (!"512 B".equals(AppUpdate.formatSize(512))
                || !"1.5 KB".equals(AppUpdate.formatSize(1536))
                || !"2.5 MB".equals(AppUpdate.formatSize(2621440)))
            throw new AssertionError("formatSize mismatch");
        if (!"新加坡 01".equals(Dial.formatNodeName("新加坡 01 | 推荐", true))
                || !"新加坡 01".equals(Dial.formatNodeName("新加坡 01 (推荐)", true))
                || !"新加坡01".equals(Dial.formatNodeName("新加坡01 推荐", true))
                || !"香港 02".equals(Dial.formatNodeName("香港 02 【高速】", true))
                || !"新加坡 01 | 推荐".equals(Dial.formatNodeName("新加坡 01 | 推荐", false)))
            throw new AssertionError("formatNodeName mismatch");
        System.out.println("Android update checks passed");
    }
}
