package com.nexaremote.controller;

import android.app.Activity;
import android.os.Bundle;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.view.Gravity;
import android.widget.Button;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.security.KeyPairGenerator;
import java.security.KeyStore;
import java.security.MessageDigest;
import java.security.spec.ECGenParameterSpec;
import java.util.Locale;

public final class MainActivity extends Activity {
    private static final String KEY_ALIAS = "nexa.remote.controller.device";

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);
        showController();
    }

    private void showController() {
        int ink = 0xff20283a;
        int muted = 0xff778197;
        LinearLayout content = new LinearLayout(this);
        content.setOrientation(LinearLayout.VERTICAL);
        content.setPadding(dp(24), dp(36), dp(24), dp(24));
        content.setBackgroundColor(0xfff5f7fb);

        TextView heading = new TextView(this);
        heading.setText("Nexa Remote");
        heading.setTextColor(ink);
        heading.setTextSize(26);
        heading.setTypeface(null, android.graphics.Typeface.BOLD);
        content.addView(heading, matchWrap());

        TextView intro = new TextView(this);
        intro.setText("Controller Android · Tahap pengembangan");
        intro.setTextColor(muted);
        intro.setTextSize(14);
        intro.setPadding(0, dp(6), 0, dp(22));
        content.addView(intro, matchWrap());

        TextView warning = cardText(
                "Akses remote belum aktif. Login, server autentikasi, dan transport koneksi belum dikonfigurasi.",
                0xff795c25);
        warning.setBackgroundColor(0xfffff5df);
        content.addView(warning, cardLayout());

        TextView identityTitle = new TextView(this);
        identityTitle.setText("Identitas perangkat");
        identityTitle.setTextColor(ink);
        identityTitle.setTextSize(17);
        identityTitle.setTypeface(null, android.graphics.Typeface.BOLD);
        identityTitle.setPadding(0, dp(22), 0, dp(10));
        content.addView(identityTitle, matchWrap());

        TextView identityInfo = cardText(
                "Kunci privat dibuat lokal dan disimpan oleh Android Keystore. Kunci privat tidak diekspor.");
        content.addView(identityInfo, cardLayout());

        TextView fingerprint = cardText("Menyiapkan identitas perangkat…");
        fingerprint.setTextIsSelectable(true);
        fingerprint.setTypeface(android.graphics.Typeface.MONOSPACE);
        content.addView(fingerprint, cardLayout());
        try {
            fingerprint.setText("SHA-256 fingerprint\n" + getFingerprint());
        } catch (Exception exception) {
            fingerprint.setText("Identitas perangkat gagal dibuat: " + exception.getMessage());
            fingerprint.setTextColor(0xffb33e45);
        }

        Button signIn = new Button(this);
        signIn.setText("Login — server belum tersedia");
        signIn.setEnabled(false);
        content.addView(signIn, buttonLayout());

        Button request = new Button(this);
        request.setText("Minta koneksi — belum tersedia");
        request.setEnabled(false);
        content.addView(request, buttonLayout());

        TextView consentNote = new TextView(this);
        consentNote.setText("Sesi hanya dapat dimulai setelah pemilik komputer menyetujui permintaan di host.");
        consentNote.setTextColor(muted);
        consentNote.setTextSize(12);
        consentNote.setGravity(Gravity.CENTER_HORIZONTAL);
        consentNote.setPadding(0, dp(18), 0, 0);
        content.addView(consentNote, matchWrap());

        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.addView(content);
        setContentView(scroll);
    }

    private String getFingerprint() throws Exception {
        KeyStore keyStore = KeyStore.getInstance("AndroidKeyStore");
        keyStore.load(null);
        if (!keyStore.containsAlias(KEY_ALIAS)) {
            KeyPairGenerator generator = KeyPairGenerator.getInstance(
                    KeyProperties.KEY_ALGORITHM_EC, "AndroidKeyStore");
            generator.initialize(new KeyGenParameterSpec.Builder(
                    KEY_ALIAS,
                    KeyProperties.PURPOSE_SIGN | KeyProperties.PURPOSE_VERIFY)
                    .setAlgorithmParameterSpec(new ECGenParameterSpec("secp256r1"))
                    .setDigests(KeyProperties.DIGEST_SHA256)
                    .setUserAuthenticationRequired(false)
                    .build());
            generator.generateKeyPair();
            keyStore.load(null);
        }

        byte[] publicKey = keyStore.getCertificate(KEY_ALIAS).getPublicKey().getEncoded();
        byte[] digest = MessageDigest.getInstance("SHA-256").digest(publicKey);
        StringBuilder fingerprint = new StringBuilder(digest.length * 3 - 1);
        for (int index = 0; index < digest.length; index++) {
            if (index > 0) {
                fingerprint.append(':');
            }
            fingerprint.append(String.format(Locale.ROOT, "%02X", digest[index] & 0xff));
        }
        return fingerprint.toString();
    }

    private TextView cardText(String text) {
        return cardText(text, 0xff596579);
    }

    private TextView cardText(String text, int color) {
        TextView view = new TextView(this);
        view.setText(text);
        view.setTextColor(color);
        view.setTextSize(13);
        view.setPadding(dp(16), dp(14), dp(16), dp(14));
        view.setBackgroundColor(0xffffffff);
        return view;
    }

    private LinearLayout.LayoutParams matchWrap() {
        return new LinearLayout.LayoutParams(
                LinearLayout.LayoutParams.MATCH_PARENT,
                LinearLayout.LayoutParams.WRAP_CONTENT);
    }

    private LinearLayout.LayoutParams cardLayout() {
        LinearLayout.LayoutParams params = matchWrap();
        params.bottomMargin = dp(10);
        return params;
    }

    private LinearLayout.LayoutParams buttonLayout() {
        LinearLayout.LayoutParams params = matchWrap();
        params.topMargin = dp(12);
        return params;
    }

    private int dp(int value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }
}
