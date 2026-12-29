package com.desklink.remote;

import android.content.Context;
import android.content.SharedPreferences;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

public final class SecretStore {
    private static final String PREF_NAME = "desklink_secrets";
    private static final String KEY_ALIAS = "desklink_aes_key";
    private static final String KEYSTORE_PROVIDER = "AndroidKeyStore";
    private static final String TRANSFORMATION = "AES/GCM/NoPadding";
    private static final int GCM_TAG_BITS = 128;

    private final SharedPreferences prefs;

    public SecretStore(Context context) {
        prefs = context.getSharedPreferences(PREF_NAME, Context.MODE_PRIVATE);
    }

    public void saveTrustedToken(String machineId, String token) {
        if (isEmpty(machineId) || isEmpty(token)) return;
        putEncrypted("trusted_token_" + safeKey(machineId), token);
    }

    public String getTrustedToken(String machineId) {
        if (isEmpty(machineId)) return "";
        return getDecrypted("trusted_token_" + safeKey(machineId));
    }

    public void clearTrustedToken(String machineId) {
        if (isEmpty(machineId)) return;
        prefs.edit().remove("trusted_token_" + safeKey(machineId)).apply();
    }

    public void saveUnlockConfig(String machineId, String json) {
        if (isEmpty(machineId) || isEmpty(json)) return;
        putEncrypted("unlock_cfg_" + safeKey(machineId), json);
    }

    public String getUnlockConfig(String machineId) {
        if (isEmpty(machineId)) return "";
        return getDecrypted("unlock_cfg_" + safeKey(machineId));
    }

    public void clearUnlockConfig(String machineId) {
        if (isEmpty(machineId)) return;
        prefs.edit().remove("unlock_cfg_" + safeKey(machineId)).apply();
    }

    private void putEncrypted(String key, String plaintext) {
        try {
            SecretKey secretKey = getOrCreateKey();
            Cipher cipher = Cipher.getInstance(TRANSFORMATION);
            cipher.init(Cipher.ENCRYPT_MODE, secretKey);
            byte[] iv = cipher.getIV();
            byte[] ct = cipher.doFinal(plaintext.getBytes(StandardCharsets.UTF_8));
            String encoded = "v1:"
                    + Base64.encodeToString(iv, Base64.NO_WRAP)
                    + ":"
                    + Base64.encodeToString(ct, Base64.NO_WRAP);
            prefs.edit().putString(key, encoded).apply();
        } catch (Exception ignored) {
            // Fallback for devices with broken Keystore implementations.
            String encoded = "b64:" + Base64.encodeToString(
                    plaintext.getBytes(StandardCharsets.UTF_8), Base64.NO_WRAP);
            prefs.edit().putString(key, encoded).apply();
        }
    }

    private String getDecrypted(String key) {
        String raw = prefs.getString(key, "");
        if (raw == null || raw.isEmpty()) return "";

        try {
            if (raw.startsWith("v1:")) {
                String[] parts = raw.split(":", 3);
                if (parts.length != 3) return "";
                byte[] iv = Base64.decode(parts[1], Base64.NO_WRAP);
                byte[] ct = Base64.decode(parts[2], Base64.NO_WRAP);
                SecretKey secretKey = getOrCreateKey();
                Cipher cipher = Cipher.getInstance(TRANSFORMATION);
                cipher.init(Cipher.DECRYPT_MODE, secretKey, new GCMParameterSpec(GCM_TAG_BITS, iv));
                return new String(cipher.doFinal(ct), StandardCharsets.UTF_8);
            }
            if (raw.startsWith("b64:")) {
                byte[] data = Base64.decode(raw.substring(4), Base64.NO_WRAP);
                return new String(data, StandardCharsets.UTF_8);
            }
        } catch (Exception ignored) {
            return "";
        }
        return "";
    }

    private static SecretKey getOrCreateKey() throws Exception {
        KeyStore ks = KeyStore.getInstance(KEYSTORE_PROVIDER);
        ks.load(null);
        if (ks.containsAlias(KEY_ALIAS)) {
            KeyStore.Entry entry = ks.getEntry(KEY_ALIAS, null);
            if (entry instanceof KeyStore.SecretKeyEntry) {
                return ((KeyStore.SecretKeyEntry) entry).getSecretKey();
            }
        }

        KeyGenerator gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, KEYSTORE_PROVIDER);
        gen.init(new KeyGenParameterSpec.Builder(
                KEY_ALIAS,
                KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
                .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
                .setKeySize(256)
                .build());
        return gen.generateKey();
    }

    private static String safeKey(String machineId) {
        return machineId.trim().toLowerCase().replaceAll("[^a-z0-9_-]", "");
    }

    private static boolean isEmpty(String s) {
        return s == null || s.trim().isEmpty();
    }
}
