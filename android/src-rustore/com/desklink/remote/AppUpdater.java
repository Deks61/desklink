package com.desklink.remote;

import android.app.Activity;
import android.content.Context;
import java.io.File;

public final class AppUpdater {
    public static final String CURRENT_VERSION = "1.4.0";
    public static final boolean SELF_UPDATE_ENABLED = false;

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
        return false;
    }

    public static boolean openInstallPermissionSettings(Activity activity) {
        return false;
    }

    public static boolean isNewerVersion(String latestTag, String currentVersion) {
        return false;
    }

    public static void checkLatest(CheckCallback callback) {
        if (callback != null) {
            callback.onResult(true, null, "Обновления приходят через RuStore (v" + CURRENT_VERSION + ")");
        }
    }

    public static void downloadAndVerifyApk(Context context, ReleaseInfo info, DownloadCallback callback) {
        if (callback != null) {
            callback.onComplete(false, null, "Самообновление отключено в версии для RuStore");
        }
    }

    public static void installApk(Context context, File apkFile) throws Exception {
        throw new UnsupportedOperationException("Самообновление отключено в версии для RuStore");
    }
}
