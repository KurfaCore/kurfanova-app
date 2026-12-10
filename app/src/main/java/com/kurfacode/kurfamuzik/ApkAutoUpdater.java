package com.kurfacode.kurfamuzik;

import android.app.Activity;
import android.app.AlertDialog;
import android.app.DownloadManager;
import android.content.ContentResolver;
import android.content.ContentValues;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.net.Uri;
import android.os.Build;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.provider.MediaStore;
import android.provider.Settings;
import android.webkit.WebView;
import android.widget.Toast;

import androidx.core.content.FileProvider;

import org.json.JSONObject;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.security.MessageDigest;
import java.util.Locale;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;

import okhttp3.Interceptor;
import okhttp3.OkHttpClient;
import okhttp3.Request;
import okhttp3.Response;
import okhttp3.ResponseBody;

/**
 * Silent-first GitHub Release APK updater with automatic public Downloads export
 * so signature-mismatched installs never trap startup and always support manual one-tap reinstall.
 */
public final class ApkAutoUpdater {

    private static final String MANIFEST_URL =
            "https://github.com/KurfaCore/kurfanova-app/releases/latest/download/apk-update.json";

    /**
     * Hard caps so a corrupt or hostile manifest can never drive unbounded I/O:
     * update manifests are tiny JSON documents and APK payloads stay well below this.
     */
    private static final long MAX_MANIFEST_BYTES = 262144L;
    private static final long MAX_APK_BYTES = 200L * 1024L * 1024L;
    private static final long MIN_APK_BYTES = 1024L * 1024L;

    /**
     * Fail-closed transport guard: every network request (including each redirect hop)
     * must stay on an HTTPS GitHub release host. Anything else aborts the call.
     */
    private static Interceptor trustedHostInterceptor() {
        return chain -> {
            okhttp3.Request request = chain.request();
            if (!isTrustedReleaseUrl(request.url().toString())) {
                throw new IOException("Untrusted update host");
            }
            return chain.proceed(request);
        };
    }

    /** Short-lived manifest fetch: bounded total time and tiny payload. */
    private static final OkHttpClient UPDATE_CLIENT = new OkHttpClient.Builder()
            .connectTimeout(8, TimeUnit.SECONDS)
            .readTimeout(10, TimeUnit.SECONDS)
            .writeTimeout(10, TimeUnit.SECONDS)
            .callTimeout(15, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .addNetworkInterceptor(trustedHostInterceptor())
            .build();

    /**
     * APK download: same host guard, but a longer overall deadline than the manifest
     * client so a large APK on a slow connection can finish. Downloads are still
     * bounded by the manifest-declared size and {@link #MAX_APK_BYTES}.
     */
    private static final OkHttpClient APK_CLIENT = new OkHttpClient.Builder()
            .connectTimeout(15, TimeUnit.SECONDS)
            .readTimeout(30, TimeUnit.SECONDS)
            .writeTimeout(15, TimeUnit.SECONDS)
            .callTimeout(300, TimeUnit.SECONDS)
            .followRedirects(true)
            .followSslRedirects(true)
            .addNetworkInterceptor(trustedHostInterceptor())
            .build();

    private static final AtomicBoolean INTERACTIVE_LOCK = new AtomicBoolean(false);
    private static final AtomicBoolean STARTUP_CHECK_DONE = new AtomicBoolean(false);
    private static volatile File stagedApkFile = null;
    private static volatile String stagedVersionName = null;
    private static volatile boolean pendingInstallAfterPermission = false;

    private ApkAutoUpdater() {}

    /** Silent startup check: runs strictly once per app launch after WebView boots without leaking RAM or threads. */
    public static void checkInBackground(Activity activity, ExecutorService executor, WebView webView) {
        if (!STARTUP_CHECK_DONE.compareAndSet(false, true)) return;
        new Handler(Looper.getMainLooper()).postDelayed(() -> runUpdateCheck(activity, executor, webView, false), 3500L);
    }

    private static volatile long lastResumeCheckAtMs = System.currentTimeMillis();

    /** Throttled silent re-check on resume: a process that stays resident for
     *  days must still eventually learn about a new release (the startup-only
     *  check meant long-lived installs never saw updates). */
    public static void checkOnResume(Activity activity, ExecutorService executor, WebView webView) {
        long now = System.currentTimeMillis();
        if (now - lastResumeCheckAtMs < 60L * 60L * 1000L) return;
        lastResumeCheckAtMs = now;
        try {
            runUpdateCheck(activity, executor, webView, false);
        } catch (Throwable ignored) {}
    }

    /** Manual check from Ayarlar -> Güncelleme Denetle: downloads APK, exports to İndirilenler, prompts cleanly. */
    public static void checkInteractive(Activity activity, ExecutorService executor, WebView webView) {
        if (!INTERACTIVE_LOCK.compareAndSet(false, true)) {
            if (activity != null && !activity.isFinishing()) {
                activity.runOnUiThread(() -> Toast.makeText(activity, "Güncelleme denetimi zaten sürüyor...", Toast.LENGTH_SHORT).show());
            }
            return;
        }
        runUpdateCheck(activity, executor, webView, true);
    }

    private static void runUpdateCheck(Activity activity, ExecutorService executor, WebView webView, boolean interactive) {
        if (activity == null || executor == null || executor.isShutdown()) {
            if (interactive) INTERACTIVE_LOCK.set(false);
            return;
        }

        try {
            executor.execute(() -> {
            try {
                if (interactive) {
                    activity.runOnUiThread(() -> Toast.makeText(activity, "Güncelleme kontrol ediliyor...", Toast.LENGTH_SHORT).show());
                }

                String manifestUrl = MANIFEST_URL + "?t=" + (System.currentTimeMillis() / 1000L);
                Request req = new Request.Builder()
                        .url(manifestUrl)
                        .header("Accept", "application/json")
                        .build();

                JSONObject manifest;
                try (Response resp = UPDATE_CLIENT.newCall(req).execute()) {
                    if (!resp.isSuccessful() || resp.body() == null) {
                        if (interactive) {
                            activity.runOnUiThread(() -> Toast.makeText(activity, "Güncelleme sunucusuna ulaşılamadı.", Toast.LENGTH_SHORT).show());
                        }
                        return;
                    }
                    String manifestText = readBoundedString(resp.body(), MAX_MANIFEST_BYTES);
                    if (manifestText == null) {
                        if (interactive) {
                            activity.runOnUiThread(() -> Toast.makeText(activity, "Güncelleme doğrulanamadı.", Toast.LENGTH_SHORT).show());
                        }
                        return;
                    }
                    manifest = new JSONObject(manifestText);
                }

                int latestCode = manifest.optInt("versionCode", 0);
                String latestName = manifest.optString("versionName", "");
                String apkUrl = manifest.optString("url", "");
                String expectedSha256 = manifest.optString("sha256", "").trim();
                long expectedSize = manifest.optLong("size", 0L);

                if (latestCode <= 0 || !isTrustedReleaseUrl(apkUrl)) {
                    return;
                }

                // Fail closed: an update may only proceed when the manifest carries a
                // well-formed SHA-256 and a plausible byte size. A bare URL or a missing
                // hash/size must never be treated as implicitly verified.
                if (!isValidSha256(expectedSha256) || expectedSize < MIN_APK_BYTES || expectedSize > MAX_APK_BYTES) {
                    if (interactive) {
                        activity.runOnUiThread(() -> Toast.makeText(activity, "Güncelleme doğrulanamadı.", Toast.LENGTH_SHORT).show());
                    }
                    return;
                }

                long currentCode = getCurrentVersionCode(activity);
                if (latestCode <= currentCode) {
                    notifyWebStatus(webView, "Güncel sürümdesiniz (v" + (latestName.isEmpty() ? currentCode : latestName) + ")", false);
                    if (interactive) {
                        activity.runOnUiThread(() -> Toast.makeText(activity, "Uygulamanız zaten en güncel sürümde.", Toast.LENGTH_SHORT).show());
                    }
                    return;
                }

                notifyWebStatus(webView, "Yeni sürüm mevcut: v" + latestName + " (İndirmek için tıklayın)", !interactive);

                if (!interactive) {
                    // Never ambush user with a startup AlertDialog; let Settings button handle download & install cleanly.
                    return;
                }

                activity.runOnUiThread(() -> Toast.makeText(activity, "Kurfanova v" + latestName + " indiriliyor...", Toast.LENGTH_SHORT).show());

                File updateDir = new File(activity.getCacheDir(), "updates");
                if (!updateDir.exists()) {
                    //noinspection ResultOfMethodCallIgnored
                    updateDir.mkdirs();
                }
                String safeFileName = "KurfanovaMuzik-v" + latestName.replaceAll("[^A-Za-z0-9._-]", "") + ".apk";
                File targetApk = new File(updateDir, safeFileName);
                File tempApk = new File(updateDir, "kurfanova-update.tmp");

                if (!verifyApkFile(targetApk, expectedSha256, expectedSize)) {
                    Request apkReq = new Request.Builder().url(apkUrl).build();
                    try (Response apkResp = APK_CLIENT.newCall(apkReq).execute()) {
                        if (!apkResp.isSuccessful() || apkResp.body() == null) {
                            activity.runOnUiThread(() -> Toast.makeText(activity, "APK indirilemedi.", Toast.LENGTH_SHORT).show());
                            return;
                        }
                        ResponseBody body = apkResp.body();
                        long totalBytes = body.contentLength();
                        // A declared Content-Length that contradicts the manifest size
                        // means we are not receiving the expected artifact: abort.
                        if (totalBytes > 0L && totalBytes != expectedSize) {
                            activity.runOnUiThread(() -> Toast.makeText(activity, "İndirilen paket doğrulanamadı.", Toast.LENGTH_SHORT).show());
                            return;
                        }
                        long downloadedBytes = 0L;
                        long lastNotifyMs = 0L;
                        boolean overflow = false;
                        try (InputStream is = body.byteStream();
                             FileOutputStream fos = new FileOutputStream(tempApk)) {
                            byte[] buf = new byte[16384];
                            int read;
                            while ((read = is.read(buf)) != -1) {
                                downloadedBytes += read;
                                if (downloadedBytes > expectedSize || downloadedBytes > MAX_APK_BYTES) {
                                    overflow = true;
                                    break;
                                }
                                fos.write(buf, 0, read);
                                long nowMs = System.currentTimeMillis();
                                if (nowMs - lastNotifyMs >= 450L) {
                                    lastNotifyMs = nowMs;
                                    if (totalBytes > 0L) {
                                        int pct = (int) Math.min(99L, Math.max(1L, (downloadedBytes * 100L) / totalBytes));
                                        notifyWebStatus(webView, "İndiriliyor (v" + latestName + "): %" + pct, false);
                                    } else {
                                        notifyWebStatus(webView, "İndiriliyor (v" + latestName + "): " + (downloadedBytes / (1024L * 1024L)) + " MB", false);
                                    }
                                }
                            }
                            fos.flush();
                        }
                        if (overflow) {
                            //noinspection ResultOfMethodCallIgnored
                            tempApk.delete();
                            activity.runOnUiThread(() -> Toast.makeText(activity, "İndirilen paket doğrulanamadı.", Toast.LENGTH_SHORT).show());
                            return;
                        }
                    }

                    if (!verifyApkFile(tempApk, expectedSha256, expectedSize)) {
                        //noinspection ResultOfMethodCallIgnored
                        tempApk.delete();
                        activity.runOnUiThread(() -> Toast.makeText(activity, "İndirilen paket doğrulanamadı.", Toast.LENGTH_SHORT).show());
                        return;
                    }
                    if (targetApk.exists()) {
                        //noinspection ResultOfMethodCallIgnored
                        targetApk.delete();
                    }
                    if (!tempApk.renameTo(targetApk)) {
                        //noinspection ResultOfMethodCallIgnored
                        tempApk.delete();
                        return;
                    }
                }

                // Always export verified APK directly to public İndirilenler root so 1-tap manual/uninstall flow finds it immediately
                exportApkToPublicDownloads(activity, targetApk, safeFileName);
                notifyWebStatus(webView, "İndirildi (v" + latestName + ") — Kuruluma hazır", false);

                stagedApkFile = targetApk;
                stagedVersionName = latestName.isEmpty() ? String.valueOf(latestCode) : latestName;
                showManualFriendlyUpdatePrompt(activity, stagedVersionName, targetApk, safeFileName);
            } catch (Throwable ignored) {
                if (interactive) {
                    activity.runOnUiThread(() -> Toast.makeText(activity, "Güncelleme denetlenemedi.", Toast.LENGTH_SHORT).show());
                }
            } finally {
                if (interactive) INTERACTIVE_LOCK.set(false);
            }
            });
        } catch (RejectedExecutionException rejected) {
            if (interactive) {
                INTERACTIVE_LOCK.set(false);
                activity.runOnUiThread(() -> Toast.makeText(activity, "Güncelleme denetlenemedi.", Toast.LENGTH_SHORT).show());
            } else {
                STARTUP_CHECK_DONE.set(false);
            }
        }
    }

    public static void resumePendingInstallIfPermitted(Activity activity) {
        if (!pendingInstallAfterPermission || activity == null || stagedApkFile == null || !stagedApkFile.exists()) {
            return;
        }
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !activity.getPackageManager().canRequestPackageInstalls()) {
            return;
        }
        pendingInstallAfterPermission = false;
        launchPackageInstaller(activity, stagedApkFile);
    }

    private static void showManualFriendlyUpdatePrompt(Activity activity, String versionName, File apkFile, String publicFileName) {
        if (activity == null || activity.isFinishing() || activity.isDestroyed()) return;
        final boolean sameSignature = hasMatchingPackageSignature(activity, apkFile);
        activity.runOnUiThread(() -> {
            if (activity.isFinishing() || activity.isDestroyed()) return;
            try {
                if (sameSignature) {
                    new AlertDialog.Builder(activity)
                            .setTitle("Kurfanova v" + versionName + " Hazır")
                            .setMessage("Yeni sürüm doğrulandı. Mevcut verileriniz korunarak doğrudan güncellenecek.\n\nYedek kopya: İndirilenler/" + publicFileName)
                            .setPositiveButton("Güncelle", (dialog, which) -> installApk(activity, apkFile))
                            .setNeutralButton("İndirilenleri Aç", (dialog, which) -> openDownloadsFolder(activity))
                            .setNegativeButton("Sonra", null)
                            .show();
                } else {
                    new AlertDialog.Builder(activity)
                            .setTitle("Kaldırıp Güncelle (v" + versionName + ")")
                            .setMessage(
                                    "Yeni sürüm indirildi ve İndirilenler klasörüne kaydedildi:\n"
                                    + publicFileName + "\n\n"
                                    + "Mevcut sürüm eski imza taşıdığı için kaldırma işlemi gerekir. 'Kaldır ve Güncelle'ye dokunduğunuzda önce İndirilenler açılır, ardından mevcut sürüm kaldırılır; açılan listedeki " + publicFileName + " dosyasına dokunup kurulumu tamamlayın.\n\n"
                                    + "(Bu kurulumdan sonraki tüm güncellemeler kaldırma gerektirmeden tek dokunuşla kurulacaktır.)"
                            )
                            .setPositiveButton("Kaldır ve Güncelle", (dialog, which) -> uninstallAndContinueToDownloads(activity, publicFileName))
                            .setNeutralButton("İndirilenleri Aç", (dialog, which) -> openDownloadsFolder(activity))
                            .setNegativeButton("Kapat", null)
                            .show();
                }
            } catch (Throwable ignored) {}
        });
    }

    private static void uninstallAndContinueToDownloads(Activity activity, String publicFileName) {
        if (activity == null) return;
        try {
            Toast.makeText(
                    activity,
                    "Kaldırdıktan sonra açılan İndirilenler listesinden " + publicFileName + " dosyasına dokunun.",
                    Toast.LENGTH_LONG
            ).show();
            openDownloadsFolder(activity);
            new Handler(Looper.getMainLooper()).postDelayed(() -> requestUninstallCurrentApp(activity), 350L);
        } catch (Throwable ignored) {
            requestUninstallCurrentApp(activity);
        }
    }

    private static void requestUninstallCurrentApp(Activity activity) {
        if (activity == null) return;
        try {
            Intent del = new Intent(Intent.ACTION_DELETE, Uri.parse("package:" + activity.getPackageName()));
            del.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            activity.startActivity(del);
        } catch (Throwable t) {
            Toast.makeText(activity, "Ayarlar > Uygulamalar bölümünden mevcut sürümü kaldırıp İndirilenler'deki APK'yı açın.", Toast.LENGTH_LONG).show();
        }
    }

    @SuppressWarnings("deprecation")
    private static boolean hasMatchingPackageSignature(Activity activity, File apkFile) {
        if (activity == null || apkFile == null || !apkFile.exists()) return false;
        try {
            PackageManager pm = activity.getPackageManager();
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                PackageInfo installed = pm.getPackageInfo(activity.getPackageName(), PackageManager.GET_SIGNING_CERTIFICATES);
                PackageInfo archive = pm.getPackageArchiveInfo(apkFile.getAbsolutePath(), PackageManager.GET_SIGNING_CERTIFICATES);
                if (installed == null || archive == null || installed.signingInfo == null || archive.signingInfo == null) {
                    return false;
                }
                android.content.pm.Signature[] curSigs = installed.signingInfo.getApkContentsSigners();
                android.content.pm.Signature[] newSigs = archive.signingInfo.getApkContentsSigners();
                if (curSigs == null || newSigs == null || curSigs.length == 0 || newSigs.length == 0) return false;
                return java.util.Arrays.equals(curSigs[0].toByteArray(), newSigs[0].toByteArray());
            } else {
                PackageInfo installed = pm.getPackageInfo(activity.getPackageName(), PackageManager.GET_SIGNATURES);
                PackageInfo archive = pm.getPackageArchiveInfo(apkFile.getAbsolutePath(), PackageManager.GET_SIGNATURES);
                if (installed == null || archive == null || installed.signatures == null || archive.signatures == null
                        || installed.signatures.length == 0 || archive.signatures.length == 0) {
                    return false;
                }
                return java.util.Arrays.equals(installed.signatures[0].toByteArray(), archive.signatures[0].toByteArray());
            }
        } catch (Throwable ignored) {
            return false;
        }
    }

    private static void exportApkToPublicDownloads(Activity activity, File sourceApk, String displayName) {
        if (activity == null || sourceApk == null || !sourceApk.exists()) return;
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
                ContentResolver resolver = activity.getContentResolver();
                try {
                    resolver.delete(
                            MediaStore.Downloads.EXTERNAL_CONTENT_URI,
                            MediaStore.Downloads.DISPLAY_NAME + "=?",
                            new String[]{displayName}
                    );
                } catch (Throwable ignored) {}

                ContentValues values = new ContentValues();
                values.put(MediaStore.Downloads.DISPLAY_NAME, displayName);
                values.put(MediaStore.Downloads.MIME_TYPE, "application/vnd.android.package-archive");
                values.put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS);
                Uri uri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
                if (uri != null) {
                    try (InputStream is = new FileInputStream(sourceApk);
                         OutputStream os = resolver.openOutputStream(uri, "w")) {
                        if (os != null) {
                            byte[] buf = new byte[16384];
                            int n;
                            while ((n = is.read(buf)) != -1) {
                                os.write(buf, 0, n);
                            }
                        }
                    }
                }
            } else {
                File dir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
                if (dir != null) {
                    File out = new File(dir, displayName);
                    try (InputStream is = new FileInputStream(sourceApk);
                         OutputStream os = new FileOutputStream(out)) {
                        byte[] buf = new byte[16384];
                        int n;
                        while ((n = is.read(buf)) != -1) {
                            os.write(buf, 0, n);
                        }
                    }
                }
            }
        } catch (Throwable ignored) {}
    }

    private static void openDownloadsFolder(Activity activity) {
        try {
            Intent dlIntent = new Intent(DownloadManager.ACTION_VIEW_DOWNLOADS);
            dlIntent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            activity.startActivity(dlIntent);
        } catch (Throwable t) {
            try {
                Intent filesIntent = new Intent(Intent.ACTION_VIEW);
                filesIntent.setDataAndType(Uri.parse("content://com.android.externalstorage.documents/root/downloads"), "vnd.android.document/root");
                filesIntent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                activity.startActivity(filesIntent);
            } catch (Throwable ignored) {
                Toast.makeText(activity, "Dosya Yöneticisi > İndirilenler klasörünü açın.", Toast.LENGTH_LONG).show();
            }
        }
    }

    private static void notifyWebStatus(WebView webView, String msg, boolean notifyToast) {
        if (webView == null) return;
        String safeMsg = msg.replace("\\", "\\\\").replace("'", "\\'").replace("\n", " ");
        webView.post(() -> {
            try {
                webView.evaluateJavascript(
                        "if(typeof window.kurfaOnAndroidUpdateEvent==='function'){window.kurfaOnAndroidUpdateEvent('"
                        + safeMsg + "'," + notifyToast + ");}",
                        null
                );
            } catch (Throwable ignored) {}
        });
    }

    private static void installApk(Activity activity, File apkFile) {
        if (activity == null || apkFile == null || !apkFile.exists()) return;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !activity.getPackageManager().canRequestPackageInstalls()) {
            pendingInstallAfterPermission = true;
            try {
                Intent permIntent = new Intent(
                        Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                        Uri.parse("package:" + activity.getPackageName())
                );
                activity.startActivity(permIntent);
            } catch (Throwable t) {
                pendingInstallAfterPermission = false;
            }
            return;
        }
        launchPackageInstaller(activity, apkFile);
    }

    private static void launchPackageInstaller(Activity activity, File apkFile) {
        try {
            Uri apkUri = FileProvider.getUriForFile(
                    activity,
                    activity.getPackageName() + ".fileprovider",
                    apkFile
            );
            Intent installIntent = new Intent(Intent.ACTION_VIEW);
            installIntent.setDataAndType(apkUri, "application/vnd.android.package-archive");
            installIntent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            installIntent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
            activity.startActivity(installIntent);
        } catch (Throwable t) {
            openDownloadsFolder(activity);
        }
    }

    @SuppressWarnings("deprecation")
    private static long getCurrentVersionCode(Activity activity) {
        try {
            PackageInfo pi = activity.getPackageManager().getPackageInfo(activity.getPackageName(), 0);
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.P) {
                return pi.getLongVersionCode();
            }
            return pi.versionCode;
        } catch (PackageManager.NameNotFoundException e) {
            return 0L;
        }
    }

    private static boolean isTrustedReleaseUrl(String rawUrl) {
        if (rawUrl == null || rawUrl.isEmpty()) return false;
        Uri uri = Uri.parse(rawUrl);
        if (!"https".equalsIgnoreCase(uri.getScheme())) return false;
        String host = uri.getHost();
        if (host == null) return false;
        String lower = host.toLowerCase(Locale.US);
        return lower.equals("github.com")
                || lower.endsWith(".github.com")
                || lower.equals("githubusercontent.com")
                || lower.endsWith(".githubusercontent.com");
    }

    private static boolean isValidSha256(String hash) {
        if (hash == null) return false;
        String trimmed = hash.trim();
        if (trimmed.length() != 64) return false;
        for (int i = 0; i < trimmed.length(); i++) {
            char c = trimmed.charAt(i);
            boolean hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex) return false;
        }
        return true;
    }

    /**
     * Reads a small response body fully, returning null when it exceeds {@code maxBytes}.
     * Used for the update manifest so a corrupt or hostile payload cannot be buffered
     * without limit in memory.
     */
    private static String readBoundedString(ResponseBody body, long maxBytes) {
        if (body == null) return null;
        try {
            okio.BufferedSource source = body.source();
            // request() blocks until maxBytes+1 bytes are buffered or EOF is reached.
            source.request(maxBytes + 1L);
            if (source.buffer().size() > maxBytes) {
                return null;
            }
            return source.readUtf8();
        } catch (Throwable ignored) {
            return null;
        }
    }

    /**
     * Fail-closed verification: the file must match the manifest-declared byte size
     * exactly and hash to the manifest-declared SHA-256. A missing, malformed or
     * mismatched hash/size is always a rejection, never a pass.
     */
    private static boolean verifyApkFile(File file, String expectedSha256, long expectedSize) {
        if (file == null || !file.exists()) {
            return false;
        }
        if (!isValidSha256(expectedSha256)) {
            return false;
        }
        if (expectedSize < MIN_APK_BYTES || expectedSize > MAX_APK_BYTES) {
            return false;
        }
        if (file.length() != expectedSize) {
            return false;
        }
        try {
            MessageDigest md = MessageDigest.getInstance("SHA-256");
            try (InputStream is = new FileInputStream(file)) {
                byte[] buf = new byte[16384];
                int n;
                while ((n = is.read(buf)) != -1) {
                    md.update(buf, 0, n);
                }
            }
            byte[] digest = md.digest();
            StringBuilder sb = new StringBuilder(digest.length * 2);
            for (byte b : digest) {
                sb.append(String.format(Locale.US, "%02x", b));
            }
            return sb.toString().equalsIgnoreCase(expectedSha256.trim());
        } catch (Throwable t) {
            return false;
        }
    }
}
