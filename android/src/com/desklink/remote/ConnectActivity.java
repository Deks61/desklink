package com.desklink.remote;

import android.animation.ObjectAnimator;
import android.animation.ValueAnimator;
import android.app.Activity;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.Context;
import android.content.Intent;
import android.graphics.Typeface;
import android.os.Bundle;
import android.util.TypedValue;
import android.view.Gravity;
import android.view.View;
import android.view.inputmethod.EditorInfo;
import android.widget.Button;
import android.widget.CheckBox;
import android.widget.EditText;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;
import java.util.List;

public final class ConnectActivity extends Activity {
    public static final String EXTRA_SKIP_AUTO = "skip_auto";
    public static final String EXTRA_TARGET_URL = "target_url";
    public static final String EXTRA_TARGET_NAME = "target_name";

    private ServerPrefs prefs;
    private View scanDot;
    private TextView tvScanStatus;
    private LinearLayout llDiscovered;
    private LinearLayout llSaved;
    private EditText etUrl;
    private CheckBox cbAuto;
    private ObjectAnimator dotPulse;

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        prefs = new ServerPrefs(this);

        boolean skipAuto = getIntent().getBooleanExtra(EXTRA_SKIP_AUTO, false);
        String sharedUrl = handleIncomingShare(getIntent());
        if (!sharedUrl.isEmpty()) {
            openRemote(sharedUrl, "");
            return;
        }

        String lastUrl = prefs.getLastUrl();
        if (!skipAuto && prefs.isAutoConnect() && !lastUrl.isEmpty()) {
            openRemote(lastUrl, "");
            return;
        }

        setContentView(R.layout.activity_connect);

        scanDot = findViewById(R.id.scan_dot);
        tvScanStatus = findViewById(R.id.tv_scan_status);
        llDiscovered = findViewById(R.id.ll_discovered);
        llSaved = findViewById(R.id.ll_saved);
        etUrl = findViewById(R.id.et_url);
        cbAuto = findViewById(R.id.cb_auto_connect);
        Button btnRescan = findViewById(R.id.btn_rescan);
        Button btnPaste = findViewById(R.id.btn_paste);
        Button btnConnect = findViewById(R.id.btn_connect);

        if (!lastUrl.isEmpty()) etUrl.setText(lastUrl);

        cbAuto.setChecked(prefs.isAutoConnect());
        cbAuto.setOnCheckedChangeListener((buttonView, isChecked) -> prefs.setAutoConnect(isChecked));

        btnRescan.setOnClickListener(v -> startLanScan());
        btnConnect.setOnClickListener(v -> connectFromInput());
        btnPaste.setOnClickListener(v -> pasteAndConnect());

        etUrl.setOnEditorActionListener((v, actionId, event) -> {
            if (actionId == EditorInfo.IME_ACTION_GO) {
                connectFromInput();
                return true;
            }
            return false;
        });

        animateCardIn(findViewById(R.id.card_discovery), 0);
        animateCardIn(findViewById(R.id.card_manual), 70);
        animateCardIn(findViewById(R.id.card_saved), 140);

        dotPulse = ObjectAnimator.ofFloat(scanDot, "alpha", 1f, 0.25f);
        dotPulse.setDuration(750);
        dotPulse.setRepeatMode(ValueAnimator.REVERSE);
        dotPulse.setRepeatCount(ValueAnimator.INFINITE);

        renderSavedServers();
        startLanScan();
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        setIntent(intent);
        String sharedUrl = handleIncomingShare(intent);
        if (!sharedUrl.isEmpty()) {
            openRemote(sharedUrl, "");
        }
    }

    private String handleIncomingShare(Intent intent) {
        if (intent == null) return "";
        if (!Intent.ACTION_SEND.equals(intent.getAction())) return "";
        String text = intent.getStringExtra(Intent.EXTRA_TEXT);
        if (text == null || text.trim().isEmpty()) return "";
        String extracted = ServerPrefs.extractFirstUrl(text);
        return ServerPrefs.normalizeUrl(extracted);
    }

    @Override
    protected void onDestroy() {
        if (dotPulse != null) dotPulse.cancel();
        super.onDestroy();
    }

    private void animateCardIn(View v, long delayMs) {
        v.setAlpha(0f);
        v.setTranslationY(dp(18));
        v.animate()
                .alpha(1f)
                .translationY(0f)
                .setStartDelay(delayMs)
                .setDuration(300)
                .start();
    }

    private void startLanScan() {
        tvScanStatus.setText("Ищу ПК с запущенным DeskLink в Wi-Fi...");
        llDiscovered.removeAllViews();
        if (dotPulse != null && !dotPulse.isRunning()) dotPulse.start();

        LanScanner.scan(found -> {
            if (isFinishing() || isDestroyed()) return;
            if (dotPulse != null) dotPulse.cancel();
            scanDot.setAlpha(found.isEmpty() ? 0.45f : 1f);
            llDiscovered.removeAllViews();

            if (found.isEmpty()) {
                tvScanStatus.setText("ПК в Wi-Fi не найден. Введите адрес вручную или разрешите порт в Firewall на ПК.");
                return;
            }

            tvScanStatus.setText("Найдено в сети: " + found.size());
            for (LanScanner.DiscoveredPc pc : found) {
                LinearLayout row = buildServerRow(pc.name, pc.url, false,
                        () -> openRemote(pc.url, pc.name), null);
                llDiscovered.addView(row);
            }
        });
    }

    private void renderSavedServers() {
        llSaved.removeAllViews();
        List<ServerPrefs.SavedServer> saved = prefs.getSavedServers();
        if (saved.isEmpty()) {
            TextView empty = new TextView(this);
            empty.setText("Пока пусто — подключённые ПК появятся здесь автоматически.");
            empty.setTextColor(0xFF7D8FA8);
            empty.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12.5f);
            llSaved.addView(empty);
            return;
        }

        for (ServerPrefs.SavedServer s : saved) {
            LinearLayout row = buildServerRow(s.name, s.url, true,
                    () -> openRemote(s.url, s.name),
                    () -> {
                        prefs.removeSavedServer(s.url);
                        renderSavedServers();
                    });
            llSaved.addView(row);
        }
    }

    private LinearLayout buildServerRow(
            String title,
            String subtitle,
            boolean showDelete,
            Runnable onClick,
            Runnable onDelete) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);
        row.setBackgroundResource(R.drawable.bg_item);
        int padH = dp(14);
        int padV = dp(11);
        row.setPadding(padH, padV, padH, padV);

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(8);
        row.setLayoutParams(lp);
        row.setOnClickListener(v -> onClick.run());

        LinearLayout texts = new LinearLayout(this);
        texts.setOrientation(LinearLayout.VERTICAL);
        texts.setLayoutParams(new LinearLayout.LayoutParams(0, LinearLayout.LayoutParams.WRAP_CONTENT, 1f));

        TextView tvTitle = new TextView(this);
        tvTitle.setText(title);
        tvTitle.setTextColor(0xFFEEF2F8);
        tvTitle.setTextSize(TypedValue.COMPLEX_UNIT_SP, 14.5f);
        tvTitle.setTypeface(null, Typeface.BOLD);

        TextView tvSub = new TextView(this);
        tvSub.setText(subtitle);
        tvSub.setTextColor(0xFF8C9BB5);
        tvSub.setTextSize(TypedValue.COMPLEX_UNIT_SP, 12f);

        texts.addView(tvTitle);
        texts.addView(tvSub);
        row.addView(texts);

        if (showDelete && onDelete != null) {
            TextView del = new TextView(this);
            del.setText("×");
            del.setTextColor(0xFFEF476F);
            del.setTextSize(TypedValue.COMPLEX_UNIT_SP, 22f);
            del.setPadding(dp(12), dp(2), dp(4), dp(2));
            del.setOnClickListener(v -> onDelete.run());
            row.addView(del);
        } else {
            TextView arrow = new TextView(this);
            arrow.setText("→");
            arrow.setTextColor(0xFF38D9A9);
            arrow.setTextSize(TypedValue.COMPLEX_UNIT_SP, 18f);
            row.addView(arrow);
        }

        return row;
    }

    private void connectFromInput() {
        String normalized = ServerPrefs.normalizeUrl(etUrl.getText().toString());
        if (normalized.isEmpty()) {
            Toast.makeText(this, "Введите корректный адрес (например 192.168.1.50:8765)", Toast.LENGTH_SHORT).show();
            return;
        }
        openRemote(normalized, "");
    }

    private void pasteAndConnect() {
        ClipboardManager cm = (ClipboardManager) getSystemService(Context.CLIPBOARD_SERVICE);
        if (cm == null || !cm.hasPrimaryClip()) {
            Toast.makeText(this, "Буфер обмена пуст", Toast.LENGTH_SHORT).show();
            return;
        }
        ClipData data = cm.getPrimaryClip();
        if (data == null || data.getItemCount() == 0 || data.getItemAt(0).getText() == null) {
            Toast.makeText(this, "В буфере нет ссылки", Toast.LENGTH_SHORT).show();
            return;
        }
        String text = ServerPrefs.extractFirstUrl(data.getItemAt(0).getText().toString());
        etUrl.setText(text);
        connectFromInput();
    }

    private void openRemote(String url, String name) {
        String origin = ServerPrefs.normalizeOrigin(url);
        if (!origin.isEmpty()) {
            prefs.setLastUrl(origin);
            prefs.addSavedServer(name, origin);
        }
        Intent intent = new Intent(this, RemoteActivity.class);
        intent.putExtra(EXTRA_TARGET_URL, url);
        intent.putExtra(EXTRA_TARGET_NAME, name);
        startActivity(intent);
        finish();
    }

    private int dp(int value) {
        return Math.round(TypedValue.applyDimension(
                TypedValue.COMPLEX_UNIT_DIP, value, getResources().getDisplayMetrics()));
    }
}
