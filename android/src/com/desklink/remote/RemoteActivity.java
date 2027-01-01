package com.desklink.remote;

import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.DownloadManager;
import android.content.ClipData;
import android.content.Context;
import android.content.Intent;
import android.net.Uri;
import android.os.Bundle;
import android.os.Environment;
import android.view.View;
import android.webkit.CookieManager;
import android.webkit.JavascriptInterface;
import android.webkit.URLUtil;
import android.webkit.ValueCallback;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.Button;
import android.widget.TextView;
import android.widget.Toast;

public final class RemoteActivity extends Activity {
    private static final int FILE_CHOOSER_REQUEST = 1001;

    private ServerPrefs prefs;
    private SecretStore secretStore;
    private WebView webView;
    private View loadingOverlay;
    private View errorOverlay;
    private TextView tvErrorDetail;
    private ValueCallback<Uri[]> fileCallback;
    private String currentUrl = "";
    private boolean pageFailed;
    private long lastBackPressMs;

    @SuppressLint("SetJavaScriptEnabled")
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        prefs = new ServerPrefs(this);
        secretStore = new SecretStore(this);

        currentUrl = getIntent().getStringExtra(ConnectActivity.EXTRA_TARGET_URL);
        if (currentUrl == null || currentUrl.isEmpty()) {
            openServerPicker();
            return;
        }

        setContentView(R.layout.activity_remote);
        webView = findViewById(R.id.web_view);
        loadingOverlay = findViewById(R.id.loading_overlay);
        errorOverlay = findViewById(R.id.error_overlay);
        tvErrorDetail = findViewById(R.id.tv_error_detail);

        Button btnRetry = findViewById(R.id.btn_err_retry);
        Button btnSwitch = findViewById(R.id.btn_err_switch);
        btnRetry.setOnClickListener(v -> reloadTarget());
        btnSwitch.setOnClickListener(v -> openServerPicker());

        WebSettings ws = webView.getSettings();
        ws.setJavaScriptEnabled(true);
        ws.setDomStorageEnabled(true);
        ws.setDatabaseEnabled(true);
        ws.setMediaPlaybackRequiresUserGesture(false);
        ws.setMixedContentMode(WebSettings.MIXED_CONTENT_COMPATIBILITY_MODE);
        ws.setCacheMode(WebSettings.LOAD_DEFAULT);
        ws.setUserAgentString(ws.getUserAgentString() + " DeskLinkApp/1.4.0");

        CookieManager cm = CookieManager.getInstance();
        cm.setAcceptCookie(true);
        cm.setAcceptThirdPartyCookies(webView, true);

        webView.addJavascriptInterface(new DeskLinkBridge(), "DeskLinkAndroid");
        webView.setBackgroundColor(0xFF070A10);

        webView.setWebViewClient(new WebViewClient() {
            @Override
            public void onPageFinished(WebView view, String url) {
                CookieManager.getInstance().flush();
                if (!pageFailed) {
                    hideLoadingOverlay();
                    String origin = ServerPrefs.normalizeOrigin(url);
                    if (!origin.isEmpty()) {
                        prefs.setLastUrl(origin);
                    }
                }
            }

            @Override
            public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
                if (request.isForMainFrame()) {
                    pageFailed = true;
                    showErrorOverlay("Не удалось открыть " + currentUrl + "\n" + error.getDescription());
                }
            }
        });

        webView.setWebChromeClient(new WebChromeClient() {
            @Override
            public boolean onShowFileChooser(
                    WebView view,
                    ValueCallback<Uri[]> filePathCallback,
                    FileChooserParams fileChooserParams) {
                if (fileCallback != null) fileCallback.onReceiveValue(null);
                fileCallback = filePathCallback;

                Intent intent = new Intent(Intent.ACTION_GET_CONTENT);
                intent.addCategory(Intent.CATEGORY_OPENABLE);
                intent.setType("*/*");
                intent.putExtra(Intent.EXTRA_ALLOW_MULTIPLE, true);
                try {
                    startActivityForResult(Intent.createChooser(intent, "Выберите файлы"), FILE_CHOOSER_REQUEST);
                    return true;
                } catch (Exception ex) {
                    fileCallback = null;
                    return false;
                }
            }
        });

        webView.setDownloadListener((url, userAgent, contentDisposition, mimeType, contentLength) -> {
            try {
                String fileName = URLUtil.guessFileName(url, contentDisposition, mimeType);
                DownloadManager.Request req = new DownloadManager.Request(Uri.parse(url));
                String cookie = CookieManager.getInstance().getCookie(url);
                if (cookie != null && !cookie.isEmpty()) req.addRequestHeader("Cookie", cookie);
                if (userAgent != null && !userAgent.isEmpty()) req.addRequestHeader("User-Agent", userAgent);
                req.setMimeType(mimeType);
                req.setTitle(fileName);
                req.setDescription("Загрузка файла с ПК");
                req.setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED);
                req.setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, fileName);

                DownloadManager dm = (DownloadManager) getSystemService(Context.DOWNLOAD_SERVICE);
                if (dm != null) {
                    dm.enqueue(req);
                    Toast.makeText(this, "Скачивание: " + fileName, Toast.LENGTH_SHORT).show();
                }
            } catch (Exception ex) {
                Toast.makeText(this, "Ошибка загрузки: " + ex.getMessage(), Toast.LENGTH_SHORT).show();
            }
        });

        reloadTarget();
        maybeCheckUpdateQuietly();
    }

    private void maybeCheckUpdateQuietly() {
        if (!AppUpdater.SELF_UPDATE_ENABLED) return;
        long now = System.currentTimeMillis();
        long sixHoursMs = 6L * 60L * 60L * 1000L;
        if (now - prefs.getLastUpdateCheckMs() < sixHoursMs) return;

        AppUpdater.checkLatest((ok, info, msg) -> {
            if (isFinishing() || isDestroyed()) return;
            prefs.setLastUpdateCheckMs(System.currentTimeMillis());
            if (ok && info != null && info.isNewer && !info.apkUrl.isEmpty()) {
                Toast.makeText(
                        this,
                        "Доступно обновление DeskLink " + info.tagName + " — нажмите «ПК» для установки",
                        Toast.LENGTH_LONG).show();
            }
        });
    }

    private void reloadTarget() {
        pageFailed = false;
        errorOverlay.setVisibility(View.GONE);
        loadingOverlay.setAlpha(1f);
        loadingOverlay.setVisibility(View.VISIBLE);
        webView.loadUrl(currentUrl);
    }

    private void hideLoadingOverlay() {
        if (loadingOverlay.getVisibility() != View.VISIBLE) return;
        loadingOverlay.animate()
                .alpha(0f)
                .setDuration(220)
                .withEndAction(() -> loadingOverlay.setVisibility(View.GONE))
                .start();
    }

    private void showErrorOverlay(String detail) {
        loadingOverlay.setVisibility(View.GONE);
        tvErrorDetail.setText(detail);
        errorOverlay.setVisibility(View.VISIBLE);
    }

    private void openServerPicker() {
        Intent intent = new Intent(this, ConnectActivity.class);
        intent.putExtra(ConnectActivity.EXTRA_SKIP_AUTO, true);
        startActivity(intent);
        finish();
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode != FILE_CHOOSER_REQUEST || fileCallback == null) return;

        Uri[] results = null;
        if (resultCode == RESULT_OK && data != null) {
            ClipData clip = data.getClipData();
            if (clip != null && clip.getItemCount() > 0) {
                results = new Uri[clip.getItemCount()];
                for (int i = 0; i < clip.getItemCount(); i++) {
                    results[i] = clip.getItemAt(i).getUri();
                }
            } else if (data.getData() != null) {
                results = new Uri[]{ data.getData() };
            }
        }
        fileCallback.onReceiveValue(results);
        fileCallback = null;
    }

    @Override
    public void onBackPressed() {
        if (errorOverlay != null && errorOverlay.getVisibility() == View.VISIBLE) {
            openServerPicker();
            return;
        }
        long now = System.currentTimeMillis();
        if (now - lastBackPressMs < 2000) {
            super.onBackPressed();
        } else {
            lastBackPressMs = now;
            Toast.makeText(this, "Нажмите «Назад» ещё раз для выхода", Toast.LENGTH_SHORT).show();
        }
    }

    @Override
    protected void onPause() {
        CookieManager.getInstance().flush();
        super.onPause();
    }

    @Override
    protected void onDestroy() {
        CookieManager.getInstance().flush();
        if (webView != null) {
            webView.destroy();
            webView = null;
        }
        super.onDestroy();
    }

    public final class DeskLinkBridge {
        @JavascriptInterface
        public void openServerPicker() {
            runOnUiThread(RemoteActivity.this::openServerPicker);
        }

        @JavascriptInterface
        public void saveTrustedToken(String machineId, String token) {
            secretStore.saveTrustedToken(machineId, token);
        }

        @JavascriptInterface
        public String getTrustedToken(String machineId) {
            return secretStore.getTrustedToken(machineId);
        }

        @JavascriptInterface
        public void clearTrustedToken(String machineId) {
            secretStore.clearTrustedToken(machineId);
        }

        @JavascriptInterface
        public void saveUnlockConfig(String machineId, String json) {
            secretStore.saveUnlockConfig(machineId, json);
        }

        @JavascriptInterface
        public String getUnlockConfig(String machineId) {
            return secretStore.getUnlockConfig(machineId);
        }

        @JavascriptInterface
        public void clearUnlockConfig(String machineId) {
            secretStore.clearUnlockConfig(machineId);
        }
    }
}
