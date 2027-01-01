package com.desklink.remote;

import android.content.Context;
import android.content.SharedPreferences;
import android.net.Uri;
import org.json.JSONArray;
import org.json.JSONObject;
import java.util.ArrayList;
import java.util.List;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

public final class ServerPrefs {
    private static final String PREF_NAME = "desklink_prefs";
    private static final String KEY_LAST_URL = "last_url";
    private static final String KEY_AUTO_CONNECT = "auto_connect";
    private static final String KEY_SAVED = "saved_servers";
    private static final String KEY_LAST_UPDATE_CHECK = "last_update_check_ms";
    private static final int DEFAULT_PORT = 8765;

    private static final Pattern IPV4_ONLY = Pattern.compile("^\\d{1,3}(\\.\\d{1,3}){3}$");
    private static final Pattern FIRST_URL = Pattern.compile("https?://[^\\s<>\"'\\)]+");

    public static final class SavedServer {
        public final String name;
        public final String url;

        public SavedServer(String name, String url) {
            this.name = name;
            this.url = url;
        }
    }

    private final SharedPreferences prefs;

    public ServerPrefs(Context context) {
        prefs = context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE);
    }

    public String getLastUrl() {
        return prefs.getString(KEY_LAST_URL, "");
    }

    public void setLastUrl(String url) {
        prefs.edit().putString(KEY_LAST_URL, url == null ? "" : url).apply();
    }

    public boolean isAutoConnect() {
        return prefs.getBoolean(KEY_AUTO_CONNECT, true);
    }

    public void setAutoConnect(boolean enabled) {
        prefs.edit().putBoolean(KEY_AUTO_CONNECT, enabled).apply();
    }

    public long getLastUpdateCheckMs() {
        return prefs.getLong(KEY_LAST_UPDATE_CHECK, 0L);
    }

    public void setLastUpdateCheckMs(long valueMs) {
        prefs.edit().putLong(KEY_LAST_UPDATE_CHECK, valueMs).apply();
    }

    public List<SavedServer> getSavedServers() {
        List<SavedServer> list = new ArrayList<>();
        String raw = prefs.getString(KEY_SAVED, "[]");
        try {
            JSONArray arr = new JSONArray(raw);
            for (int i = 0; i < arr.length(); i++) {
                JSONObject o = arr.optJSONObject(i);
                if (o == null) continue;
                String url = o.optString("url", "").trim();
                String name = o.optString("name", url).trim();
                if (!url.isEmpty()) list.add(new SavedServer(name.isEmpty() ? url : name, url));
            }
        } catch (Exception ignored) {
        }
        return list;
    }

    public void addSavedServer(String name, String url) {
        String normalized = normalizeOrigin(url);
        if (normalized.isEmpty()) return;

        List<SavedServer> current = getSavedServers();
        List<SavedServer> next = new ArrayList<>();
        String label = (name == null || name.trim().isEmpty()) ? hostLabel(normalized) : name.trim();
        next.add(new SavedServer(label, normalized));

        for (SavedServer s : current) {
            if (!s.url.equalsIgnoreCase(normalized)) {
                next.add(s);
            }
            if (next.size() >= 10) break;
        }
        saveList(next);
    }

    public void removeSavedServer(String url) {
        List<SavedServer> current = getSavedServers();
        List<SavedServer> next = new ArrayList<>();
        for (SavedServer s : current) {
            if (!s.url.equalsIgnoreCase(url)) next.add(s);
        }
        saveList(next);
        if (getLastUrl().equalsIgnoreCase(url)) {
            setLastUrl(next.isEmpty() ? "" : next.get(0).url);
        }
    }

    private void saveList(List<SavedServer> list) {
        JSONArray arr = new JSONArray();
        try {
            for (SavedServer s : list) {
                JSONObject o = new JSONObject();
                o.put("name", s.name);
                o.put("url", s.url);
                arr.put(o);
            }
        } catch (Exception ignored) {
        }
        prefs.edit().putString(KEY_SAVED, arr.toString()).apply();
    }

    public static String extractFirstUrl(String text) {
        if (text == null) return "";
        Matcher m = FIRST_URL.matcher(text);
        if (m.find()) {
            return m.group();
        }
        return text.trim();
    }

    public static String normalizeUrl(String raw) {
        if (raw == null) return "";
        String s = raw.trim();
        if (s.isEmpty()) return "";

        if (!s.startsWith("http://") && !s.startsWith("https://")) {
            if (IPV4_ONLY.matcher(s).matches()) {
                s = "http://" + s + ":" + DEFAULT_PORT;
            } else {
                s = "http://" + s;
            }
        }

        Uri uri = Uri.parse(s);
        if (uri.getHost() == null || uri.getHost().isEmpty()) return "";
        return s;
    }

    public static String normalizeOrigin(String raw) {
        String normalized = normalizeUrl(raw);
        if (normalized.isEmpty()) return "";
        Uri uri = Uri.parse(normalized);
        String scheme = uri.getScheme();
        String host = uri.getHost();
        int port = uri.getPort();
        if (scheme == null || host == null) return "";
        if (port == -1) return scheme + "://" + host;
        return scheme + "://" + host + ":" + port;
    }

    private static String hostLabel(String url) {
        Uri uri = Uri.parse(url);
        String host = uri.getHost();
        return host == null || host.isEmpty() ? url : host;
    }
}
