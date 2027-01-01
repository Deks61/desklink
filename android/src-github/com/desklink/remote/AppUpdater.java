package com.desklink.remote;

import android.app.Activity;
import android.app.PendingIntent;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;
import android.net.Uri;
import android.os.Build;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import org.json.JSONArray;
import org.json.JSONObject;
import java.io.BufferedReader;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.InputStreamReader;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.util.Locale;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public final class AppUpdater {
    public static final String CURRENT_VERSION = "1.5.1";
    public static final boolean SELF_UPDATE_ENABLED = true;
    public static final String LATEST_RELEASE_API = "https://api.github.com/repos/Deks61/desklink/releases/latest";

    private static final Pattern SHA_LINE = Pattern.compile("^([0-9a-fA-F]{64})\\s+\\*?(.+?)\\s*$");

    public static final class ReleaseInfo {
        public final String tagName;
        public final String version;
        public final String apkUrl;
        public final long apkSize;
        public final String sha256SumsUrl;
        public final String notes;
        public final boolean isNewer;

        public ReleaseInfo(String tagName, String version, String apkUrl, long apkSize,
                           String sha256SumsUrl, String notes, boolean isNewer) {
            this.tagName = tagName;
            this.version = version;
            this.apkUrl = apkUrl;
            this.apkSize = apkSize;
            this.sha256SumsUrl = sha256SumsUrl;
            this.notes = notes;
            this.isNewer = isNewer;
        }
    }

    public interface CheckCallback {
        void onResult(boolean ok, ReleaseInfo info, String message);
    }

    public interface DownloadCallback {
        void onProgress(int percent);
        void onComplete(boolean ok, File apkFile, String error);
    }

    private AppUpdater() {}

    public static boolean canInstallPackages(Context context) {
        return Build.VERSION.SDK_INT < 26 || context.getPackageManager().canRequestPackageInstalls();
    }

    public static boolean openInstallPermissionSettings(Activity activity) {
        Intent intent = new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                Uri.parse("package:" + activity.getPackageName()));
        try {
            activity.startActivity(intent);
            return true;
        } catch (Exception ex) {
            return false;
        }
    }

    public static boolean isNewerVersion(String latestTag, String currentVersion) {
        int[] latest = parseVersionParts(latestTag);
        int[] current = parseVersionParts(currentVersion);
        if (latest == null || current == null) return false;
        for (int i = 0; i < 3; i++) {
            if (latest[i] != current[i]) return latest[i] > current[i];
        }
        return false;
    }

    private static int[] parseVersionParts(String raw) {
        if (raw == null) return null;
        String s = raw.trim();
        if (s.startsWith("v") || s.startsWith("V")) s = s.substring(1);
        int dash = s.indexOf('-');
        if (dash >= 0) s = s.substring(0, dash);
        int plus = s.indexOf('+');
        if (plus >= 0) s = s.substring(0, plus);
        if (s.isEmpty()) return null;

        String[] parts = s.split("\\.");
        int[] out = new int[]{0, 0, 0};
        try {
            for (int i = 0; i < Math.min(3, parts.length); i++) {
                out[i] = Math.max(0, Integer.parseInt(parts[i].trim()));
            }
            return out;
        } catch (NumberFormatException ex) {
            return null;
        }
    }

    public static void checkLatest(CheckCallback callback) {
        Handler main = new Handler(Looper.getMainLooper());
        new Thread(() -> {
            HttpURLConnection conn = null;
            try {
                URL url = new URL(LATEST_RELEASE_API);
                conn = (HttpURLConnection) url.openConnection();
                conn.setRequestMethod("GET");
                conn.setConnectTimeout(10000);
                conn.setReadTimeout(12000);
                conn.setRequestProperty("User-Agent", "DeskLinkApp/" + CURRENT_VERSION);
                conn.setRequestProperty("Accept", "application/vnd.github+json");

                int code = conn.getResponseCode();
                if (code < 200 || code >= 300) {
                    String err = "Ошибка проверки (HTTP " + code + ")";
                    main.post(() -> callback.onResult(false, null, err));
                    return;
                }

                String body = readAll(conn.getInputStream());
                JSONObject root = new JSONObject(body);
                String tag = root.optString("tag_name", "").trim();
                if (tag.isEmpty()) {
                    main.post(() -> callback.onResult(false, null, "Пустой ответ GitHub Releases"));
                    return;
                }

                String ver = (tag.startsWith("v") || tag.startsWith("V")) ? tag.substring(1) : tag;
                String notes = root.optString("body", "");
                String apkUrl = "";
                long apkSize = 0;
                String shaUrl = "";

                JSONArray assets = root.optJSONArray("assets");
                if (assets != null) {
                    for (int i = 0; i < assets.length(); i++) {
                        JSONObject a = assets.optJSONObject(i);
                        if (a == null) continue;
                        String name = a.optString("name", "");
                        String dl = a.optString("browser_download_url", "");
                        if (dl.isEmpty()) continue;
                        if (name.equalsIgnoreCase("DeskLink.apk")) {
                            apkUrl = dl;
                            apkSize = a.optLong("size", 0);
                        } else if (name.equalsIgnoreCase("SHA256SUMS.txt")) {
                            shaUrl = dl;
                        }
                    }
                }

                boolean newer = isNewerVersion(tag, CURRENT_VERSION);
                ReleaseInfo info = new ReleaseInfo(tag, ver, apkUrl, apkSize, shaUrl, notes, newer);
                String msg = newer
                        ? "Доступно обновление " + tag
                        : "Установлена последняя версия (v" + CURRENT_VERSION + ")";
                main.post(() -> callback.onResult(true, info, msg));
            } catch (Exception ex) {
                String msg = "Нет связи с GitHub: " + ex.getMessage();
                main.post(() -> callback.onResult(false, null, msg));
            } finally {
                if (conn != null) conn.disconnect();
            }
        }).start();
    }

    public static void downloadAndVerifyApk(Context context, ReleaseInfo info, DownloadCallback callback) {
        Handler main = new Handler(Looper.getMainLooper());
        if (info == null || info.apkUrl == null || info.apkUrl.isEmpty()) {
            main.post(() -> callback.onComplete(false, null, "В релизе не найден DeskLink.apk"));
            return;
        }

        new Thread(() -> {
            File dir = new File(context.getCacheDir(), "updates");
            if (!dir.exists()) dir.mkdirs();
            File tmp = new File(dir, "DeskLink-update.apk.tmp");
            File target = new File(dir, "DeskLink-update.apk");

            HttpURLConnection conn = null;
            try {
                String expectedHash = null;
                if (info.sha256SumsUrl != null && !info.sha256SumsUrl.isEmpty()) {
                    String sums = fetchText(info.sha256SumsUrl);
                    expectedHash = parseSha256ForFile(sums, "DeskLink.apk");
                }

                conn = openFollowingRedirects(info.apkUrl);
                int code = conn.getResponseCode();
                if (code < 200 || code >= 300) {
                    throw new Exception("HTTP " + code);
                }

                long total = conn.getContentLengthLong();
                if (total <= 0) total = info.apkSize;

                MessageDigest digest = MessageDigest.getInstance("SHA-256");
                try (InputStream in = conn.getInputStream();
                     FileOutputStream out = new FileOutputStream(tmp)) {
                    byte[] buf = new byte[16384];
                    long copied = 0;
                    int lastPct = -1;
                    int n;
                    while ((n = in.read(buf)) > 0) {
                        out.write(buf, 0, n);
                        digest.update(buf, 0, n);
                        copied += n;
                        if (total > 0) {
                            int pct = (int) Math.min(100, (copied * 100L) / total);
                            if (pct != lastPct) {
                                lastPct = pct;
                                main.post(() -> callback.onProgress(pct));
                            }
                        }
                    }
                    out.flush();
                }

                if (expectedHash != null && !expectedHash.isEmpty()) {
                    String actual = toHexLower(digest.digest());
                    if (!actual.equalsIgnoreCase(expectedHash)) {
                        tmp.delete();
                        throw new Exception("SHA-256 не совпадает — загрузка отклонена");
                    }
                }

                if (target.exists()) target.delete();
                if (!tmp.renameTo(target)) {
                    throw new Exception("Не удалось сохранить APK");
                }

                main.post(() -> callback.onProgress(100));
                main.post(() -> callback.onComplete(true, target, null));
            } catch (Exception ex) {
                tmp.delete();
                String err = ex.getMessage() == null ? "Ошибка загрузки" : ex.getMessage();
                main.post(() -> callback.onComplete(false, null, err));
            } finally {
                if (conn != null) conn.disconnect();
            }
        }).start();
    }

    public static void installApk(Context context, File apkFile) throws Exception {
        PackageInstaller installer = context.getPackageManager().getPackageInstaller();
        PackageInstaller.SessionParams params =
                new PackageInstaller.SessionParams(PackageInstaller.SessionParams.MODE_FULL_INSTALL);
        int sessionId = installer.createSession(params);
        PackageInstaller.Session session = installer.openSession(sessionId);
        try {
            try (OutputStream out = session.openWrite("desklink_update.apk", 0, apkFile.length());
                 FileInputStream in = new FileInputStream(apkFile)) {
                byte[] buf = new byte[16384];
                int n;
                while ((n = in.read(buf)) > 0) {
                    out.write(buf, 0, n);
                }
                session.fsync(out);
            }

            Intent callbackIntent = new Intent(context, InstallResultReceiver.class);
            int flags = PendingIntent.FLAG_UPDATE_CURRENT;
            if (Build.VERSION.SDK_INT >= 31) {
                flags |= PendingIntent.FLAG_MUTABLE;
            }
            PendingIntent pi = PendingIntent.getBroadcast(context, sessionId, callbackIntent, flags);
            session.commit(pi.getIntentSender());
        } finally {
            session.close();
        }
    }

    private static HttpURLConnection openFollowingRedirects(String urlStr) throws Exception {
        String current = urlStr;
        for (int i = 0; i < 6; i++) {
            HttpURLConnection conn = (HttpURLConnection) new URL(current).openConnection();
            conn.setInstanceFollowRedirects(true);
            conn.setConnectTimeout(15000);
            conn.setReadTimeout(30000);
            conn.setRequestProperty("User-Agent", "DeskLinkApp/" + CURRENT_VERSION);
            int code = conn.getResponseCode();
            if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308) {
                String loc = conn.getHeaderField("Location");
                conn.disconnect();
                if (loc == null || loc.isEmpty()) throw new Exception("Некорректный редирект");
                current = loc;
                continue;
            }
            return conn;
        }
        throw new Exception("Слишком много редиректов");
    }

    private static String fetchText(String urlStr) throws Exception {
        HttpURLConnection conn = openFollowingRedirects(urlStr);
        try {
            if (conn.getResponseCode() < 200 || conn.getResponseCode() >= 300) return "";
            return readAll(conn.getInputStream());
        } finally {
            conn.disconnect();
        }
    }

    private static String readAll(InputStream in) throws Exception {
        StringBuilder sb = new StringBuilder();
        try (BufferedReader br = new BufferedReader(new InputStreamReader(in, StandardCharsets.UTF_8))) {
            String line;
            while ((line = br.readLine()) != null) {
                sb.append(line).append('\n');
            }
        }
        return sb.toString();
    }

    private static String parseSha256ForFile(String sums, String fileName) {
        if (sums == null || sums.isEmpty()) return null;
        for (String line : sums.split("\\r?\\n")) {
            Matcher m = SHA_LINE.matcher(line.trim());
            if (!m.matches()) continue;
            String hash = m.group(1).toLowerCase(Locale.ROOT);
            String path = m.group(2).trim();
            int slash = Math.max(path.lastIndexOf('/'), path.lastIndexOf('\\'));
            String base = slash >= 0 ? path.substring(slash + 1) : path;
            if (base.equalsIgnoreCase(fileName)) return hash;
        }
        return null;
    }

    private static String toHexLower(byte[] bytes) {
        char[] hex = "0123456789abcdef".toCharArray();
        char[] out = new char[bytes.length * 2];
        for (int i = 0; i < bytes.length; i++) {
            int v = bytes[i] & 0xFF;
            out[i * 2] = hex[v >>> 4];
            out[i * 2 + 1] = hex[v & 0x0F];
        }
        return new String(out);
    }
}
