package com.kurfacode.kurfamuzik;

import android.Manifest;
import android.annotation.SuppressLint;
import android.app.Activity;
import android.app.DownloadManager;
import android.app.PendingIntent;
import android.app.RecoverableSecurityException;
import android.content.ActivityNotFoundException;
import android.content.ContentResolver;
import android.content.ContentUris;
import android.content.ContentValues;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.res.AssetFileDescriptor;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Matrix;
import android.graphics.Paint;
import android.graphics.RadialGradient;
import android.graphics.RectF;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.animation.ValueAnimator;
import android.os.SystemClock;
import android.util.Log;
import android.view.HapticFeedbackConstants;
import android.view.MotionEvent;
import android.view.animation.DecelerateInterpolator;
import java.util.Random;
import android.graphics.Color;
import android.media.MediaScannerConnection;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.Uri;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.provider.MediaStore;
import android.text.TextUtils;
import android.util.Base64;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;
import android.view.WindowManager;
import android.webkit.CookieManager;
import android.webkit.DownloadListener;
import android.webkit.JavascriptInterface;
import android.webkit.MimeTypeMap;
import android.webkit.URLUtil;
import android.webkit.ValueCallback;
import android.webkit.WebChromeClient;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.webkit.RenderProcessGoneDetail;
import android.widget.Button;
import android.widget.FrameLayout;
import android.widget.LinearLayout;
import android.widget.TextView;
import android.widget.Toast;

import androidx.webkit.WebViewCompat;
import androidx.webkit.WebViewFeature;

import org.json.JSONObject;
import java.util.HashMap;
import java.util.Collections;
import java.util.Map;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.URISyntaxException;
import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.HashSet;
import java.util.Locale;
import java.util.Set;
import java.util.concurrent.ArrayBlockingQueue;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.RejectedExecutionException;
import java.util.concurrent.ThreadPoolExecutor;
import java.util.concurrent.TimeUnit;

public class MainActivity extends Activity {

    private static final String TARGET_URL = "https://kurfanova.github.io/";
    private static final String FALLBACK_URL = "https://kurfanova.kurfa.workers.dev/";
    private static final int REQUEST_FILE_CHOOSER = 1001;
    private static final int REQUEST_WRITE_STORAGE = 1002;
    private static final int REQUEST_READ_AUDIO = 1003;
    private static final int REQUEST_DELETE_AUDIO = 1004;
    private volatile String pendingDeleteAudioRequestId = null;
    private volatile long pendingDeleteAudioMediaId = -1L;
    private static final int REQUEST_POST_NOTIFICATIONS = 1004;
    private static final int MAX_DATA_DOWNLOAD_BYTES = 25 * 1024 * 1024;

    private static final Set<String> AD_HOSTS = new HashSet<>(Arrays.asList(
            "doubleclick.net",
            "googlesyndication.com",
            "googleadservices.com",
            "2mdn.net",
            "imasdk.googleapis.com",
            "google-analytics.com",
            "googletagmanager.com",
            "googletagservices.com"
    ));

    private static final String YOUTUBE_ZERO_AD_SHIELD_SCRIPT =
            "(() => {"
            + "  try {"
            + "    const host = String((window.location && window.location.hostname) || '').toLowerCase();"
            + "    if (host !== 'www.youtube.com' && host !== 'youtube.com' && host !== 'www.youtube-nocookie.com' && host !== 'youtube-nocookie.com') return;"
            + "    const stripAds = (obj) => {"
            + "      if (!obj || typeof obj !== 'object') return obj;"
            + "      try { delete obj.adPlacements; delete obj.playerAds; delete obj.adSlots; delete obj.adBreakHeartbeatParams; } catch (_) {}"
            + "      return obj;"
            + "    };"
            + "    try {"
            + "      let cachedInitial = undefined;"
            + "      Object.defineProperty(window, 'ytInitialPlayerResponse', {"
            + "        configurable: true, enumerable: true,"
            + "        get() { return cachedInitial; },"
            + "        set(v) { cachedInitial = stripAds(v); }"
            + "      });"
            + "    } catch (_) {}"
            + "    try {"
            + "      const origFetch = window.fetch;"
            + "      if (typeof origFetch === 'function') {"
            + "        window.fetch = async function(...args) {"
            + "          const res = await origFetch.apply(this, args);"
            + "          try {"
            + "            const reqUrl = String((args[0] && args[0].url) || args[0] || '');"
            + "            if (reqUrl.includes('/youtubei/v1/player') || reqUrl.includes('/youtubei/v1/next')) {"
            + "              const txt = await res.clone().text();"
            + "              const data = stripAds(JSON.parse(txt));"
            + "              const hdrs = new Headers(res.headers);"
            + "              hdrs.delete('content-length');"
            + "              return new Response(JSON.stringify(data), { status: res.status, statusText: res.statusText, headers: hdrs });"
            + "            }"
            + "          } catch (_) {}"
            + "          return res;"
            + "        };"
            + "      }"
            + "    } catch (_) {}"
        + "    try { Object.defineProperty(document, 'hidden', { configurable: true, get: () => false }); } catch (_) {}"
        + "    try { Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' }); } catch (_) {}"
        + "    setInterval(() => {"
            + "      try {"
            + "        const player = document.querySelector('.html5-video-player');"
            + "        if (player && player.classList.contains('ad-showing')) {"
            + "          const v = player.querySelector('video');"
            + "          if (v) {"
            + "            v.muted = true;"
            + "            if (Number.isFinite(v.duration) && v.duration > 0 && v.currentTime < v.duration - 0.15) {"
            + "              v.currentTime = v.duration;"
            + "            }"
            + "          }"
            + "          const skipBtn = document.querySelector('.ytp-skip-ad-button, .ytp-ad-skip-button, .ytp-ad-skip-button-modern');"
            + "          if (skipBtn) skipBtn.click();"
            + "        }"
            + "      } catch (_) {}"
            + "    }, 150);"
            + "  } catch (_) {}"
            + "})();";

    /**
     * Only pages served from these hosts may call the privileged JS bridge methods
     * (stream resolution, downloads, device-audio scan, APK updates). Every other
     * in-app host (e.g. third-party download pages) stays bridge-less. Playback
     * control methods only steer this app's own player and stay ungated.
     */
    private static final Set<String> TRUSTED_BRIDGE_HOSTS = new HashSet<>(Arrays.asList(
            "kurfanova.github.io",
            "kurfanova.kurfa.workers.dev",
            "kurfatest.kurfa.workers.dev"
    ));

    private static final Set<String> IN_APP_HOSTS = new HashSet<>(Arrays.asList(
            "kurfanova.github.io",
            "kurfanova.kurfa.workers.dev",
            "accounts.google.com",
            "kurfa-ai.firebaseapp.com",
            "youtube.com",
            "youtube-nocookie.com",
            "googlevideo.com",
            "savenow.to",
            "lbserver.xyz"
    ));

    private FrameLayout rootContainer;
    private FrameLayout fullscreenContainer;
    private WebView webView;
    private View customView;
    private WebChromeClient.CustomViewCallback customViewCallback;
    private ValueCallback<Uri[]> fileUploadCallback;
    private PendingDownload pendingDownload;
    private volatile String pendingAudioScanRequestId = null;
    private static final String LOCAL_AUDIO_PATH_PREFIX = "/__kurfa_local_audio/";
    private static final String ALBUM_ART_PATH_PREFIX = "/__kurfa_albumart__/";
    // Device libraries routinely exceed 2000 tracks; the old hard 400 cap made
    // most of the phone's music (and search results) invisible. The list UI
    // renders in pages of 80, so a few thousand lightweight rows are fine.
    private static final int DEVICE_TRACK_SCAN_LIMIT = 4096;
    private volatile String activeWebOrigin = "https://kurfanova.github.io";
    // Set when the renderer died and recreate() is running: onDestroy of the
    // old instance must not stop the playback service in WebView mode either,
    // or the notification/service dies with the UI reload.
    private static volatile boolean sRendererGoneRecreating = false;
    /**
     * Last committed main-frame page URL, updated on the UI thread (see
     * {@code onPageFinished}). Read from JavaBridge threads via {@link #isTrustedBridgeOrigin()}.
     */
    private volatile String currentPageUrl = TARGET_URL;
    private boolean triedFallbackUrl = false;
    private String lastFailedUrl = TARGET_URL;
    private int originalSystemUiVisibility;
    /**
     * Bounded worker pool: bridge calls from page JS must never spawn unbounded
     * threads. Excess work is rejected (AbortPolicy) instead of queued forever.
     */
    private final ExecutorService nativeExecutor = new ThreadPoolExecutor(
            2, 4, 60L, TimeUnit.SECONDS,
            new ArrayBlockingQueue<>(32),
            runnable -> {
                Thread t = new Thread(runnable, "KurfaNativeWorker");
                t.setDaemon(true);
                return t;
            },
            new ThreadPoolExecutor.AbortPolicy()
    );
    private PowerManager.WakeLock playbackWakeLock;

    // ---- Offline / cold-start resilience (cached shell + auto-retry) ----
    // Bridge allowlist (TRUSTED_BRIDGE_HOSTS) deliberately unchanged: cached shell is
    // still served from the same trusted https origins, so isTrustedBridgeOrigin() keeps
    // gating the privileged bridge identically online and offline.
    private static final String PREF_HAS_LOADED_SHELL = "has_loaded_app_shell";
    private static final String PREF_LAST_SUCCESS_URL = "last_success_url";
    private static final String PREF_LAST_SUCCESS_AT = "last_success_at";
    private static final String GOOGLE_FONTS_CSS_HOST = "fonts.googleapis.com";
    private static final String GOOGLE_FONTS_FILE_HOST = "fonts.gstatic.com";
    private static final String BUNDLED_FONTS_CSS_ASSET = "fonts/google-fonts-bundled.css";
    private static final String BUNDLED_FONTS_ASSET_PREFIX = "fonts/";

    private ConnectivityManager connectivityManager;
    private ConnectivityManager.NetworkCallback networkCallback;
    private final Handler mainHandler = new Handler(Looper.getMainLooper());

    private boolean hasLoadedAppShell = false;
    private String lastSuccessfulUrl = TARGET_URL;
    private boolean pageLoadedInCurrentProcess = false;
    private boolean isShowingCachedShell = false;
    private boolean isShowingErrorPage = false;
    private boolean pendingRetryOnReconnect = false;
    private boolean attemptedOfflineCacheLoad = false;
    private boolean isOfflineBannerVisible = false;
    private long lastRetryAttemptAt = 0L;
    private boolean pendingLibraryOpenAfterCacheLoad = false;
    private int offlineLibraryOpenAttempts = 0;
    private int offlineLibraryGeneration = 0;
    private boolean shellLibraryOpenFailed = false;
    private static final int OFFLINE_LIBRARY_OPEN_MAX_ATTEMPTS = 8;
    private LinearLayout offlineBanner;
    private TextView offlineBannerText;
    private Button offlineBannerRetryButton;
    private static final long OFFLINE_AUTO_CONTINUE_MS = 15_000L;
    private OfflineOrbView offlineOrb;
    private View offlineBannerStage;
    private View offlineBannerTitle;
    private final Handler offlineHandler = new Handler(Looper.getMainLooper());
    private boolean offlineNavigating = false;
    private boolean offlineHintFinal = false;
    private String offlineHintBase = "Dokun, indirdiğin şarkılara geç";

    private static final class PendingDownload {
        final String url;
        final String userAgent;
        final String contentDisposition;
        final String mimetype;

        PendingDownload(String url, String userAgent, String contentDisposition, String mimetype) {
            this.url = url;
            this.userAgent = userAgent;
            this.contentDisposition = contentDisposition;
            this.mimetype = mimetype;
        }
    }

    private final class KurfaAndroidBridge {
        @JavascriptInterface
        public void retryLoad() {
            runOnUiThread(MainActivity.this::retryLoadInternal);
        }

        @JavascriptInterface
        public void openLibraryOffline() {
            runOnUiThread(MainActivity.this::navigateToLibraryOffline);
        }

        @JavascriptInterface
        public void saveDataUrl(String dataUrl, String fileName, String mimeType) {
            if (!isTrustedBridgeOrigin()) return;
            saveDataUrlToDownloads(dataUrl, fileName, mimeType);
        }

        @JavascriptInterface
        public void onBlobDownloadFailed() {
            runOnUiThread(() -> Toast.makeText(
                    MainActivity.this,
                    "Dosya indirilemedi, l\u00fctfen tekrar deneyin.",
                    Toast.LENGTH_SHORT
            ).show());
        }

        @JavascriptInterface
        public boolean isNativeEngineReady() {
            return true;
        }

        @JavascriptInterface
        public String getAppVersionInfo() {
            JSONObject info = new JSONObject();
            try {
                PackageInfo pInfo;
                if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    pInfo = getPackageManager().getPackageInfo(
                            getPackageName(),
                            PackageManager.PackageInfoFlags.of(0)
                    );
                } else {
                    @SuppressWarnings("deprecation")
                    PackageInfo legacyInfo = getPackageManager().getPackageInfo(getPackageName(), 0);
                    pInfo = legacyInfo;
                }
                long vCode = Build.VERSION.SDK_INT >= Build.VERSION_CODES.P
                        ? pInfo.getLongVersionCode()
                        : pInfo.versionCode;
                info.put("versionName", pInfo.versionName != null ? pInfo.versionName : "");
                info.put("versionCode", vCode);
            } catch (Exception e) {
                try {
                    info.put("versionName", "");
                    info.put("versionCode", 0);
                } catch (Exception ignored) {}
            }
            return info.toString();
        }

        @JavascriptInterface
        public void invalidateAudioStream(String videoId) {
            if (!isTrustedBridgeOrigin()) return;
            KurfaNativeEngine.invalidateStream(KurfaNativeEngine.extractVideoId(videoId));
        }

        @JavascriptInterface
        public void resolveAudioStreamAsync(String videoId, String requestId) {
            final String safeId = requestId == null ? "" : requestId.replaceAll("[^A-Za-z0-9_-]", "");
            if (safeId.isEmpty()) return;
            if (!isTrustedBridgeOrigin()) return;
            if (!submitNativeTask(() -> {
                JSONObject res = new JSONObject();
                try {
                    KurfaNativeEngine.ResolvedAudio resolved = KurfaNativeEngine.resolveAudioStream(videoId);
                    if (resolved != null) {
                        res.put("success", true);
                        res.put("videoId", resolved.videoId);
                        res.put("streamUrl", activeWebOrigin
                                + KurfaNativeEngine.NATIVE_AUDIO_PATH_PREFIX + resolved.videoId);
                        res.put("mimeType", resolved.mimeType);
                        res.put("title", resolved.title);
                        res.put("artist", resolved.artist);
                        res.put("duration", resolved.durationSec);
                    } else {
                        res.put("success", false);
                        res.put("error", "Audio stream unavailable");
                    }
                } catch (Exception e) {
                    try {
                        res.put("success", false);
                        res.put("error", e.getMessage() != null ? e.getMessage() : "Resolve error");
                    } catch (Exception ignored) {}
                }
                dispatchJsCallback("__kurfaNativeStreamCallback", safeId, res.toString());
            })) {
                JSONObject rejectedRes = new JSONObject();
                try {
                    rejectedRes.put("success", false);
                    rejectedRes.put("error", "Native worker busy");
                } catch (Exception ignored) {}
                dispatchJsCallback("__kurfaNativeStreamCallback", safeId, rejectedRes.toString());
            }
        }

        @JavascriptInterface
        public void searchTracksAsync(String query, boolean filterSingles, String requestId) {
            final String safeId = requestId == null ? "" : requestId.replaceAll("[^A-Za-z0-9_-]", "");
            if (safeId.isEmpty()) return;
            if (!isTrustedBridgeOrigin()) return;
            if (!submitNativeTask(() -> {
                JSONObject res = KurfaNativeEngine.searchYouTubeLocal(query, filterSingles);
                dispatchJsCallback("__kurfaNativeSearchCallback", safeId, res.toString());
            })) {
                JSONObject rejectedRes = new JSONObject();
                try {
                    rejectedRes.put("success", false);
                    rejectedRes.put("results", new org.json.JSONArray());
                } catch (Exception ignored) {}
                dispatchJsCallback("__kurfaNativeSearchCallback", safeId, rejectedRes.toString());
            }
        }

        @JavascriptInterface
        public void setNativePlaybackState(boolean playing) {
            runOnUiThread(() -> {
                updatePlaybackWakeLock(playing);
                KurfaPlaybackService.updateState(MainActivity.this, playing);
            });
        }

        @JavascriptInterface
        public void updateNowPlayingMetadata(String title, String artist, String thumbUrl) {
            KurfaPlaybackService.updateMetadata(MainActivity.this, title, artist, thumbUrl, -1L);
        }

        @JavascriptInterface
        public void updateNowPlayingMetadataWithDuration(String title, String artist, String thumbUrl, long durationSec) {
            KurfaPlaybackService.updateMetadata(MainActivity.this, title, artist, thumbUrl, durationSec);
        }

        @JavascriptInterface
        public void updatePlaybackTiming(long positionSec, long durationSec) {
            KurfaPlaybackService.updateProgress(MainActivity.this, positionSec, durationSec);
        }

        @JavascriptInterface
        public void playNativeExo(String videoId, String title, String artist, String coverUrl, double startSec) {
            runOnUiThread(() -> updatePlaybackWakeLock(true));
            KurfaPlaybackService.playNative(MainActivity.this, videoId, title, artist, coverUrl, startSec);
        }

        @JavascriptInterface
        public void pauseNativeExo() {
            runOnUiThread(() -> updatePlaybackWakeLock(false));
            KurfaPlaybackService.pauseNative(MainActivity.this);
        }

        @JavascriptInterface
        public void resumeNativeExo() {
            runOnUiThread(() -> updatePlaybackWakeLock(true));
            KurfaPlaybackService.resumeNative(MainActivity.this);
        }

        @JavascriptInterface
        public void stopNativeExo() {
            runOnUiThread(() -> updatePlaybackWakeLock(false));
            KurfaPlaybackService.stopNative(MainActivity.this);
        }

        @JavascriptInterface
        public void seekNativeExo(double sec) {
            KurfaPlaybackService.seekNative(MainActivity.this, sec);
        }

        @JavascriptInterface
        public void setVolumeNativeExo(float vol) {
            KurfaPlaybackService.setVolumeNative(MainActivity.this, vol);
        }

        @JavascriptInterface
        public void setNativeQueueJson(String queueJson, int currentIndex) {
            KurfaPlaybackService.setNativeQueue(queueJson, currentIndex);
        }

        @JavascriptInterface
        public void setNativeRepeatMode(int mode) {
            KurfaPlaybackService.setRepeatModeNative(mode);
        }

        @JavascriptInterface
        public void setSkipSilenceNative(boolean enabled) {
            KurfaPlaybackService.setSkipSilenceNative(enabled);
        }

        @JavascriptInterface
        public void setPlaybackParamsNative(float speed, float pitch) {
            KurfaPlaybackService.setPlaybackParamsNative(speed, pitch);
        }

        @JavascriptInterface
        public void setNormalizationNative(boolean enabled) {
            KurfaPlaybackService.setNormalizationNative(enabled);
        }

        @JavascriptInterface
        public void prefetchNative(String videoId) {
            if (!isTrustedBridgeOrigin()) return;
            KurfaNativeEngine.prefetchAudioAsync(videoId);
        }

        @JavascriptInterface
        public String getLocalNativeVideoUrl(String videoId) {
            if (!isTrustedBridgeOrigin()) return null;
            return KurfaNativeEngine.getLocalNativeVideoUrl(videoId);
        }

        @JavascriptInterface
        public void checkForUpdates() {
            if (!isTrustedBridgeOrigin()) return;
            ApkAutoUpdater.checkInteractive(MainActivity.this, nativeExecutor, webView);
        }

        @JavascriptInterface
        public void scanLocalDeviceAudioAsync(String requestId) {
            final String safeId = requestId == null ? "" : requestId.replaceAll("[^A-Za-z0-9_-]", "");
            if (safeId.isEmpty()) return;
            if (!isTrustedBridgeOrigin()) return;

            String perm = Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU
                    ? Manifest.permission.READ_MEDIA_AUDIO
                    : Manifest.permission.READ_EXTERNAL_STORAGE;

            if (checkSelfPermission(perm) != PackageManager.PERMISSION_GRANTED) {
                pendingAudioScanRequestId = safeId;
                runOnUiThread(() -> requestPermissions(new String[]{perm}, REQUEST_READ_AUDIO));
                return;
            }
            executeLocalDeviceAudioScan(safeId);
        }

        @JavascriptInterface
        public void deleteLocalDeviceAudioAsync(String mediaIdStr, String requestId) {
            final String safeId = requestId == null ? "" : requestId.replaceAll("[^A-Za-z0-9_-]", "");
            if (safeId.isEmpty()) return;
            if (!isTrustedBridgeOrigin()) return;
            final long mediaId;
            try {
                mediaId = Long.parseLong(mediaIdStr == null ? "" : mediaIdStr.trim());
            } catch (Throwable t) {
                JSONObject err = new JSONObject();
                try { err.put("success", false); err.put("error", "Invalid mediaId"); } catch (Exception ignored) {}
                dispatchJsCallback("__kurfaNativeDeleteAudioCallback", safeId, err.toString());
                return;
            }
            if (mediaId <= 0L) {
                JSONObject err = new JSONObject();
                try { err.put("success", false); err.put("error", "Invalid mediaId"); } catch (Exception ignored) {}
                dispatchJsCallback("__kurfaNativeDeleteAudioCallback", safeId, err.toString());
                return;
            }

            final Uri contentUri = ContentUris.withAppendedId(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, mediaId);
            final ContentResolver resolver = getContentResolver();

            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                runOnUiThread(() -> {
                    try {
                        PendingIntent pi = MediaStore.createDeleteRequest(resolver, Collections.singletonList(contentUri));
                        pendingDeleteAudioRequestId = safeId;
                        pendingDeleteAudioMediaId = mediaId;
                        startIntentSenderForResult(pi.getIntentSender(), REQUEST_DELETE_AUDIO, null, 0, 0, 0);
                    } catch (Throwable t) {
                        pendingDeleteAudioRequestId = null;
                        pendingDeleteAudioMediaId = -1L;
                        JSONObject err = new JSONObject();
                        try { err.put("success", false); err.put("error", String.valueOf(t.getMessage())); } catch (Exception ignored) {}
                        dispatchJsCallback("__kurfaNativeDeleteAudioCallback", safeId, err.toString());
                    }
                });
                return;
            }

            submitNativeTask(() -> {
                JSONObject res = new JSONObject();
                try {
                    int rows = resolver.delete(contentUri, null, null);
                    res.put("success", rows > 0);
                    res.put("mediaId", String.valueOf(mediaId));
                    if (rows <= 0) res.put("error", "File not found or already deleted");
                    dispatchJsCallback("__kurfaNativeDeleteAudioCallback", safeId, res.toString());
                } catch (SecurityException se) {
                    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q && se instanceof RecoverableSecurityException) {
                        RecoverableSecurityException rse = (RecoverableSecurityException) se;
                        runOnUiThread(() -> {
                            try {
                                pendingDeleteAudioRequestId = safeId;
                                pendingDeleteAudioMediaId = mediaId;
                                startIntentSenderForResult(
                                        rse.getUserAction().getActionIntent().getIntentSender(),
                                        REQUEST_DELETE_AUDIO, null, 0, 0, 0);
                            } catch (Throwable t) {
                                pendingDeleteAudioRequestId = null;
                                pendingDeleteAudioMediaId = -1L;
                                JSONObject err = new JSONObject();
                                try { err.put("success", false); err.put("error", String.valueOf(t.getMessage())); } catch (Exception ignored) {}
                                dispatchJsCallback("__kurfaNativeDeleteAudioCallback", safeId, err.toString());
                            }
                        });
                        return;
                    }
                    try { res.put("success", false); res.put("error", "Permission denied"); } catch (Exception ignored) {}
                    dispatchJsCallback("__kurfaNativeDeleteAudioCallback", safeId, res.toString());
                } catch (Throwable t) {
                    try { res.put("success", false); res.put("error", String.valueOf(t.getMessage())); } catch (Exception ignored) {}
                    dispatchJsCallback("__kurfaNativeDeleteAudioCallback", safeId, res.toString());
                }
            });
        }

        @JavascriptInterface
        public void downloadMediaAsync(String videoId, String format, String title, String requestId) {
            final String safeId = requestId == null ? "" : requestId.replaceAll("[^A-Za-z0-9_-]", "");
            if (safeId.isEmpty()) return;
            if (!isTrustedBridgeOrigin()) return;
            final boolean wantVideo = "mp4".equalsIgnoreCase(format) || "video".equalsIgnoreCase(format);

            if (!submitNativeTask(() -> {
                JSONObject res = new JSONObject();
                try {
                    KurfaNativeEngine.ResolvedAudio media = KurfaNativeEngine.resolveMediaForDownload(videoId, wantVideo);
                    if (media == null) {
                        res.put("success", false);
                        res.put("error", wantVideo ? "Video akışı bulunamadı" : "Ses akışı bulunamadı");
                        dispatchJsCallback("__kurfaNativeDownloadCallback", safeId, res.toString());
                        return;
                    }

                    String ext = wantVideo
                            ? ".mp4"
                            : (media.mimeType != null && media.mimeType.contains("webm") ? ".webm" : ".m4a");
                    String baseName = !TextUtils.isEmpty(title)
                            ? title
                            : (!TextUtils.isEmpty(media.title) ? media.title : ("Kurfamuzik_" + media.videoId));
                    String safeFileName = sanitizeFileName(baseName);
                    if (safeFileName.length() > 90) safeFileName = safeFileName.substring(0, 90).trim();
                    if (safeFileName.isEmpty()) safeFileName = "Kurfamuzik";
                    if (!safeFileName.toLowerCase(Locale.ROOT).endsWith(ext)) {
                        safeFileName = safeFileName + ext;
                    }

                    KurfaNativeEngine.DownloadProgressListener progressCb = (dl, total, pct) -> {
                        try {
                            JSONObject p = new JSONObject();
                            p.put("bytesDownloaded", dl);
                            p.put("totalBytes", total);
                            p.put("percent", pct);
                            dispatchJsCallback("__kurfaNativeDownloadProgress", safeId, p.toString());
                        } catch (Exception ignored) {}
                    };

                    String resolvedMime = media.mimeType != null && !media.mimeType.isEmpty()
                            ? media.mimeType
                            : (wantVideo ? "video/mp4" : "audio/mp4");

                    long[] bytesHolder = new long[1];
                    String savedUri = streamDownloadToDevice(media, safeFileName, resolvedMime, progressCb, bytesHolder);
                    long savedBytes = bytesHolder[0];
                    if (savedBytes > 0L) {
                        res.put("success", true);
                        res.put("fileName", safeFileName);
                        res.put("mimeType", resolvedMime);
                        res.put("bytesDownloaded", savedBytes);
                        if (savedUri != null && !savedUri.isEmpty()) res.put("filePath", savedUri);
                    } else {
                        res.put("success", false);
                        res.put("error", "Cihaz depolamasına yazılamadı");
                    }
                } catch (Exception e) {
                    try {
                        res.put("success", false);
                        res.put("error", e.getMessage() != null ? e.getMessage() : "İndirme hatası");
                    } catch (Exception ignored) {}
                }
                dispatchJsCallback("__kurfaNativeDownloadCallback", safeId, res.toString());
            })) {
                JSONObject rejectedRes = new JSONObject();
                try {
                    rejectedRes.put("success", false);
                    rejectedRes.put("error", "Native worker busy");
                } catch (Exception ignored) {}
                dispatchJsCallback("__kurfaNativeDownloadCallback", safeId, rejectedRes.toString());
            }
        }
    }

    private void executeLocalDeviceAudioScan(String safeId) {
        if (!submitNativeTask(() -> {
            JSONObject res = new JSONObject();
            org.json.JSONArray tracks = new org.json.JSONArray();
            int totalCount = 0;
            try {
                ContentResolver resolver = getContentResolver();
                Uri uri = MediaStore.Audio.Media.EXTERNAL_CONTENT_URI;
                String[] projection = new String[]{
                        MediaStore.Audio.Media._ID,
                        MediaStore.Audio.Media.TITLE,
                        MediaStore.Audio.Media.ARTIST,
                        MediaStore.Audio.Media.ALBUM,
                        MediaStore.Audio.Media.DURATION,
                        MediaStore.Audio.Media.MIME_TYPE,
                        MediaStore.Audio.Media.SIZE,
                        MediaStore.Audio.Media.DATE_ADDED,
                        MediaStore.Audio.Media.ALBUM_ID
                };
                String selection = MediaStore.Audio.Media.DURATION + " >= 5000 AND " + MediaStore.Audio.Media.SIZE + " > 16384";
                try (Cursor cursor = resolver.query(uri, projection, selection, null, MediaStore.Audio.Media.DATE_ADDED + " DESC, " + MediaStore.Audio.Media._ID + " DESC")) {
                    if (cursor != null) {
                        totalCount = cursor.getCount();
                        int idCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media._ID);
                        int titleCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.TITLE);
                        int artistCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.ARTIST);
                        int albumCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.ALBUM);
                        int durCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.DURATION);
                        int mimeCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.MIME_TYPE);
                        int sizeCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.SIZE);
                        int dateAddedCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.DATE_ADDED);
                        int albumIdCol = cursor.getColumnIndexOrThrow(MediaStore.Audio.Media.ALBUM_ID);
                        while (cursor.moveToNext() && tracks.length() < DEVICE_TRACK_SCAN_LIMIT) {
                            long mediaId = cursor.getLong(idCol);
                            String rawTitle = cursor.getString(titleCol);
                            String rawArtist = cursor.getString(artistCol);
                            String album = cursor.getString(albumCol);
                            long durMs = cursor.getLong(durCol);
                            String mime = cursor.getString(mimeCol);
                            long sizeBytes = cursor.getLong(sizeCol);
                            long dateAddedMs = Math.max(0L, cursor.getLong(dateAddedCol)) * 1000L;
                            String title = cleanLocalAudioField(rawTitle);
                            boolean artistUnknown = TextUtils.isEmpty(rawArtist) || "<unknown>".equalsIgnoreCase(rawArtist.trim());
                            String artist = artistUnknown ? "" : cleanLocalAudioField(rawArtist);
                            if (artist.isEmpty() && title.contains(" - ")) {
                                int sep = title.indexOf(" - ");
                                String left = title.substring(0, sep).trim();
                                String right = title.substring(sep + 3).trim();
                                if (!left.isEmpty() && !right.isEmpty()) {
                                    artist = left;
                                    title = right;
                                }
                            }
                            if (TextUtils.isEmpty(title)) title = "Bilinmeyen Parça";
                            if (TextUtils.isEmpty(artist)) artist = "Cihaz Müziği";
                            long sec = Math.max(0L, durMs / 1000L);
                            String durStr = String.format(Locale.US, "%d:%02d", sec / 60L, sec % 60L);

                            JSONObject item = new JSONObject();
                            item.put("id", "local_" + mediaId);
                            item.put("mediaId", mediaId);
                            item.put("isLocal", true);
                            item.put("title", title);
                            item.put("artist", artist);
                            item.put("album", album != null ? album : "");
                            item.put("duration", durStr);
                            item.put("durationSec", sec);
                            item.put("sizeBytes", sizeBytes);
                            item.put("dateAdded", dateAddedMs);
                            item.put("mimeType", !TextUtils.isEmpty(mime) ? mime : "audio/mpeg");
                            item.put("streamUrl", activeWebOrigin + LOCAL_AUDIO_PATH_PREFIX + mediaId);
                            long albumId = 0;
                            try { albumId = cursor.getLong(albumIdCol); } catch (Throwable ignored) {}
                            item.put("thumbnail", albumId > 0
                                    ? activeWebOrigin + ALBUM_ART_PATH_PREFIX + albumId
                                    : "./kurfamuzik_logo_96.webp");
                            tracks.put(item);
                        }
                    }
                }
                res.put("success", true);
                res.put("tracks", tracks);
                res.put("totalCount", totalCount);
                res.put("truncated", totalCount > tracks.length());
            } catch (Throwable t) {
                try {
                    res.put("success", false);
                    res.put("error", t.getMessage() != null ? t.getMessage() : "Cihaz müzikleri taranamadı");
                    res.put("tracks", tracks);
                } catch (Exception ignored) {}
            }
            dispatchJsCallback("__kurfaNativeLocalAudioCallback", safeId, res.toString());
        })) {
            JSONObject rejectedRes = new JSONObject();
            try {
                rejectedRes.put("success", false);
                rejectedRes.put("error", "Native worker busy");
                rejectedRes.put("tracks", new org.json.JSONArray());
            } catch (Exception ignored) {}
            dispatchJsCallback("__kurfaNativeLocalAudioCallback", safeId, rejectedRes.toString());
        }
    }

    private static String cleanLocalAudioField(String raw) {
        if (raw == null) return "";
        String s = raw.trim();
        if (s.isEmpty()) return "";
        for (int i = 0; i < 3; i++) {
            String next = s.replaceAll("\\s*[\\(\\[]\\s*[_-]{0,4}[A-Za-z0-9_-]{10,14}[_-]{0,4}\\s*[\\)\\]]\\s*$", "").trim();
            if (next.length() == s.length()) break;
            s = next;
        }
        s = s.replace('_', ' ');
        s = s.replaceAll("(?i)\\s*[\\(\\[]\\s*(?:HIGH QUALITY AUDIO|Official\\s+Music\\s+Video|Official\\s+Video|Official\\s+Audio|Video\\s+Klip|Lyric\\s+Video|Lyrics|Visualizer|Audio|4K|HD)\\s*[\\)\\]]", "");
        s = s.replaceAll("(?i)(?:\\s*[\\|\\-–—]\\s*|\\s+)(?:HIGH QUALITY AUDIO|Official\\s+Music\\s+Video|Official\\s+Video|Official\\s+Audio|Video\\s+Klip|Lyric\\s+Video|Visualizer)\\b.*$", "");
        s = s.replaceAll("\\s{2,}", " ").replaceAll("^[\\s\\-_–—|]+|[\\s\\-_–—|]+$", "");
        return s;
    }

    private String extractLocalAudioMediaId(Uri uri) {
        if (uri == null) return null;
        String path = uri.getPath();
        if (path == null || !path.startsWith(LOCAL_AUDIO_PATH_PREFIX)) return null;
        String tail = path.substring(LOCAL_AUDIO_PATH_PREFIX.length()).replaceAll("[^0-9]", "");
        return tail.isEmpty() ? null : tail;
    }

    private String extractAlbumArtId(Uri uri) {
        if (uri == null) return null;
        String path = uri.getPath();
        if (path == null || !path.startsWith(ALBUM_ART_PATH_PREFIX)) return null;
        String tail = path.substring(ALBUM_ART_PATH_PREFIX.length()).replaceAll("[^0-9]", "");
        return tail.isEmpty() ? null : tail;
    }

    private WebResourceResponse handleAlbumArtIntercept(String albumIdStr, String method) {
        Map<String, String> corsHeaders = new HashMap<>();
        corsHeaders.put("Access-Control-Allow-Origin", "*");
        corsHeaders.put("Access-Control-Allow-Methods", "GET, OPTIONS");
        corsHeaders.put("Cache-Control", "public, max-age=604800");
        if ("OPTIONS".equalsIgnoreCase(method)) {
            return new WebResourceResponse("image/jpeg", "utf-8", 204, "No Content", corsHeaders, null);
        }
        InputStream stream = null;
        try {
            long albumId = Long.parseLong(albumIdStr);
            if (albumId > 0) {
                Uri artUri = Uri.parse("content://media/external/audio/albumart/" + albumId);
                stream = getContentResolver().openInputStream(artUri);
            }
        } catch (Throwable ignored) {
            stream = null;
        }
        if (stream == null) {
            return new WebResourceResponse("image/png", "utf-8", 404, "Not Found", corsHeaders,
                    new java.io.ByteArrayInputStream(new byte[0]));
        }
        return new WebResourceResponse("image/jpeg", "utf-8", 200, "OK", corsHeaders, stream);
    }

    private WebResourceResponse handleLocalDeviceAudioIntercept(String mediaIdStr, String method, Map<String, String> headers) {
        if ("OPTIONS".equalsIgnoreCase(method)) {
            Map<String, String> corsHeaders = new HashMap<>();
            corsHeaders.put("Access-Control-Allow-Origin", "*");
            corsHeaders.put("Access-Control-Allow-Methods", "GET, HEAD, OPTIONS");
            corsHeaders.put("Access-Control-Allow-Headers", "Range, Content-Type");
            corsHeaders.put("Access-Control-Expose-Headers", "Content-Range, Content-Length, Accept-Ranges");
            corsHeaders.put("Access-Control-Max-Age", "3600");
            return new WebResourceResponse("text/plain", "UTF-8", 204, "No Content", corsHeaders, new ByteArrayInputStream(new byte[0]));
        }
        AssetFileDescriptor afd = null;
        try {
            long mediaId = Long.parseLong(mediaIdStr);
            Uri contentUri = ContentUris.withAppendedId(MediaStore.Audio.Media.EXTERNAL_CONTENT_URI, mediaId);
            ContentResolver resolver = getContentResolver();
            String mime = resolver.getType(contentUri);
            if (TextUtils.isEmpty(mime)) mime = "audio/mpeg";

            afd = resolver.openAssetFileDescriptor(contentUri, "r");
            if (afd == null) {
                return new WebResourceResponse("text/plain", "UTF-8", 404, "Not Found", null, new ByteArrayInputStream(new byte[0]));
            }
            long totalLen = afd.getLength();
            if (totalLen <= 0L) {
                try {
                    long statLen = afd.getParcelFileDescriptor().getStatSize();
                    if (statLen > 0L) totalLen = statLen;
                } catch (Throwable ignored) {}
            }
            long start = 0L;
            long end = totalLen > 0 ? totalLen - 1L : -1L;
            boolean isRange = false;

            if (headers != null) {
                String rangeHeader = headers.get("Range");
                if (rangeHeader == null) rangeHeader = headers.get("range");
                if (rangeHeader != null && rangeHeader.startsWith("bytes=")) {
                    isRange = true;
                    String spec = rangeHeader.substring(6).trim();
                    int dash = spec.indexOf('-');
                    if (dash >= 0) {
                        String sPart = spec.substring(0, dash).trim();
                        String ePart = spec.substring(dash + 1).trim();
                        if (!sPart.isEmpty()) start = Math.max(0L, Long.parseLong(sPart));
                        if (!ePart.isEmpty() && totalLen > 0) end = Math.min(totalLen - 1L, Long.parseLong(ePart));
                    }
                }
            }

            if (totalLen > 0 && start >= totalLen) {
                try { afd.close(); } catch (Throwable ignored) {}
                Map<String, String> errHeaders = new HashMap<>();
                errHeaders.put("Content-Range", "bytes */" + totalLen);
                errHeaders.put("Access-Control-Allow-Origin", "*");
                return new WebResourceResponse("text/plain", "UTF-8", 416, "Range Not Satisfiable", errHeaders, new ByteArrayInputStream(new byte[0]));
            }
            if (totalLen > 0 && end < start) {
                end = totalLen - 1L;
            }

            Map<String, String> respHeaders = new HashMap<>();
            respHeaders.put("Accept-Ranges", "bytes");
            respHeaders.put("Access-Control-Allow-Origin", "*");
            respHeaders.put("Access-Control-Expose-Headers", "Content-Range, Content-Length, Accept-Ranges");
            if (totalLen > 0) {
                long contentLen = Math.max(0L, end - start + 1L);
                respHeaders.put("Content-Length", String.valueOf(contentLen));
                if (isRange) {
                    respHeaders.put("Content-Range", "bytes " + start + "-" + end + "/" + totalLen);
                }
            }
            int status = (isRange && totalLen > 0) ? 206 : 200;
            String reason = status == 206 ? "Partial Content" : "OK";

            if ("HEAD".equalsIgnoreCase(method)) {
                try { afd.close(); } catch (Throwable ignored) {}
                return new WebResourceResponse(mime, null, status, reason, respHeaders, new ByteArrayInputStream(new byte[0]));
            }

            java.io.InputStream is = afd.createInputStream();
            if (start > 0) {
                long skipped = 0;
                while (skipped < start) {
                    long s = is.skip(start - skipped);
                    if (s <= 0) {
                        if (is.read() == -1) break;
                        skipped += 1;
                    } else {
                        skipped += s;
                    }
                }
            }

            return new WebResourceResponse(mime, null, status, reason, respHeaders, is);
        } catch (Throwable t) {
            if (afd != null) {
                try { afd.close(); } catch (Throwable ignored) {}
            }
            return new WebResourceResponse("text/plain", "UTF-8", 404, "Not Found", null, new ByteArrayInputStream(new byte[0]));
        }
    }

    /**
     * True only when the WebView's current main-frame page is served from a trusted
     * app origin. Called from JavaBridge threads, so it reads the volatile
     * {@link #currentPageUrl} instead of touching the WebView off the UI thread.
     */
    private boolean isTrustedBridgeOrigin() {
        String url = currentPageUrl;
        if (url == null || url.isEmpty()) {
            return false;
        }
        Uri uri = Uri.parse(url);
        if (!"https".equalsIgnoreCase(uri.getScheme())) {
            return false;
        }
        String host = uri.getHost();
        if (host == null || host.isEmpty()) {
            return false;
        }
        return TRUSTED_BRIDGE_HOSTS.contains(host.toLowerCase(Locale.ROOT));
    }

    /** Submits bounded native work; returns false (instead of throwing) when the pool is saturated. */
    private boolean submitNativeTask(Runnable task) {
        if (task == null || nativeExecutor.isShutdown()) {
            return false;
        }
        try {
            nativeExecutor.execute(task);
            return true;
        } catch (RejectedExecutionException rejected) {
            return false;
        }
    }

    private void dispatchJsCallback(String fnName, String safeRequestId, String jsonPayload) {
        runOnUiThread(() -> {
            if (webView == null) return;
            String script = "if (typeof window." + fnName + " === 'function') { try { window."
                    + fnName + "(" + JSONObject.quote(safeRequestId) + ", JSON.parse("
                    + JSONObject.quote(jsonPayload) + ")); } catch(e) {} }";
            webView.evaluateJavascript(script, null);
        });
    }

    @SuppressLint("WakelockTimeout")
    private void updatePlaybackWakeLock(boolean active) {
        try {
            if (active) {
                if (playbackWakeLock == null) {
                    PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
                    if (pm != null) {
                        playbackWakeLock = pm.newWakeLock(
                                PowerManager.PARTIAL_WAKE_LOCK,
                                "KurfaMuzik::PlaybackWakeLock"
                        );
                        playbackWakeLock.setReferenceCounted(false);
                    }
                }
                if (playbackWakeLock != null && !playbackWakeLock.isHeld()) {
                    playbackWakeLock.acquire(4 * 60 * 60 * 1000L);
                }
            } else if (playbackWakeLock != null && playbackWakeLock.isHeld()) {
                playbackWakeLock.release();
            }
        } catch (Exception ignored) {}
    }

    @SuppressLint("SetJavaScriptEnabled")
    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);

        Window window = getWindow();
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
            window.addFlags(WindowManager.LayoutParams.FLAG_DRAWS_SYSTEM_BAR_BACKGROUNDS);
            window.setStatusBarColor(Color.parseColor("#07090e"));
            window.setNavigationBarColor(Color.parseColor("#07090e"));
        }

        rootContainer = new FrameLayout(this);
        rootContainer.setBackgroundColor(Color.parseColor("#07090e"));

        webView = new KurfaWebView(this);
        KurfaPlaybackService.attachWebView(webView);
        rootContainer.addView(webView, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT,
                ViewGroup.LayoutParams.MATCH_PARENT
        ));
        setContentView(rootContainer);

        configureCookies(webView);
        configureWebSettings(webView);

        webView.setScrollBarStyle(View.SCROLLBARS_INSIDE_OVERLAY);
        webView.setBackgroundColor(Color.parseColor("#07090e"));
        webView.setLayerType(View.LAYER_TYPE_HARDWARE, null);
        KurfaAndroidBridge androidBridge = new KurfaAndroidBridge();
        webView.addJavascriptInterface(androidBridge, "KurfaAndroidBridge");
        webView.addJavascriptInterface(androidBridge, "KurfaAndroid");
        submitNativeTask(KurfaNativeEngine::ensureLocalProxyStarted);

        webView.setWebChromeClient(new KurfaWebChromeClient());
        webView.setWebViewClient(new KurfaWebViewClient());
        webView.setDownloadListener(createDownloadListener());

        if (WebViewFeature.isFeatureSupported(WebViewFeature.DOCUMENT_START_SCRIPT)) {
            WebViewCompat.addDocumentStartJavaScript(
                    webView,
                    YOUTUBE_ZERO_AD_SHIELD_SCRIPT,
                    new HashSet<>(Arrays.asList(
                            "https://www.youtube.com",
                            "https://youtube.com",
                            "https://www.youtube-nocookie.com",
                            "https://youtube-nocookie.com"
                    ))
            );
        }

        // Offline cold start: restore "previously cached" marker before first load so
        // onReceivedError can decide between cached shell + small banner vs error page.
        loadPersistedOfflineState();
        createOfflineBanner();
        registerNetworkCallback();
        loadInitialUrl();
        if (Build.VERSION.SDK_INT >= 33) {
            try {
                if (checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED) {
                    android.content.SharedPreferences prefs = getSharedPreferences("kurfa_prefs", MODE_PRIVATE);
                    if (!prefs.getBoolean("notif_asked", false)) {
                        prefs.edit().putBoolean("notif_asked", true).apply();
                        requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, REQUEST_POST_NOTIFICATIONS);
                    }
                }
            } catch (Throwable ignored) {}
        }

        ApkAutoUpdater.checkInBackground(this, nativeExecutor, webView);
    }

    private void configureCookies(WebView view) {
        CookieManager cookieManager = CookieManager.getInstance();
        cookieManager.setAcceptCookie(true);
        cookieManager.setAcceptThirdPartyCookies(view, true);
    }

    @SuppressLint("SetJavaScriptEnabled")
    private void configureWebSettings(WebView view) {
        WebSettings settings = view.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setDatabaseEnabled(true);
        settings.setMediaPlaybackRequiresUserGesture(false);
        // Pin renderer priority: the platform default waives the renderer when
        // not visible, making it the LMK's first kill target the moment Chrome
        // opens. BOUND + not-waived ties renderer importance to the app
        // process, which the foreground playback service protects.
        try {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                view.setRendererPriorityPolicy(WebView.RENDERER_PRIORITY_BOUND, false);
            }
        } catch (Throwable ignored) {}
        settings.setMixedContentMode(WebSettings.MIXED_CONTENT_NEVER_ALLOW);
        settings.setAllowFileAccess(false);
        settings.setAllowContentAccess(false);
        settings.setCacheMode(WebSettings.LOAD_DEFAULT);
        settings.setUseWideViewPort(true);
        settings.setLoadWithOverviewMode(true);
        settings.setSupportZoom(false);
        settings.setBuiltInZoomControls(false);
    }

    // ------------------------------------------------------------------
    // Offline / connectivity helpers (cold-start cached shell + auto-retry)
    // ------------------------------------------------------------------
    private boolean isNetworkAvailable() {
        try {
            if (connectivityManager == null) {
                connectivityManager = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            }
            if (connectivityManager == null) return false;
            Network active = connectivityManager.getActiveNetwork();
            if (active == null) return false;
            NetworkCapabilities caps = connectivityManager.getNetworkCapabilities(active);
            if (caps == null) return false;
            boolean hasInternet = caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET);
            boolean validated = caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED);
            return hasInternet && validated;
        } catch (Throwable ignored) {
            return false;
        }
    }

    private void loadPersistedOfflineState() {
        try {
            SharedPreferences prefs = getSharedPreferences("kurfa_prefs", MODE_PRIVATE);
            hasLoadedAppShell = prefs.getBoolean(PREF_HAS_LOADED_SHELL, false);
            String stored = prefs.getString(PREF_LAST_SUCCESS_URL, TARGET_URL);
            if (stored != null && isHttpUrl(stored)) {
                lastSuccessfulUrl = stored;
            } else {
                lastSuccessfulUrl = TARGET_URL;
            }
        } catch (Throwable ignored) {
            hasLoadedAppShell = false;
            lastSuccessfulUrl = TARGET_URL;
        }
    }

    private void persistSuccessfulLoad(String url) {
        if (url == null || !isHttpUrl(url)) return;
        Uri parsed = Uri.parse(url);
        String host = parsed.getHost();
        if (host == null) return;
        if (!TRUSTED_BRIDGE_HOSTS.contains(host.toLowerCase(Locale.ROOT))) return;
        // Test origin must never become the persisted prod shell
        if (host.toLowerCase(Locale.ROOT).contains("kurfatest")) return;
        // Persist only the shell URL (origin + "/"); a 404 deep link such as
        // /kutuphane must never be recorded as the cached shell.
        url = parsed.getScheme() + "://" + host + "/";
        hasLoadedAppShell = true;
        lastSuccessfulUrl = url;
        try {
            getSharedPreferences("kurfa_prefs", MODE_PRIVATE).edit()
                    .putBoolean(PREF_HAS_LOADED_SHELL, true)
                    .putString(PREF_LAST_SUCCESS_URL, url)
                    .putLong(PREF_LAST_SUCCESS_AT, System.currentTimeMillis())
                    .apply();
        } catch (Throwable ignored) {}
    }

    private void registerNetworkCallback() {
        try {
            if (connectivityManager == null) {
                connectivityManager = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            }
            if (connectivityManager == null || networkCallback != null) return;
            networkCallback = new ConnectivityManager.NetworkCallback() {
                @Override public void onAvailable(Network network) {
                    mainHandler.post(MainActivity.this::handleNetworkAvailable);
                }
                @Override public void onCapabilitiesChanged(Network network, NetworkCapabilities caps) {
                    // onAvailable fires before the network is validated, so a retry started there
                    // can still fail and leave the app on the offline screen. Retry again as soon
                    // as the system confirms real internet, otherwise the orb stays up while the
                    // connection is actually usable.
                    if (caps == null) return;
                    if (!caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_INTERNET)) return;
                    if (!caps.hasCapability(NetworkCapabilities.NET_CAPABILITY_VALIDATED)) return;
                    mainHandler.post(MainActivity.this::handleNetworkAvailable);
                }
                @Override public void onLost(Network network) {
                    mainHandler.post(() -> {
                        if (isFinishing() || isDestroyed()) return;
                        pendingRetryOnReconnect = true;
                        // No banner over an active song: a transient signal loss while
                        // listening covered the player and auto-navigated 15s later.
                        if (!KurfaPlaybackService.isPlaying && hasLoadedAppShell && webView != null && pageLoadedInCurrentProcess) {
                            isShowingCachedShell = true;
                            showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
                        }
                    });
                }
            };
            connectivityManager.registerDefaultNetworkCallback(networkCallback);
        } catch (Throwable ignored) {}
    }

    private void handleNetworkAvailable() {
        if (isFinishing() || isDestroyed()) return;
        boolean shouldRetry = pendingRetryOnReconnect || isShowingCachedShell || isShowingErrorPage || isOfflineBannerVisible;
        if (!shouldRetry || webView == null) return;
        long now = System.currentTimeMillis();
        if (now - lastRetryAttemptAt < 2500L) return;
        lastRetryAttemptAt = now;
        // Connectivity is back and a usable shell is already running: do NOT reload. A reload
        // felt like an F5 and desynced the player bar from native playback (the audio kept
        // playing while the freshly reloaded UI showed the track as stopped). Only the offline
        // state is dropped; the web layer refetches on its own.
        // Never reload under an active song (full reload kills HTML5 audio and desyncs
        // the native player UI). Keep the retry armed while playing so it runs later.
        boolean playbackActive = KurfaPlaybackService.isPlaying;
        if ((pageLoadedInCurrentProcess && !isShowingErrorPage && !shellLibraryOpenFailed) || playbackActive) {
            if (!playbackActive) pendingRetryOnReconnect = false;
            isShowingCachedShell = false;
            try { webView.getSettings().setCacheMode(WebSettings.LOAD_DEFAULT); } catch (Throwable ignored) {}
            hideOfflineBanner();
            return;
        }
        retryLoadInternal();
    }

    private void unregisterNetworkCallback() {
        try {
            if (connectivityManager != null && networkCallback != null) {
                connectivityManager.unregisterNetworkCallback(networkCallback);
            }
        } catch (Throwable ignored) {}
        networkCallback = null;
    }

    private void retryLoadInternal() {
        if (webView == null || isFinishing() || isDestroyed()) return;
        try { webView.getSettings().setCacheMode(WebSettings.LOAD_DEFAULT); } catch (Throwable ignored) {}
        triedFallbackUrl = false;
        attemptedOfflineCacheLoad = false;
        activeWebOrigin = "https://kurfanova.github.io";
        String urlToLoad = (lastSuccessfulUrl != null && isHttpUrl(lastSuccessfulUrl)) ? lastSuccessfulUrl : TARGET_URL;
        if (urlToLoad.contains("kurfanova.kurfa.workers.dev")) {
            urlToLoad = TARGET_URL;
        }
        lastFailedUrl = urlToLoad;
        isShowingErrorPage = false;
        pendingRetryOnReconnect = false;
        lastRetryAttemptAt = System.currentTimeMillis();
        hideOfflineBanner();
        if (isShowingCachedShell) {
            isShowingCachedShell = false;
        }
        webView.loadUrl(urlToLoad);
    }

    private boolean isNetworkCompletelyAbsent() {
        try {
            if (connectivityManager == null) {
                connectivityManager = (ConnectivityManager) getSystemService(Context.CONNECTIVITY_SERVICE);
            }
            if (connectivityManager == null) return true;
            return connectivityManager.getActiveNetwork() == null;
        } catch (Throwable ignored) {
            return true;
        }
    }

    private void loadInitialUrl() {
        if (webView == null) return;
        boolean online = isNetworkAvailable();
        // Only take the offline path when there is genuinely no network. A network that exists
        // but is not validated yet (cold start, captive portal) must not raise the orb: that
        // put the banner on the black loading screen and it vanished again as soon as the
        // system validated the connection and the page reloaded. If such a load fails,
        // onReceivedError raises the banner instead.
        if (!online && hasLoadedAppShell) {
            try { webView.getSettings().setCacheMode(WebSettings.LOAD_CACHE_ELSE_NETWORK); } catch (Throwable ignored) {}
            isShowingCachedShell = true;
            pendingRetryOnReconnect = true;
            if (isNetworkCompletelyAbsent()) {
                // The Library is deliberately NOT opened here: the orb waits for a tap or the 15s
                // countdown, otherwise it disappeared the moment the cached shell committed.
                showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
            }
            String cachedUrl = (lastSuccessfulUrl != null && isHttpUrl(lastSuccessfulUrl)) ? lastSuccessfulUrl : TARGET_URL;
            webView.loadUrl(cachedUrl);
            return;
        }
        if (!online && !hasLoadedAppShell) {
            pendingRetryOnReconnect = true;
        }
        webView.loadUrl(TARGET_URL);
    }

    private void openLibraryInLoadedShell() {
        offlineLibraryGeneration++;
        openLibraryInLoadedShell(offlineLibraryGeneration, 0);
    }

    private void openLibraryInLoadedShell(final int generation, final int attempt) {
        if (webView == null || isFinishing() || isDestroyed()) return;
        if (generation != offlineLibraryGeneration) return;
        // Success is only reported once the Library pane is actually active. The old
        // check returned 'ok' after calling switchTab (or clicking the nav button, which
        // exists in static HTML even when app.js is dead), hiding the banner over a
        // dead shell with no way to recover.
        final String js = "(function(){try{if(typeof window.switchTab==='function'){window.switchTab('kutuphanem');}}catch(e){try{var b=document.querySelector('[data-tab=\"kutuphanem\"]');if(b)b.click();}catch(_){}}var p=document.getElementById('tab-kutuphanem');return (p&&p.classList.contains('active'))?'ok':'missing';})();";
        webView.evaluateJavascript(js, value -> {
            if (generation != offlineLibraryGeneration || isFinishing() || isDestroyed()) return;
            String result = value == null ? "" : value.replace("\"", "").trim();
            if ("ok".equals(result)) {
                offlineLibraryOpenAttempts = 0;
                shellLibraryOpenFailed = false;
                hideOfflineBanner();
                return;
            }
            // The deferred bundle may still be evaluating; retry briefly. Each chain
            // carries its own attempt count + generation, so overlapping chains from
            // impatient taps can no longer burn each other's retries or act stale.
            if (attempt < OFFLINE_LIBRARY_OPEN_MAX_ATTEMPTS) {
                offlineHandler.postDelayed(() -> openLibraryInLoadedShell(generation, attempt + 1), 400L);
            } else {
                shellLibraryOpenFailed = true;
                // Re-arm the auto-continue: previously the first failed attempt stopped
                // the orb forever (frozen ring, dead 15s promise) for that showing.
                offlineNavigating = false;
                if (offlineBannerRetryButton != null) offlineBannerRetryButton.setEnabled(true);
                if (offlineOrb != null && offlineBanner != null && offlineBanner.getVisibility() == View.VISIBLE) {
                    offlineOrb.start(OFFLINE_AUTO_CONTINUE_MS);
                }
            }
        });
    }

    private void navigateToLibraryOffline() {
        if (webView == null || isFinishing() || isDestroyed()) return;
        offlineLibraryOpenAttempts = 0;
        if (pageLoadedInCurrentProcess && !shellLibraryOpenFailed) {
            // The banner is dismissed by openLibraryInLoadedShell() only after the
            // Library tab is confirmed open, so a broken shell keeps a tap target.
            openLibraryInLoadedShell();
            return;
        }
        pendingLibraryOpenAfterCacheLoad = true;
        if (!isNetworkAvailable()) {
            pendingRetryOnReconnect = true;
            isShowingCachedShell = true;
            hideCustomView();
            try { webView.getSettings().setCacheMode(WebSettings.LOAD_CACHE_ELSE_NETWORK); } catch (Throwable ignored) {}
            showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
            // Every user-initiated attempt gets one fresh cached-shell retry. Clearing
            // the flag here prevents a stale true value from an earlier cycle from
            // sending the tap straight to the error page (which hid the banner again
            // and produced the orb flash on every retry).
            attemptedOfflineCacheLoad = false;
            String cachedUrl = (lastSuccessfulUrl != null && isHttpUrl(lastSuccessfulUrl)) ? lastSuccessfulUrl : TARGET_URL;
            webView.loadUrl(cachedUrl);
            return;
        }
        retryLoadInternal();
        pendingLibraryOpenAfterCacheLoad = true;
    }

    private int dpToPx(int dp) {
        float density = getResources().getDisplayMetrics().density;
        return Math.round(dp * density);
    }

private void createOfflineBanner() {
    if (offlineBanner != null || rootContainer == null) return;

    // Tam ekran şeffaf zemin: dokunmayı engeller, görününce arkayı bulanıklaştırır
    offlineBanner = new LinearLayout(this) {
        @Override
        protected void onVisibilityChanged(View changedView, int visibility) {
            super.onVisibilityChanged(changedView, visibility);
            if (changedView != this) return;
            if (visibility == View.VISIBLE) {
                offlineNavigating = false;
                offlineHintFinal = false;
                if (offlineBannerText != null) {
                    offlineBannerText.animate().cancel();
                    offlineBannerText.setText(offlineHintBase);
                }
                if (offlineBannerRetryButton != null) offlineBannerRetryButton.setEnabled(true);
                // Blur'un ilk karedeki yükü animasyonu yemesin diye giriş bir an gecikir
                applyBackdropBlur(true);
                postDelayed(() -> {
                    if (getVisibility() != View.VISIBLE || offlineNavigating) return;
                    playBannerEnter();
                    offlineOrb.start(OFFLINE_AUTO_CONTINUE_MS);
                }, 70);
            } else {
                if (offlineOrb != null) offlineOrb.stop();
                applyBackdropBlur(false);
            }
        }
    };
    offlineBanner.setOrientation(LinearLayout.VERTICAL);
    offlineBanner.setGravity(Gravity.CENTER);
    offlineBanner.setClickable(true);
    offlineBanner.setFocusable(true);
    offlineBanner.setClipChildren(false);
    offlineBanner.setClipToPadding(false);
    // Tap anywhere continues, not only the small orb square: touches elsewhere were
    // silently swallowed by this clickable full-screen container.
    offlineBanner.setOnTouchListener((v, event) -> {
        if (event.getActionMasked() == MotionEvent.ACTION_DOWN) {
            continueToLibrary(false);
            return true;
        }
        return false;
    });
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
        offlineBanner.setElevation(dpToPx(24));
        offlineBanner.setOutlineProvider(null);
    }
    offlineBanner.setOnApplyWindowInsetsListener((v, insets) -> {
        v.setPadding(insets.getSystemWindowInsetLeft(), insets.getSystemWindowInsetTop(),
                insets.getSystemWindowInsetRight(), insets.getSystemWindowInsetBottom());
        return insets;
    });

    // ---------- Sahne: tek bir view her şeyi çizer (tek saat, tek invalidate) ----------
    FrameLayout stage = new FrameLayout(this);
    stage.setClipChildren(false);
    stage.setClipToPadding(false);
    offlineBannerStage = stage;

    offlineOrb = new OfflineOrbView(this);
    offlineOrb.setListener(new OfflineOrbView.Listener() {
        @Override
        public void onCountdownTick(long remainingMs) {
            // Son 2 saniyede ipucu yazısı değişir
            if (remainingMs <= 2000 && !offlineHintFinal && offlineBannerText != null) {
                offlineHintFinal = true;
                swapHint("Kütüphaneye geçiliyor…");
            }
        }

        @Override
        public void onCountdownDone() {
            continueToLibrary(true); // 15 sn doldu: aynı animasyon + gerçek geçiş
        }
    });
    stage.addView(offlineOrb, new FrameLayout.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

    // Orb'un üstündeki görünmez dokunma alanı (orijinal offlineBannerRetryButton alanı korundu)
    offlineBannerRetryButton = new Button(this);
    offlineBannerRetryButton.setText("");
    offlineBannerRetryButton.setBackground(null);
    offlineBannerRetryButton.setMinWidth(0);
    offlineBannerRetryButton.setMinimumWidth(0);
    offlineBannerRetryButton.setMinHeight(0);
    offlineBannerRetryButton.setMinimumHeight(0);
    offlineBannerRetryButton.setPadding(0, 0, 0, 0);
    offlineBannerRetryButton.setContentDescription("Kütüphaneye git. 15 saniye içinde otomatik açılır.");
    if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.LOLLIPOP) {
        offlineBannerRetryButton.setStateListAnimator(null);
        offlineBannerRetryButton.setElevation(0f);
    }
    FrameLayout.LayoutParams btnP = new FrameLayout.LayoutParams(dpToPx(260), dpToPx(260));
    btnP.gravity = Gravity.CENTER;
    offlineBannerRetryButton.setLayoutParams(btnP);
    stage.addView(offlineBannerRetryButton);

    // Basılı tutarken orb yaylanarak küçülür ve geri sayım durur; bırakınca devam eder
    offlineBannerRetryButton.setOnTouchListener((v, event) -> {
        int action = event.getActionMasked();
        if (action == MotionEvent.ACTION_DOWN) {
            offlineOrb.setHeld(true);
            // Fire on press, not release: holding the orb used to freeze the countdown
            // and do nothing until the finger lifted, which read as a locked screen.
            continueToLibrary(false);
            return true;
        } else if (action == MotionEvent.ACTION_UP || action == MotionEvent.ACTION_CANCEL) {
            offlineOrb.setHeld(false);
            return true;
        }
        return false;
    });
    offlineBannerRetryButton.setOnClickListener(v -> continueToLibrary(false));

    // ---------- Başlık + ipucu ----------
    TextView title = new TextView(this);
    title.setText("İnternet yok");
    title.setTextColor(Color.WHITE);
    title.setTextSize(22f);
    title.setTypeface(Typeface.DEFAULT_BOLD);
    title.setGravity(Gravity.CENTER);
    LinearLayout.LayoutParams titleP = new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
    titleP.setMargins(0, -dpToPx(26), 0, dpToPx(6));
    title.setLayoutParams(titleP);
    offlineBannerTitle = title;

    offlineBannerText = new TextView(this);
    offlineBannerText.setText(offlineHintBase);
    offlineBannerText.setTextColor(Color.parseColor("#A0FFFFFF"));
    offlineBannerText.setTextSize(14f);
    offlineBannerText.setGravity(Gravity.CENTER);
    offlineBannerText.setLayoutParams(new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));

    offlineBanner.addView(stage, new LinearLayout.LayoutParams(dpToPx(260), dpToPx(260)));
    offlineBanner.addView(title);
    offlineBanner.addView(offlineBannerText);

    offlineBanner.setVisibility(View.GONE);
    rootContainer.addView(offlineBanner, new ViewGroup.LayoutParams(
            ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
    offlineBanner.bringToFront();
}

// ============ 4) Geçiş: tıklama da 15 sn otomatik geçiş de buradan geçer ============
private void continueToLibrary(boolean auto) {
    if (offlineNavigating) return;
    if (offlineBanner == null || offlineBanner.getVisibility() != View.VISIBLE) return;
    if (isFinishing() || isDestroyed()) return;

    if (auto && KurfaPlaybackService.isPlaying) {
        // The 15s countdown must never switch tabs/reload under an active song.
        hideOfflineBanner();
        return;
    }
    offlineNavigating = true;
    offlineBannerRetryButton.setEnabled(false);
    // Do not stop() the orb here: stop() froze the burst on its first invisible
    // frame. The countdown ends by itself (doneFired) and hide stops the orb.
    if (offlineOrb != null && !auto) offlineOrb.playBurst();
    if (!auto) offlineBannerRetryButton.performHapticFeedback(HapticFeedbackConstants.VIRTUAL_KEY);

    offlineHandler.postDelayed(() -> {
        if (isFinishing() || isDestroyed()) return;
        try {
            navigateToLibraryOffline();
        } catch (RuntimeException e) {
            // Örn. uygulama arka plandayken fragment işlemi: çökmesin, kullanıcı dokunarak tekrar dener
            Log.w("OfflineBanner", "Kütüphaneye geçiş başarısız", e);
            offlineNavigating = false;
            if (offlineBannerRetryButton != null) offlineBannerRetryButton.setEnabled(true);
        }
    }, 320);

    offlineHandler.postDelayed(() -> {
        offlineNavigating = false;
        if (offlineBannerRetryButton != null) offlineBannerRetryButton.setEnabled(true);
    }, 1500);
}

// ============ 5) İsteğe bağlı: ipucunu gerçek şarkı sayısına bağla ============
// Örnek: updateOfflineInfo(downloadedSongs.size());
public void updateOfflineInfo(int offlineSongCount) {
    offlineHintBase = offlineSongCount > 0
            ? "Dokun, indirdiğin " + offlineSongCount + " şarkıya geç"
            : "Dokun, kütüphaneye geç";
    if (offlineBannerText != null && !offlineHintFinal) offlineBannerText.setText(offlineHintBase);
}

// Activity kapanırken çağır: onDestroy() içine  releaseOfflineBanner();  ekle
public void releaseOfflineBanner() {
    offlineHandler.removeCallbacksAndMessages(null);
    if (offlineOrb != null) offlineOrb.stop();
}
// ============ 6) Giriş animasyonu, yazı geçişi, blur ============
private void playBannerEnter() {
    final float density = getResources().getDisplayMetrics().density;
    if (offlineBannerStage != null) {
        offlineBannerStage.animate().cancel();
        offlineBannerStage.setAlpha(0f);
        offlineBannerStage.animate().alpha(1f).setDuration(320)
                .setInterpolator(new DecelerateInterpolator(1.4f)).start();
    }
    View[] texts = {offlineBannerTitle, offlineBannerText};
    for (int i = 0; i < texts.length; i++) {
        View t = texts[i];
        if (t == null) continue;
        t.animate().cancel();
        t.setAlpha(0f);
        t.setTranslationY(12 * density);
        t.animate().alpha(1f).translationY(0f).setStartDelay(150 + i * 90L).setDuration(360)
                .setInterpolator(new DecelerateInterpolator(1.5f)).start();
    }
    if (offlineOrb != null) offlineOrb.playEnter(); // yaylanarak büyüme + çizginin çizilmesi
}

private void swapHint(String newText) {
    offlineBannerText.animate().cancel();
    offlineBannerText.animate().alpha(0f).setStartDelay(0).setDuration(140).withEndAction(() -> {
        offlineBannerText.setText(newText);
        offlineBannerText.animate().alpha(1f).setDuration(180).start();
    }).start();
}

private void applyBackdropBlur(boolean show) {
    if (rootContainer == null || offlineBanner == null) return;
    // The real RenderEffect blur was removed: it re-blurred the whole WebView surface on
    // every frame of the orb animation, which is what made the banner feel laggy (taps
    // included). A dim scrim reads the same and costs nothing per frame.
    offlineBanner.setBackgroundColor(show ? Color.parseColor("#CC060810") : Color.TRANSPARENT);
}



    private void showOfflineBanner(String message, boolean showRetry) {
        if (offlineBanner == null) createOfflineBanner();
        if (offlineBanner == null) return;
        // Single warning: the web layer no longer has its own offline banner,
        // so this native banner is the only one shown.
        if (message != null && offlineBannerText != null) offlineBannerText.setText(message);
        if (offlineBannerRetryButton != null) offlineBannerRetryButton.setVisibility(showRetry ? View.VISIBLE : View.GONE);
        offlineBanner.setVisibility(View.VISIBLE);
        isOfflineBannerVisible = true;
    }

    private final Runnable hideOfflineBannerRunnable = () -> {
        if (offlineBanner != null) offlineBanner.setVisibility(View.GONE);
        isOfflineBannerVisible = false;
    };

    private void hideOfflineBanner() {
        offlineLibraryGeneration++;
        if (offlineBanner != null) offlineBanner.setVisibility(View.GONE);
        isOfflineBannerVisible = false;
    }

    private boolean isRecoverableNetworkError(WebResourceError error) {
        if (error == null) return true;
        int code = error.getErrorCode();
        if (code == WebViewClient.ERROR_UNKNOWN || code == WebViewClient.ERROR_HOST_LOOKUP
                || code == WebViewClient.ERROR_CONNECT || code == WebViewClient.ERROR_IO
                || code == WebViewClient.ERROR_TIMEOUT || code == WebViewClient.ERROR_TOO_MANY_REQUESTS) {
            return true;
        }
        try {
            String desc = error.getDescription() != null ? error.getDescription().toString() : "";
            if (desc != null) {
                String lower = desc.toLowerCase(Locale.ROOT);
                if (lower.contains("disconnected") || lower.contains("name not resolved")
                        || lower.contains("connection reset") || lower.contains("connection refused")
                        || lower.contains("timeout") || lower.contains("unreachable") || lower.contains("offline")
                        || lower.contains("err_internet_disconnected") || lower.contains("err_name_not_resolved")
                        || lower.contains("err_cache_miss") || lower.contains("cache miss")) {
                    return true;
                }
            }
        } catch (Throwable ignored) {}
        return false;
    }

    // ------------------------------------------------------------------
    // Offline font fallback: serve Google Fonts from bundled APK assets.
    // The web layer loads Plus Jakarta Sans + Material Symbols Outlined from
    // fonts.googleapis.com / fonts.gstatic.com. Those hosts are not covered by
    // the PWA Service Worker (googleapis.com is bypassed), so without this the
    // cached shell would render icons as ligature text ("fa", "alt", ...) and
    // text in a fallback sans. Bundled assets under app/src/main/assets/fonts/
    // are the exact Google woff2 files; interception is by remote basename, so
    // online still renders the same glyphs, offline uses the local copies.
    // The CSS asset is the concatenation of the Plus Jakarta Sans (400-800)
    // and Material Symbols Outlined (FILL) Google CSS, hence every
    // fonts.gstatic.com URL it references exists in assets.
    // Bridge gating is untouched: font hosts are unrelated to
    // TRUSTED_BRIDGE_HOSTS / IN_APP_HOSTS / isTrustedBridgeOrigin().
    // ------------------------------------------------------------------
    private boolean isGoogleFontsRequest(Uri uri) {
        if (uri == null) return false;
        String host = uri.getHost();
        if (host == null) return false;
        String lowerHost = host.toLowerCase(Locale.ROOT);
        if (GOOGLE_FONTS_CSS_HOST.equals(lowerHost)) {
            return true;
        }
        if (GOOGLE_FONTS_FILE_HOST.equals(lowerHost)) {
            String path = uri.getPath();
            return path != null && path.toLowerCase(Locale.ROOT).endsWith(".woff2");
        }
        return false;
    }

    private WebResourceResponse handleGoogleFontsIntercept(Uri uri) {
        if (uri == null) return null;
        String host = uri.getHost();
        if (host == null) return null;
        String lowerHost = host.toLowerCase(Locale.ROOT);
        try {
            if (GOOGLE_FONTS_CSS_HOST.equals(lowerHost)) {
                InputStream is = getAssets().open(BUNDLED_FONTS_CSS_ASSET);
                Map<String, String> headers = new HashMap<>();
                headers.put("Cache-Control", "public, max-age=31536000, immutable");
                return new WebResourceResponse("text/css", "UTF-8", 200, "OK", headers, is);
            }
            if (GOOGLE_FONTS_FILE_HOST.equals(lowerHost)) {
                String path = uri.getPath();
                if (path == null) return null;
                String filename = path.substring(path.lastIndexOf('/') + 1);
                if (filename.isEmpty()) return null;
                if (!filename.matches("[A-Za-z0-9._-]+\\.woff2")) return null;
                try {
                    InputStream is = getAssets().open(BUNDLED_FONTS_ASSET_PREFIX + filename);
                    Map<String, String> headers = new HashMap<>();
                    headers.put("Cache-Control", "public, max-age=31536000, immutable");
                    headers.put("Access-Control-Allow-Origin", "*");
                    return new WebResourceResponse("font/woff2", null, 200, "OK", headers, is);
                } catch (IOException notInBundle) {
                    return null;
                }
            }
        } catch (Throwable ignored) {
            return null;
        }
        return null;
    }

    private static boolean isHttpUrl(String url) {
        if (url == null) return false;
        String lower = url.toLowerCase(Locale.ROOT);
        return lower.startsWith("http://") || lower.startsWith("https://");
    }

    private static boolean matchesHostOrSubdomain(String host, String domain) {
        return host.equals(domain) || host.endsWith("." + domain);
    }

    private boolean isAdRequest(Uri uri) {
        if (uri == null) return false;
        String scheme = uri.getScheme();
        if (scheme == null) return false;
        String lowerScheme = scheme.toLowerCase(Locale.ROOT);
        if (!"http".equals(lowerScheme) && !"https".equals(lowerScheme)) {
            return false;
        }

        String host = uri.getHost();
        if (host == null || host.isEmpty()) return false;
        String lowerHost = host.toLowerCase(Locale.ROOT);

        if (matchesHostOrSubdomain(lowerHost, "googlevideo.com")) {
            String query = uri.getEncodedQuery();
            if (query != null) {
                String lowerQuery = query.toLowerCase(Locale.ROOT);
                return lowerQuery.contains("oad=") || lowerQuery.contains("adformat=");
            }
            return false;
        }

        // Never interfere with app origin or Google Auth
        if (matchesHostOrSubdomain(lowerHost, "kurfanova.github.io")
                || matchesHostOrSubdomain(lowerHost, "kurfanova.kurfa.workers.dev")
                || matchesHostOrSubdomain(lowerHost, "accounts.google.com")) {
            return false;
        }

        for (String adHost : AD_HOSTS) {
            if (matchesHostOrSubdomain(lowerHost, adHost)) {
                return true;
            }
        }

        if (lowerHost.startsWith("adservice.google.")) {
            return true;
        }

        if (matchesHostOrSubdomain(lowerHost, "youtube.com")
                || matchesHostOrSubdomain(lowerHost, "youtube-nocookie.com")) {
            String path = uri.getPath();
            String query = uri.getEncodedQuery();
            if (path != null) {
                String lowerPath = path.toLowerCase(Locale.ROOT);
                if (lowerPath.equals("/pagead")
                        || lowerPath.startsWith("/pagead/")
                        || lowerPath.startsWith("/api/stats/ads")
                        || lowerPath.equals("/ptracking")
                        || lowerPath.startsWith("/ptracking/")
                        || lowerPath.equals("/get_midroll_info")
                        || lowerPath.startsWith("/get_midroll_info/")
                        || lowerPath.startsWith("/pcs/activeview")) {
                    return true;
                }
                if (lowerPath.startsWith("/api/stats/qoe") && query != null
                        && query.toLowerCase(Locale.ROOT).contains("ad")) {
                    return true;
                }
            }
        }

        return false;
    }

    private boolean isInAppHost(String host) {
        if (host == null || host.isEmpty()) return false;
        String lowerHost = host.toLowerCase(Locale.ROOT);
        for (String allowed : IN_APP_HOSTS) {
            if (matchesHostOrSubdomain(lowerHost, allowed)) {
                return true;
            }
        }
        return false;
    }

    private boolean isApkDownloadUri(Uri uri) {
        String host = uri.getHost() != null ? uri.getHost().toLowerCase(Locale.ROOT) : "";
        String path = uri.getPath() != null ? uri.getPath().toLowerCase(Locale.ROOT) : "";
        if (path.endsWith(".apk")) {
            return true;
        }
        if (matchesHostOrSubdomain(host, "github.com")
                || matchesHostOrSubdomain(host, "githubusercontent.com")) {
            return uri.toString().toLowerCase(Locale.ROOT).contains(".apk");
        }
        return false;
    }

    private boolean handleUrlNavigation(Uri uri, boolean isMainFrame, boolean hasGesture) {
        if (uri == null) return false;
        String scheme = uri.getScheme() != null ? uri.getScheme().toLowerCase(Locale.ROOT) : "";

        if ("kurfanova".equals(scheme) && "retry".equalsIgnoreCase(uri.getHost())) {
            retryLoadInternal();
            return true;
        }

        if ("kurfanova".equals(scheme) && "open-library".equalsIgnoreCase(uri.getHost())) {
            navigateToLibraryOffline();
            return true;
        }

        if ("about".equals(scheme) || "blob".equals(scheme) || "data".equals(scheme) || "javascript".equals(scheme)) {
            return false;
        }

        if (!"http".equals(scheme) && !"https".equals(scheme)) {
            if ("intent".equals(scheme)) {
                handleIntentScheme(uri.toString());
            } else {
                openExternalUri(uri);
            }
            return true;
        }

        if (isAdRequest(uri)) {
            return true;
        }

        if (isApkDownloadUri(uri)) {
            openExternalUri(uri);
            return true;
        }

        String host = uri.getHost();
        if (isInAppHost(host)) {
            return false;
        }

        // Allow internal subframe initialization unless the user explicitly tapped a link
        if (!isMainFrame && !hasGesture) {
            return false;
        }

        openExternalUri(uri);
        return true;
    }

    private void handleIntentScheme(String rawUrl) {
        try {
            Intent intent = Intent.parseUri(rawUrl, Intent.URI_INTENT_SCHEME);
            if (intent == null) return;
            intent.addCategory(Intent.CATEGORY_BROWSABLE);
            intent.setComponent(null);
            intent.setSelector(null);
            try {
                startActivity(intent);
            } catch (ActivityNotFoundException | SecurityException e) {
                String fallbackUrl = intent.getStringExtra("browser_fallback_url");
                if (fallbackUrl != null && isHttpUrl(fallbackUrl)) {
                    handleUrlNavigation(Uri.parse(fallbackUrl), true, true);
                }
            }
        } catch (URISyntaxException ignored) {
        }
    }

    private void openExternalUri(Uri uri) {
        if (uri == null) return;
        try {
            Intent intent = new Intent(Intent.ACTION_VIEW, uri);
            intent.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
            startActivity(intent);
        } catch (ActivityNotFoundException | SecurityException ignored) {
        }
    }

    private WebResourceResponse createEmptyResponse() {
        return new WebResourceResponse(
                "text/plain",
                "UTF-8",
                new ByteArrayInputStream(new byte[0])
        );
    }

    private DownloadListener createDownloadListener() {
        return (url, userAgent, contentDisposition, mimetype, contentLength) -> {
            if (url == null || url.trim().isEmpty()) {
                return;
            }
            if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q
                    && checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE)
                    != PackageManager.PERMISSION_GRANTED) {
                pendingDownload = new PendingDownload(url, userAgent, contentDisposition, mimetype);
                requestPermissions(
                        new String[]{Manifest.permission.WRITE_EXTERNAL_STORAGE},
                        REQUEST_WRITE_STORAGE
                );
                return;
            }
            executeDownload(url, userAgent, contentDisposition, mimetype);
        };
    }

    private void executeDownload(String url, String userAgent, String contentDisposition, String mimetype) {
        String trimmed = url.trim();
        if (trimmed.startsWith("blob:")) {
            downloadBlobUrl(trimmed, contentDisposition, mimetype);
            return;
        }
        if (trimmed.startsWith("data:")) {
            String fileName = guessSafeFileName(trimmed, contentDisposition, mimetype, "kurfanova-dosya");
            saveDataUrlToDownloads(trimmed, fileName, mimetype);
            return;
        }
        if (!isHttpUrl(trimmed)) {
            openExternalUri(Uri.parse(trimmed));
            return;
        }

        String fileName = guessSafeFileName(trimmed, contentDisposition, mimetype, "kurfanova-indirilen");
        try {
            DownloadManager downloadManager = (DownloadManager) getSystemService(DOWNLOAD_SERVICE);
            if (downloadManager == null) {
                openExternalUri(Uri.parse(trimmed));
                return;
            }
            DownloadManager.Request request = new DownloadManager.Request(Uri.parse(trimmed));
            if (mimetype != null && !mimetype.trim().isEmpty()) {
                request.setMimeType(mimetype);
            }
            String cookies = CookieManager.getInstance().getCookie(trimmed);
            if (cookies != null && !cookies.isEmpty()) {
                request.addRequestHeader("Cookie", cookies);
            }
            if (userAgent != null && !userAgent.isEmpty()) {
                request.addRequestHeader("User-Agent", userAgent);
            }
            request.setTitle(fileName);
            request.setDescription("Kurfanova M\u00fczik indiriliyor");
            request.setNotificationVisibility(DownloadManager.Request.VISIBILITY_VISIBLE_NOTIFY_COMPLETED);
            request.setDestinationInExternalPublicDir(Environment.DIRECTORY_DOWNLOADS, fileName);
            downloadManager.enqueue(request);
            Toast.makeText(this, "\u0130ndirme ba\u015flat\u0131ld\u0131: " + fileName, Toast.LENGTH_SHORT).show();
        } catch (Exception e) {
            openExternalUri(Uri.parse(trimmed));
        }
    }

    private void downloadBlobUrl(String blobUrl, String contentDisposition, String mimetype) {
        if (webView == null) return;
        String fileName = guessSafeFileName(blobUrl, contentDisposition, mimetype, "kurfamuzik-yedek.json");
        String safeMime = (mimetype != null && !mimetype.trim().isEmpty()) ? mimetype.trim() : "application/octet-stream";
        String script = "(function(){"
                + "fetch(" + JSONObject.quote(blobUrl) + ")"
                + ".then(function(r){if(!r.ok){throw new Error('fetch');}return r.blob();})"
                + ".then(function(b){"
                + "var fr=new FileReader();"
                + "fr.onloadend=function(){"
                + "if(window.KurfaAndroidBridge&&typeof fr.result==='string'){"
                + "window.KurfaAndroidBridge.saveDataUrl(fr.result," + JSONObject.quote(fileName) + "," + JSONObject.quote(safeMime) + ");"
                + "}"
                + "};"
                + "fr.readAsDataURL(b);"
                + "})"
                + ".catch(function(){"
                + "if(window.KurfaAndroidBridge){window.KurfaAndroidBridge.onBlobDownloadFailed();}"
                + "});"
                + "})();";
        webView.evaluateJavascript(script, null);
    }

    private String guessSafeFileName(String url, String contentDisposition, String mimetype, String fallbackBase) {
        String guessed = URLUtil.guessFileName(url, contentDisposition, mimetype);
        if (TextUtils.isEmpty(guessed)
                || guessed.startsWith("downloadfile")
                || guessed.equals(".bin")) {
            String ext = null;
            if (mimetype != null && !mimetype.trim().isEmpty()) {
                ext = MimeTypeMap.getSingleton().getExtensionFromMimeType(mimetype.trim().toLowerCase(Locale.ROOT));
            }
            if ("application/json".equalsIgnoreCase(mimetype) || "json".equalsIgnoreCase(ext)) {
                guessed = "kurfamuzik-yedek.json";
            } else if (!TextUtils.isEmpty(ext) && !fallbackBase.endsWith("." + ext)) {
                guessed = fallbackBase + "." + ext;
            } else {
                guessed = fallbackBase;
            }
        }
        String sanitized = sanitizeFileName(guessed);
        return sanitized.isEmpty() ? "kurfanova-dosya" : sanitized;
    }

    private void saveDataUrlToDownloads(String dataUrl, String rawFileName, String fallbackMime) {
        if (dataUrl == null || !dataUrl.startsWith("data:")) {
            return;
        }
        int commaIndex = dataUrl.indexOf(',');
        if (commaIndex <= 5) {
            return;
        }

        String header = dataUrl.substring(5, commaIndex);
        String payload = dataUrl.substring(commaIndex + 1);
        String lowerHeader = header.toLowerCase(Locale.ROOT);
        boolean isBase64 = lowerHeader.endsWith(";base64") || lowerHeader.equals("base64");

        String extractedMime = header;
        int semiIndex = header.indexOf(';');
        if (semiIndex >= 0) {
            extractedMime = header.substring(0, semiIndex);
        }
        String resolvedMime = !TextUtils.isEmpty(extractedMime)
                ? extractedMime
                : (!TextUtils.isEmpty(fallbackMime) ? fallbackMime : "application/octet-stream");

        byte[] bytes;
        try {
            if (isBase64) {
                bytes = Base64.decode(payload, Base64.DEFAULT);
            } else {
                bytes = Uri.decode(payload).getBytes(StandardCharsets.UTF_8);
            }
        } catch (IllegalArgumentException e) {
            return;
        }

        if (bytes.length == 0 || bytes.length > MAX_DATA_DOWNLOAD_BYTES) {
            return;
        }

        String fileName = sanitizeFileName(rawFileName);
        if (TextUtils.isEmpty(fileName)) {
            fileName = "kurfanova-dosya";
        }
        if ("application/json".equalsIgnoreCase(resolvedMime) && !fileName.toLowerCase(Locale.ROOT).endsWith(".json")) {
            fileName = fileName + ".json";
        } else if (!fileName.contains(".")) {
            String ext = MimeTypeMap.getSingleton().getExtensionFromMimeType(resolvedMime.toLowerCase(Locale.ROOT));
            if (!TextUtils.isEmpty(ext)) {
                fileName = fileName + "." + ext;
            }
        }

        boolean saved;
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            saved = writeDownloadMediaStore(bytes, fileName, resolvedMime);
        } else {
            saved = writeDownloadLegacy(bytes, fileName, resolvedMime);
        }

        final String finalName = fileName;
        final boolean wasSaved = saved;
        runOnUiThread(() -> Toast.makeText(
                MainActivity.this,
                wasSaved ? ("\u0130ndirildi: " + finalName) : "Dosya kaydedilemedi.",
                Toast.LENGTH_SHORT
        ).show());
    }

    private static String sanitizeFileName(String raw) {
        if (raw == null) return "";
        String sanitized = raw.replaceAll("[\\\\/:*?\"<>|\\r\\n\\t]", "_").trim();
        while (sanitized.startsWith(".")) {
            sanitized = sanitized.substring(1);
        }
        return sanitized;
    }

    private boolean writeDownloadMediaStore(byte[] bytes, String fileName, String mimeType) {
        if (Build.VERSION.SDK_INT < Build.VERSION_CODES.Q) {
            return false;
        }
        ContentResolver resolver = getContentResolver();
        ContentValues values = new ContentValues();
        values.put(MediaStore.Downloads.DISPLAY_NAME, fileName);
        values.put(MediaStore.Downloads.MIME_TYPE, mimeType);
        values.put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS);
        values.put(MediaStore.Downloads.IS_PENDING, 1);

        Uri itemUri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
        if (itemUri == null) {
            return false;
        }
        try (OutputStream out = resolver.openOutputStream(itemUri)) {
            if (out == null) {
                resolver.delete(itemUri, null, null);
                return false;
            }
            out.write(bytes);
            out.flush();
            values.clear();
            values.put(MediaStore.Downloads.IS_PENDING, 0);
            resolver.update(itemUri, values, null, null);
            return true;
        } catch (IOException | SecurityException e) {
            resolver.delete(itemUri, null, null);
            return false;
        }
    }

    @SuppressWarnings("deprecation")
    private boolean writeDownloadLegacy(byte[] bytes, String fileName, String mimeType) {
        if (checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) {
            return false;
        }
        File downloadsDir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
        if (downloadsDir == null) {
            return false;
        }
        if (!downloadsDir.exists() && !downloadsDir.mkdirs()) {
            return false;
        }
        File targetFile = resolveUniqueFile(downloadsDir, fileName);
        try (FileOutputStream fos = new FileOutputStream(targetFile)) {
            fos.write(bytes);
            fos.flush();
        } catch (IOException | SecurityException e) {
            return false;
        }
        MediaScannerConnection.scanFile(
                this,
                new String[]{targetFile.getAbsolutePath()},
                new String[]{mimeType},
                null
        );
        return true;
    }

    private String streamDownloadToDevice(
            KurfaNativeEngine.ResolvedAudio media,
            String fileName,
            String mimeType,
            KurfaNativeEngine.DownloadProgressListener progressCb,
            long[] bytesOut
    ) throws IOException {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.Q) {
            ContentResolver resolver = getContentResolver();
            ContentValues values = new ContentValues();
            values.put(MediaStore.Downloads.DISPLAY_NAME, fileName);
            values.put(MediaStore.Downloads.MIME_TYPE, mimeType);
            values.put(MediaStore.Downloads.RELATIVE_PATH, Environment.DIRECTORY_DOWNLOADS);
            values.put(MediaStore.Downloads.IS_PENDING, 1);

            Uri itemUri = resolver.insert(MediaStore.Downloads.EXTERNAL_CONTENT_URI, values);
            if (itemUri == null) throw new IOException("İndirilenler klasöründe dosya oluşturulamadı");
            try (OutputStream out = resolver.openOutputStream(itemUri)) {
                if (out == null) {
                    resolver.delete(itemUri, null, null);
                    throw new IOException("Dosya akışı açılamadı");
                }
                long bytes = KurfaNativeEngine.downloadStreamChunked(media, out, progressCb);
                values.clear();
                values.put(MediaStore.Downloads.IS_PENDING, 0);
                resolver.update(itemUri, values, null, null);
                bytesOut[0] = bytes;
                return itemUri.toString();
            } catch (IOException | SecurityException e) {
                try { resolver.delete(itemUri, null, null); } catch (Exception ignored) {}
                if (e instanceof IOException) throw (IOException) e;
                throw new IOException(e.getMessage() != null ? e.getMessage() : "Depolama izni hatası");
            }
        }

        if (checkSelfPermission(Manifest.permission.WRITE_EXTERNAL_STORAGE) != PackageManager.PERMISSION_GRANTED) {
            throw new IOException("Depolama izni verilmedi");
        }
        File downloadsDir = Environment.getExternalStoragePublicDirectory(Environment.DIRECTORY_DOWNLOADS);
        if (downloadsDir == null || (!downloadsDir.exists() && !downloadsDir.mkdirs())) {
            throw new IOException("İndirilenler klasörü bulunamadı");
        }
        File targetFile = resolveUniqueFile(downloadsDir, fileName);
        long bytes;
        try (FileOutputStream fos = new FileOutputStream(targetFile)) {
            bytes = KurfaNativeEngine.downloadStreamChunked(media, fos, progressCb);
        } catch (IOException | SecurityException e) {
            try { if (targetFile.exists()) targetFile.delete(); } catch (Exception ignored) {}
            if (e instanceof IOException) throw (IOException) e;
            throw new IOException(e.getMessage() != null ? e.getMessage() : "Yazma hatası");
        }
        MediaScannerConnection.scanFile(
                this,
                new String[]{targetFile.getAbsolutePath()},
                new String[]{mimeType},
                null
        );
        bytesOut[0] = bytes;
        return Uri.fromFile(targetFile).toString();
    }

    private static File resolveUniqueFile(File directory, String fileName) {
        File candidate = new File(directory, fileName);
        if (!candidate.exists()) {
            return candidate;
        }
        int dot = fileName.lastIndexOf('.');
        String base = dot > 0 ? fileName.substring(0, dot) : fileName;
        String ext = dot > 0 ? fileName.substring(dot) : "";
        for (int i = 1; i < 1000; i++) {
            File next = new File(directory, base + " (" + i + ")" + ext);
            if (!next.exists()) {
                return next;
            }
        }
        return new File(directory, base + "_" + System.currentTimeMillis() + ext);
    }

    private void showOfflineErrorPage(WebView view, int errorCode, String description) {
        // The full-screen orb banner must not stay on top of the error page:
        // it would cover the error page and its buttons forever (the old
        // small banner auto-hid after 4s, the orb banner never does).
        hideOfflineBanner();
        isShowingErrorPage = true;
        isShowingCachedShell = false;
        boolean hasShell = hasLoadedAppShell;
        String safeCode = escapeHtml(buildErrorSummary(errorCode, description));
        String html = "<!DOCTYPE html>"
                + "<html lang=\"tr\">"
                + "<head>"
                + "<meta charset=\"UTF-8\">"
                + "<meta name=\"viewport\" content=\"width=device-width,initial-scale=1.0,maximum-scale=1.0,user-scalable=no\">"
                + "<title>Baglanti Kurulamadi</title>"
                + "<style>"
                + "*{box-sizing:border-box;margin:0;padding:0}"
                + "html,body{height:100%;background:#07090e;color:#f3f4f6;font-family:-apple-system,BlinkMacSystemFont,'Segoe UI',Roboto,sans-serif;-webkit-font-smoothing:antialiased}"
                + ".wrap{min-height:100%;display:flex;align-items:center;justify-content:center;padding:24px}"
                + ".card{width:100%;max-width:380px;background:#0e121a;border:1px solid rgba(255,255,255,0.10);border-radius:24px;padding:32px 24px;text-align:center;box-shadow:0 24px 60px rgba(0,0,0,0.55)}"
                + ".icon-box{width:64px;height:64px;margin:0 auto 20px;border-radius:18px;background:rgba(255,32,86,0.12);border:1px solid rgba(255,32,86,0.28);display:flex;align-items:center;justify-content:center}"
                + "h1{font-size:20px;font-weight:700;letter-spacing:-0.01em;margin-bottom:10px;color:#ffffff}"
                + "p{font-size:14px;line-height:1.55;color:#9ca3af;margin-bottom:18px}"
                + ".err-code{display:inline-block;padding:5px 10px;border-radius:99px;background:rgba(255,255,255,0.05);border:1px solid rgba(255,255,255,0.08);font-family:monospace;font-size:11px;color:#9ca3af;margin-bottom:22px}"
                + ".btn{width:100%;height:48px;border:none;border-radius:14px;background:#ff2056;color:#ffffff;font-size:15px;font-weight:700;cursor:pointer;letter-spacing:0.01em}"
                + ".btn:active{opacity:0.88;transform:scale(0.98)}"
                + ".btn-secondary{width:100%;height:48px;margin-top:10px;border-radius:14px;background:transparent;color:#f3f4f6;font-size:15px;font-weight:700;cursor:pointer;letter-spacing:0.01em;border:1px solid rgba(255,255,255,0.18)}"
                + ".btn-secondary:active{opacity:0.88;transform:scale(0.98)}"
                + "</style>"
                + "</head>"
                + "<body>"
                + "<div class=\"wrap\">"
                + "<div class=\"card\">"
                + "<div class=\"icon-box\">"
                + "<svg width=\"30\" height=\"30\" viewBox=\"0 0 24 24\" fill=\"none\" stroke=\"#ff2056\" stroke-width=\"2\" stroke-linecap=\"round\" stroke-linejoin=\"round\">"
                + "<line x1=\"1\" y1=\"1\" x2=\"23\" y2=\"23\"></line>"
                + "<path d=\"M16.72 11.06A10.94 10.94 0 0 1 19 12.55\"></path>"
                + "<path d=\"M5 12.55a10.94 10.94 0 0 1 5.17-2.39\"></path>"
                + "<path d=\"M10.71 5.05A16 16 0 0 1 22.58 9\"></path>"
                + "<path d=\"M1.42 9a15.91 15.91 0 0 1 4.7-2.88\"></path>"
                + "<path d=\"M8.53 16.11a6 6 0 0 1 6.95 0\"></path>"
                + "<line x1=\"12\" y1=\"20\" x2=\"12.01\" y2=\"20\"></line>"
                + "</svg>"
                + "</div>"
                + "<h1>Ba\u011flant\u0131 Kurulamad\u0131</h1>"
                + "<p>K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.</p>"
                + "<div class=\"err-code\">" + safeCode + "</div>"
                + "<button type=\"button\" class=\"btn\" onclick=\"retryConnection()\">Tekrar Dene</button>"
                + (hasShell ? "<button type=\"button\" class=\"btn-secondary\" onclick=\"openLibraryConnection()\">K\u00fct\u00fcphaneye d\u00f6n</button>" : "")
                + "</div>"
                + "</div>"
                + "<script>"
                + "function retryConnection(){"
                + "if(window.KurfaAndroidBridge&&typeof window.KurfaAndroidBridge.retryLoad==='function'){"
                + "window.KurfaAndroidBridge.retryLoad();"
                + "}else{"
                + "window.location.href='kurfanova://retry';"
                + "}"
                + "}"
                + "function openLibraryConnection(){"
                + "if(window.KurfaAndroidBridge&&typeof window.KurfaAndroidBridge.openLibraryOffline==='function'){"
                + "window.KurfaAndroidBridge.openLibraryOffline();"
                + "}else if(window.KurfaAndroid&&typeof window.KurfaAndroid.openLibraryOffline==='function'){"
                + "window.KurfaAndroid.openLibraryOffline();"
                + "}else{"
                + "window.location.href='kurfanova://open-library';"
                + "}"
                + "}"
                + "</script>"
                + "</body>"
                + "</html>";
        view.loadDataWithBaseURL(null, html, "text/html", "UTF-8", null);
    }

    private static String buildErrorSummary(int errorCode, String description) {
        if (description != null && !description.trim().isEmpty()) {
            return description.trim() + " (" + errorCode + ")";
        }
        return "Hata Kodu: " + errorCode;
    }

    private static String escapeHtml(String input) {
        if (input == null) return "";
        return input.replace("&", "&amp;")
                .replace("<", "&lt;")
                .replace(">", "&gt;")
                .replace("\"", "&quot;")
                .replace("'", "&#39;");
    }

    private void hideCustomView() {
        if (customView == null) {
            return;
        }
        if (fullscreenContainer != null) {
            fullscreenContainer.removeAllViews();
            if (rootContainer != null) {
                rootContainer.removeView(fullscreenContainer);
            }
            fullscreenContainer = null;
        }
        exitImmersiveMode();
        if (customViewCallback != null) {
            try {
                customViewCallback.onCustomViewHidden();
            } catch (Exception ignored) {
            }
            customViewCallback = null;
        }
        customView = null;
    }

    private void enterImmersiveMode() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            WindowInsetsController controller = getWindow().getInsetsController();
            if (controller != null) {
                controller.hide(WindowInsets.Type.statusBars() | WindowInsets.Type.navigationBars());
                controller.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
            }
        } else {
            enterImmersiveLegacy();
        }
    }

    private void exitImmersiveMode() {
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
            WindowInsetsController controller = getWindow().getInsetsController();
            if (controller != null) {
                controller.show(WindowInsets.Type.statusBars() | WindowInsets.Type.navigationBars());
            }
        } else {
            exitImmersiveLegacy();
        }
    }

    @SuppressWarnings("deprecation")
    private void enterImmersiveLegacy() {
        View decor = getWindow().getDecorView();
        originalSystemUiVisibility = decor.getSystemUiVisibility();
        decor.setSystemUiVisibility(
                View.SYSTEM_UI_FLAG_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                        | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                        | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                        | View.SYSTEM_UI_FLAG_LAYOUT_STABLE
        );
    }

    @SuppressWarnings("deprecation")
    private void exitImmersiveLegacy() {
        getWindow().getDecorView().setSystemUiVisibility(originalSystemUiVisibility);
    }

    private final class KurfaWebChromeClient extends WebChromeClient {
        @Override
        public void onShowCustomView(View view, CustomViewCallback callback) {
            if (customView != null) {
                hideCustomView();
            }
            customView = view;
            customViewCallback = callback;

            fullscreenContainer = new FrameLayout(MainActivity.this);
            fullscreenContainer.setBackgroundColor(Color.BLACK);
            fullscreenContainer.setClickable(true);
            fullscreenContainer.setFocusable(true);
            fullscreenContainer.addView(view, new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    Gravity.CENTER
            ));
            rootContainer.addView(fullscreenContainer, new FrameLayout.LayoutParams(
                    ViewGroup.LayoutParams.MATCH_PARENT,
                    ViewGroup.LayoutParams.MATCH_PARENT
            ));
            enterImmersiveMode();
        }

        @Override
        public void onHideCustomView() {
            hideCustomView();
        }

        @Override
        public Bitmap getDefaultVideoPoster() {
            return Bitmap.createBitmap(1, 1, Bitmap.Config.ARGB_8888);
        }

        @Override
        public boolean onShowFileChooser(
                WebView view,
                ValueCallback<Uri[]> filePathCallback,
                FileChooserParams fileChooserParams
        ) {
            if (fileUploadCallback != null) {
                fileUploadCallback.onReceiveValue(null);
            }
            fileUploadCallback = filePathCallback;
            try {
                Intent intent = fileChooserParams.createIntent();
                startActivityForResult(intent, REQUEST_FILE_CHOOSER);
                return true;
            } catch (ActivityNotFoundException | SecurityException e) {
                fileUploadCallback = null;
                return false;
            }
        }
    }

    private final class KurfaWebViewClient extends WebViewClient {
        @Override
        public boolean shouldOverrideUrlLoading(WebView view, WebResourceRequest request) {
            if (request == null || request.getUrl() == null) {
                return false;
            }
            return handleUrlNavigation(request.getUrl(), request.isForMainFrame(), request.hasGesture());
        }

        @SuppressWarnings("deprecation")
        @Override
        public boolean shouldOverrideUrlLoading(WebView view, String url) {
            if (url == null || url.isEmpty()) {
                return false;
            }
            return handleUrlNavigation(Uri.parse(url), true, true);
        }

        @Override
        public void onPageFinished(WebView view, String url) {
            sRendererGoneRecreating = false;
            super.onPageFinished(view, url);
            if (url == null || !(url.startsWith("http://") || url.startsWith("https://"))) return;
            Uri parsed = Uri.parse(url);
            String host = parsed.getHost();
            if (host == null || !TRUSTED_BRIDGE_HOSTS.contains(host.toLowerCase(Locale.ROOT))) {
                currentPageUrl = url;
                return;
            }
            // Trusted app shell committed (live or from WebView/Service-Worker cache).
            currentPageUrl = url;
            pageLoadedInCurrentProcess = true;
            attemptedOfflineCacheLoad = false;
            persistSuccessfulLoad(url);
            if (isNetworkAvailable()) {
                try { view.getSettings().setCacheMode(WebSettings.LOAD_DEFAULT); } catch (Throwable ignored) {}
                isShowingCachedShell = false;
                isShowingErrorPage = false;
                pendingRetryOnReconnect = false;
                shellLibraryOpenFailed = false;
                hideOfflineBanner();
                if (pendingLibraryOpenAfterCacheLoad) {
                    pendingLibraryOpenAfterCacheLoad = false;
                    offlineLibraryOpenAttempts = 0;
                    openLibraryInLoadedShell();
                }
                // A fresh page starts with JS assuming "not playing"; push the real
                // native state shortly after commit or the UI desyncs from the audio.
                if (KurfaPlaybackService.isNativeExoActive()) {
                    offlineHandler.postDelayed(() -> {
                        if (!isFinishing() && !isDestroyed() && KurfaPlaybackService.isNativeExoActive()) {
                            KurfaPlaybackService.syncNativeExoState();
                        }
                    }, 600L);
                }
            } else {
                isShowingCachedShell = true;
                isShowingErrorPage = false;
                pendingRetryOnReconnect = true;
                try { view.getSettings().setCacheMode(WebSettings.LOAD_CACHE_ELSE_NETWORK); } catch (Throwable ignored) {}
                // Offline: the banner outlives the page commit and is dismissed only when the
                // Library is confirmed open. A spontaneous load (cold start, cached retry)
                // keeps the orb up and waits for a tap or the 15s countdown; only a
                // user-initiated navigation opens the Library by itself.
                showOfflineBanner(null, true);
                if (pendingLibraryOpenAfterCacheLoad) {
                    pendingLibraryOpenAfterCacheLoad = false;
                    offlineLibraryOpenAttempts = 0;
                    openLibraryInLoadedShell();
                }
            }
        }

        @Override
        public boolean onRenderProcessGone(WebView view, RenderProcessGoneDetail detail) {
            // Without this override Android kills the whole process (playback service
            // included) when the Chromium renderer dies. Detach/destroy the dead view
            // and recreate the activity; the started playback service survives that.
            try {
                Log.w("KurfaWebView", "Renderer gone (didCrash=" + (detail != null && detail.didCrash()) + "), recreating activity");
            } catch (Throwable ignored) {}
            try {
                if (view != null && view.getParent() instanceof ViewGroup) {
                    ((ViewGroup) view.getParent()).removeView(view);
                }
                if (view != null) view.destroy();
            } catch (Throwable ignored) {}
            sRendererGoneRecreating = true;
            if (!isFinishing() && !isDestroyed()) {
                try { recreate(); } catch (Throwable ignored) {}
            }
            return true;
        }

        @Override
        public WebResourceResponse shouldInterceptRequest(WebView view, WebResourceRequest request) {
            if (request != null && request.getUrl() != null) {
                if (isGoogleFontsRequest(request.getUrl())) {
                    WebResourceResponse fontsResponse = handleGoogleFontsIntercept(request.getUrl());
                    if (fontsResponse != null) return fontsResponse;
                }
                String localMediaId = extractLocalAudioMediaId(request.getUrl());
                if (localMediaId != null) {
                    return handleLocalDeviceAudioIntercept(localMediaId, request.getMethod(), request.getRequestHeaders());
                }
                String albumArtId = extractAlbumArtId(request.getUrl());
                if (albumArtId != null) {
                    return handleAlbumArtIntercept(albumArtId, request.getMethod());
                }
                String nativeVid = KurfaNativeEngine.extractVideoIdFromNativeAudioUri(request.getUrl());
                if (nativeVid != null) {
                    try {
                        return KurfaNativeEngine.handleNativeAudioIntercept(
                                nativeVid,
                                request.getMethod(),
                                request.getRequestHeaders()
                        );
                    } catch (Throwable ignored) {
                        return null;
                    }
                }
                String nativeClipVid = KurfaNativeEngine.extractVideoIdFromNativeVideoUri(request.getUrl());
                if (nativeClipVid != null) {
                    try {
                        return KurfaNativeEngine.handleNativeVideoIntercept(
                                nativeClipVid,
                                request.getMethod(),
                                request.getRequestHeaders()
                        );
                    } catch (Throwable ignored) {
                        return null;
                    }
                }
                if (isAdRequest(request.getUrl())) {
                    return createEmptyResponse();
                }
            }
            return super.shouldInterceptRequest(view, request);
        }

        @SuppressWarnings("deprecation")
        @Override
        public WebResourceResponse shouldInterceptRequest(WebView view, String url) {
            if (isHttpUrl(url)) {
                Uri parsed = Uri.parse(url);
                if (isGoogleFontsRequest(parsed)) {
                    WebResourceResponse fontsResponse = handleGoogleFontsIntercept(parsed);
                    if (fontsResponse != null) return fontsResponse;
                }
                String localMediaId = extractLocalAudioMediaId(parsed);
                if (localMediaId != null) {
                    return handleLocalDeviceAudioIntercept(localMediaId, "GET", null);
                }
                String albumArtId = extractAlbumArtId(parsed);
                if (albumArtId != null) {
                    return handleAlbumArtIntercept(albumArtId, "GET");
                }
                String nativeVid = KurfaNativeEngine.extractVideoIdFromNativeAudioUri(parsed);
                if (nativeVid != null) {
                    return KurfaNativeEngine.handleNativeAudioIntercept(nativeVid, "GET", null);
                }
                String nativeClipVid = KurfaNativeEngine.extractVideoIdFromNativeVideoUri(parsed);
                if (nativeClipVid != null) {
                    return KurfaNativeEngine.handleNativeVideoIntercept(nativeClipVid, "GET", null);
                }
                if (isAdRequest(parsed)) {
                    return createEmptyResponse();
                }
            }
            return super.shouldInterceptRequest(view, url);
        }

        @Override
        public void onReceivedError(WebView view, WebResourceRequest request, WebResourceError error) {
            if (request == null || !request.isForMainFrame() || request.getUrl() == null) {
                return;
            }
            Uri failedUri = request.getUrl();
            String urlString = failedUri.toString();
            if (!isHttpUrl(urlString)) {
                return;
            }
            String desc = (error != null && error.getDescription() != null)
                    ? error.getDescription().toString() : "";
            if ("net::ERR_ABORTED".equalsIgnoreCase(desc)) {
                return;
            }
            boolean recoverable = isRecoverableNetworkError(error);
            boolean online = isNetworkAvailable();
            int code = error != null ? error.getErrorCode() : ERROR_UNKNOWN;
            if (recoverable && !online) {
                // Cold-start / mid-session offline: cached shell wins over blocking error.
                pendingRetryOnReconnect = true;
                lastFailedUrl = urlString;
                hideCustomView();
                if (hasLoadedAppShell) {
                    // Cache attempt already tried this cycle and still failed with no page.
                    // Swapping to the error page used to hide the orb banner, so every
                    // retry flashed the banner and left the user with no tap target and no
                    // countdown. Keep the banner as the single offline UI instead: the next
                    // tap retries the cached shell, and the network callback reloads as soon
                    // as connectivity returns.
                    if (!pageLoadedInCurrentProcess && attemptedOfflineCacheLoad) {
                        showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
                        return;
                    }
                    isShowingCachedShell = true;
                    isShowingErrorPage = false;
                    showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
                    if (!pageLoadedInCurrentProcess && !attemptedOfflineCacheLoad) {
                        attemptedOfflineCacheLoad = true;
                        try { view.getSettings().setCacheMode(WebSettings.LOAD_CACHE_ELSE_NETWORK); } catch (Throwable ignored) {}
                        String cachedUrl = (lastSuccessfulUrl != null && isHttpUrl(lastSuccessfulUrl)) ? lastSuccessfulUrl : TARGET_URL;
                        view.loadUrl(cachedUrl);
                    }
                    // If a page already loaded in this process, keep it visible: WebView
                    // retains it behind this callback, so no reload and no error page.
                    return;
                }
                // Never cached (first launch offline): full error page is the only option.
                showOfflineErrorPage(view, code, desc);
                return;
            }
            if (recoverable && online) {
                if (!triedFallbackUrl && urlString.contains("kurfanova.github.io")) {
                    triedFallbackUrl = true;
                    activeWebOrigin = "https://kurfanova.kurfa.workers.dev";
                    lastFailedUrl = FALLBACK_URL;
                    try { view.getSettings().setCacheMode(WebSettings.LOAD_DEFAULT); } catch (Throwable ignored) {}
                    view.loadUrl(FALLBACK_URL);
                    return;
                }
                if (hasLoadedAppShell) {
                    if (!pageLoadedInCurrentProcess && !attemptedOfflineCacheLoad) {
                        attemptedOfflineCacheLoad = true;
                        pendingRetryOnReconnect = true;
                        isShowingCachedShell = true;
                        hideCustomView();
                        try { view.getSettings().setCacheMode(WebSettings.LOAD_CACHE_ELSE_NETWORK); } catch (Throwable ignored) {}
                        String cachedUrl = (lastSuccessfulUrl != null && isHttpUrl(lastSuccessfulUrl)) ? lastSuccessfulUrl : TARGET_URL;
                        view.loadUrl(cachedUrl);
                        showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
                        return;
                    }
                    if (pageLoadedInCurrentProcess) {
                        pendingRetryOnReconnect = true;
                        isShowingCachedShell = true;
                        isShowingErrorPage = false;
                        hideCustomView();
                        showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
                        return;
                    }
                }
            }
            lastFailedUrl = urlString;
            hideCustomView();
            showOfflineErrorPage(view, code, desc);
        }

        @Override
        public void onReceivedHttpError(WebView view, WebResourceRequest request, WebResourceResponse errorResponse) {
            if (request == null || !request.isForMainFrame() || request.getUrl() == null || errorResponse == null) {
                return;
            }
            if (errorResponse.getStatusCode() >= 500) {
                String urlString = request.getUrl().toString();
                if (!isNetworkAvailable()) {
                    pendingRetryOnReconnect = true;
                    if (hasLoadedAppShell && pageLoadedInCurrentProcess) {
                        isShowingCachedShell = true;
                        showOfflineBanner("K\u00fct\u00fcphanedeki \u015fark\u0131lar\u0131n\u0131z offline modda \u00e7al\u0131\u015fabilir.", true);
                    }
                    return;
                }
                if (!triedFallbackUrl && urlString.contains("kurfanova.github.io")) {
                    triedFallbackUrl = true;
                    activeWebOrigin = "https://kurfanova.kurfa.workers.dev";
                    lastFailedUrl = FALLBACK_URL;
                    try { view.getSettings().setCacheMode(WebSettings.LOAD_DEFAULT); } catch (Throwable ignored) {}
                    view.loadUrl(FALLBACK_URL);
                }
            }
        }
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        super.onActivityResult(requestCode, resultCode, data);
        if (requestCode == REQUEST_FILE_CHOOSER && fileUploadCallback != null) {
            Uri[] results = WebChromeClient.FileChooserParams.parseResult(resultCode, data);
            fileUploadCallback.onReceiveValue(results);
            fileUploadCallback = null;
        }
        if (requestCode == REQUEST_DELETE_AUDIO) {
            String delId = pendingDeleteAudioRequestId;
            long mediaId = pendingDeleteAudioMediaId;
            pendingDeleteAudioRequestId = null;
            pendingDeleteAudioMediaId = -1L;
            if (delId != null) {
                JSONObject res = new JSONObject();
                try {
                    boolean ok = resultCode == Activity.RESULT_OK;
                    res.put("success", ok);
                    res.put("cancelled", !ok);
                    res.put("mediaId", String.valueOf(mediaId));
                } catch (Exception ignored) {}
                dispatchJsCallback("__kurfaNativeDeleteAudioCallback", delId, res.toString());
            }
        }
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] grantResults) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode == REQUEST_READ_AUDIO) {
            String scanId = pendingAudioScanRequestId;
            pendingAudioScanRequestId = null;
            if (scanId != null) {
                if (grantResults.length > 0 && grantResults[0] == PackageManager.PERMISSION_GRANTED) {
                    executeLocalDeviceAudioScan(scanId);
                } else {
                    JSONObject denied = new JSONObject();
                    try {
                        denied.put("success", false);
                        denied.put("permissionDenied", true);
                        denied.put("tracks", new org.json.JSONArray());
                    } catch (Exception ignored) {}
                    dispatchJsCallback("__kurfaNativeLocalAudioCallback", scanId, denied.toString());
                }
            }
            return;
        }
        if (requestCode == REQUEST_WRITE_STORAGE && pendingDownload != null) {
            PendingDownload queued = pendingDownload;
            pendingDownload = null;
            if (grantResults.length > 0 && grantResults[0] == PackageManager.PERMISSION_GRANTED) {
                executeDownload(queued.url, queued.userAgent, queued.contentDisposition, queued.mimetype);
            } else if (isHttpUrl(queued.url)) {
                openExternalUri(Uri.parse(queued.url));
            } else {
                Toast.makeText(this, "\u0130ndirme i\u00e7in depolama izni verilmedi.", Toast.LENGTH_SHORT).show();
            }
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        ApkAutoUpdater.checkOnResume(this, nativeExecutor, webView);
        if (webView != null) {
            webView.onResume();
            webView.resumeTimers();
        }
        if (pendingRetryOnReconnect && isNetworkAvailable()
                && (isShowingCachedShell || isShowingErrorPage || isOfflineBannerVisible)) {
            // Mirror handleNetworkAvailable: a usable shell must not reload on resume
            // (that killed/desynced playback), and nothing reloads under an active song.
            if (pageLoadedInCurrentProcess && !isShowingErrorPage && !shellLibraryOpenFailed) {
                pendingRetryOnReconnect = false;
                isShowingCachedShell = false;
                hideOfflineBanner();
            } else if (!KurfaPlaybackService.isPlaying) {
                long now = System.currentTimeMillis();
                if (now - lastRetryAttemptAt >= 2500L) {
                    lastRetryAttemptAt = now;
                    retryLoadInternal();
                }
            }
        }
        // Screen unlocked / app reopened: JS timers may have been frozen while locked, so push the
        // authoritative ExoPlayer state (playing, buffering, currentTime, duration) back to the UI.
        if (KurfaPlaybackService.isNativeExoActive()) {
            KurfaPlaybackService.syncNativeExoState();
        }
        ApkAutoUpdater.resumePendingInstallIfPermitted(this);
    }

    @Override
    protected void onPause() {
        CookieManager.getInstance().flush();
        if ((KurfaPlaybackService.isPlaying || KurfaWebView.keepAliveInBackground) && webView != null) {
            try {
                webView.onResume();
                webView.resumeTimers();
            } catch (Throwable ignored) {}
        }
        // Intentionally avoid webView.onPause() and webView.pauseTimers() so background playback continues
        super.onPause();
    }

    @Override
    protected void onStop() {
        super.onStop();
        if ((KurfaPlaybackService.isPlaying || KurfaWebView.keepAliveInBackground) && webView != null) {
            try {
                webView.onResume();
                webView.resumeTimers();
            } catch (Throwable ignored) {}
        }
    }

    @Override
    public void onBackPressed() {
        if (customView != null) {
            hideCustomView();
            return;
        }
        if (webView != null) {
            webView.evaluateJavascript(
                    "(function(){try{return !!(window.__kurfaHandleNativeBack&&window.__kurfaHandleNativeBack());}catch(e){return false;}})();",
                    value -> {
                        if ("true".equals(value)) {
                            return;
                        }
                        if (webView != null && webView.canGoBack()) {
                            webView.goBack();
                        } else if (!isFinishing() && !isDestroyed()) {
                            MainActivity.super.onBackPressed();
                        }
                    }
            );
        } else {
            super.onBackPressed();
        }
    }

    @Override
    protected void onDestroy() {
        releaseOfflineBanner();
        unregisterNetworkCallback();
        updatePlaybackWakeLock(false);
        // Do not tear down an active native player just because this activity is
        // destroyed/recreated; the started service outlives it and the user controls
        // it from the notification. WebView-mode audio ends with the WebView anyway.
        // Only the native engine survives this activity; in WebView-engine mode
        // the audio source dies with the WebView, so the service must stop here
        // too instead of lingering as a zombie "playing" shell.
        if (!KurfaPlaybackService.isNativeExoActive() && !sRendererGoneRecreating) {
            KurfaPlaybackService.stopService(this);
        }
        nativeExecutor.shutdownNow();
        hideCustomView();
        CookieManager.getInstance().flush();
        if (webView != null) {
            if (rootContainer != null) {
                rootContainer.removeView(webView);
            }
            webView.removeJavascriptInterface("KurfaAndroidBridge");
            webView.removeJavascriptInterface("KurfaAndroid");
            webView.setWebChromeClient(null);
            webView.setWebViewClient(null);
            webView.setDownloadListener(null);
            webView.destroy();
            webView = null;
        }
        super.onDestroy();
    }

private static class OfflineOrbView extends View {
    interface Listener {
        void onCountdownTick(long remainingMs);
        void onCountdownDone();
    }

    private static final int PARTICLES = 7;
    private static final float TWO_PI = (float) (2 * Math.PI);
    private static final int PINK = 0xFFFF2E63;
    private static final int RING_WHITE = 0xA6FFFFFF;

    private final float d;
    private final Paint glowP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint fillP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint strokeP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint sheenP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint trackP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint progP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint burstP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint arcP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint dotP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint slashP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint sparkP = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint noteP = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.FILTER_BITMAP_FLAG);
    private final RectF rect = new RectF();
    private final Matrix sheenM = new Matrix();
    private Shader sheenShader;
    private Bitmap noteBmp;

    private final float[] pAng = new float[PARTICLES];
    private final float[] pRad = new float[PARTICLES];
    private final float[] pSpd = new float[PARTICLES];
    private final float[] pSize = new float[PARTICLES];
    private final float[] pPhase = new float[PARTICLES];
    private final float[] noteX = {-30f, 4f, 32f};
    private final float[] noteSize = {16f, 12f, 14f};

    private float cx, cy, orbR, glowR;
    private final boolean reduceMotion;
    private Listener listener;

    // zaman
    private boolean running = false;
    private long startUptime, lastFrame, lastTick;
    // geri sayım
    private long totalMs = 0, elapsedMs = 0;
    private boolean held = false, doneFired = false;
    private int lastSec = -1;
    // yay (spring) ile ölçek
    private float sc = 1f, scVel = 0f, scTarget = 1f;
    // olaylar
    private long enterAt = -1, burstAt = -1;

    private final Runnable fallbackTick = new Runnable() {
        @Override
        public void run() {
            if (!running) return;
            tickCountdown();
            invalidate();
            postDelayed(this, 1000);
        }
    };

    OfflineOrbView(Context c) {
        super(c);
        d = c.getResources().getDisplayMetrics().density;
        setImportantForAccessibility(View.IMPORTANT_FOR_ACCESSIBILITY_NO);
        // Sistem animasyonları kapalıysa (pil tasarrufu / hareketi azalt) statik çiz
        reduceMotion = Build.VERSION.SDK_INT >= Build.VERSION_CODES.O && !ValueAnimator.areAnimatorsEnabled();
        startUptime = lastFrame = lastTick = SystemClock.uptimeMillis();

        glowP.setStyle(Paint.Style.FILL);
        fillP.setStyle(Paint.Style.FILL);
        strokeP.setStyle(Paint.Style.STROKE);
        strokeP.setStrokeWidth(1f * d);
        sheenP.setStyle(Paint.Style.FILL);
        trackP.setStyle(Paint.Style.STROKE);
        trackP.setStrokeWidth(2f * d);
        trackP.setColor(0x1FFFFFFF);
        progP.setStyle(Paint.Style.STROKE);
        progP.setStrokeWidth(2f * d);
        progP.setStrokeCap(Paint.Cap.ROUND);
        burstP.setStyle(Paint.Style.STROKE);
        burstP.setStrokeWidth(2f * d);
        burstP.setColor(Color.WHITE);
        arcP.setStyle(Paint.Style.STROKE);
        arcP.setStrokeCap(Paint.Cap.ROUND);
        arcP.setColor(Color.WHITE);
        dotP.setStyle(Paint.Style.FILL);
        dotP.setColor(Color.WHITE);
        slashP.setStyle(Paint.Style.STROKE);
        slashP.setStrokeCap(Paint.Cap.ROUND);
        slashP.setColor(PINK);
        sparkP.setStyle(Paint.Style.FILL);
        sparkP.setColor(Color.WHITE);

        Random r = new Random(11);
        for (int i = 0; i < PARTICLES; i++) {
            pAng[i] = r.nextFloat() * TWO_PI;
            pRad[i] = 1.25f + r.nextFloat() * 0.55f;
            pSpd[i] = (0.10f + r.nextFloat() * 0.16f) * (i % 2 == 0 ? 1f : -1f);
            pSize[i] = 1.1f + r.nextFloat() * 1.2f;
            pPhase[i] = r.nextFloat() * TWO_PI;
        }
    }

    void setListener(Listener l) { this.listener = l; }

    void start(long total) {
        totalMs = total;
        elapsedMs = 0;
        doneFired = false;
        lastSec = -1;
        held = false;
        scTarget = 1f;
        running = true;
        startUptime = lastFrame = lastTick = SystemClock.uptimeMillis();
        removeCallbacks(fallbackTick);
        postDelayed(fallbackTick, 1000);
        invalidate();
    }

    void stop() {
        running = false;
        removeCallbacks(fallbackTick);
        burstAt = -1;
    }

    void playEnter() {
        enterAt = SystemClock.uptimeMillis();
        sc = 0.70f;      // küçük başla, yay ile 1'e yaylanarak otur
        scVel = 0f;
        scTarget = 1f;
        invalidate();
    }

    void playBurst() {
        burstAt = SystemClock.uptimeMillis();
        scVel += 2.2f;   // küçük bir "pop"
        invalidate();
    }

    void setHeld(boolean h) {
        held = h;
        scTarget = h ? 0.92f : 1f;
        invalidate();
    }

    // Geri sayım: pencere odağı yoksa (arka plan, üstte dialog) veya basılı tutulurken durur
    private void tickCountdown() {
        long now = SystemClock.uptimeMillis();
        long dt = Math.max(0, Math.min(1500, now - lastTick));
        lastTick = now;
        if (!running || doneFired || totalMs <= 0) return;
        // Requiring hasWindowFocus() froze the ring whenever a system dialog (for example
        // the first-launch notification-permission prompt) held focus, so the 15s
        // auto-continue never fired. Counting while the banner's window is visible keeps
        // the countdown honest without running it while the app is in the background.
        if (!held && getWindowVisibility() == View.VISIBLE) elapsedMs += dt;

        long remaining = Math.max(0, totalMs - elapsedMs);
        int sec = (int) Math.ceil(remaining / 1000.0);
        if (sec != lastSec) {
            lastSec = sec;
            if (listener != null) post(() -> listener.onCountdownTick(remaining));
        }
        if (elapsedMs >= totalMs) {
            doneFired = true;
            if (listener != null) post(() -> listener.onCountdownDone());
        }
    }

    @Override
    protected void onSizeChanged(int w, int h, int ow, int oh) {
        cx = w / 2f;
        cy = h / 2f;
        orbR = 66f * d;
        glowR = 120f * d;

        glowP.setShader(new RadialGradient(cx, cy, glowR,
                new int[]{0x3DFF2E63, 0x00FF2E63}, null, Shader.TileMode.CLAMP));
        fillP.setShader(new LinearGradient(0, cy - orbR, 0, cy + orbR,
                new int[]{0x33FFFFFF, 0x0FFFFFFF}, null, Shader.TileMode.CLAMP));
        strokeP.setShader(new LinearGradient(cx - orbR, cy - orbR, cx + orbR, cy + orbR,
                new int[]{0xA0FFFFFF, 0x14FFFFFF, 0x38FFFFFF}, new float[]{0f, 0.6f, 1f}, Shader.TileMode.CLAMP));
        // Cam üzerinde gezinen parıltı bandı
        sheenShader = new LinearGradient(0, 0, 2f * orbR, 0,
                new int[]{0x00FFFFFF, 0x47FFFFFF, 0x00FFFFFF}, new float[]{0.35f, 0.5f, 0.65f}, Shader.TileMode.CLAMP);
        sheenP.setShader(sheenShader);

        // Nota bir kez bitmap'e çizilir, her karede sadece ölçeklenip çizilir
        int s = Math.max(1, (int) (40 * d));
        noteBmp = Bitmap.createBitmap(s, s, Bitmap.Config.ARGB_8888);
        Canvas nc = new Canvas(noteBmp);
        Paint np = new Paint(Paint.ANTI_ALIAS_FLAG);
        np.setColor(Color.WHITE);
        np.setStyle(Paint.Style.FILL);
        RectF o = new RectF();
        o.set(0.21f * s, 0.57f * s, 0.43f * s, 0.75f * s);
        nc.drawOval(o, np);
        o.set(0.53f * s, 0.50f * s, 0.75f * s, 0.68f * s);
        nc.drawOval(o, np);
        np.setStyle(Paint.Style.STROKE);
        np.setStrokeCap(Paint.Cap.ROUND);
        np.setStrokeWidth(0.08f * s);
        nc.drawLine(0.40f * s, 0.65f * s, 0.40f * s, 0.28f * s, np);
        nc.drawLine(0.72f * s, 0.58f * s, 0.72f * s, 0.22f * s, np);
        np.setStrokeWidth(0.10f * s);
        nc.drawLine(0.40f * s, 0.28f * s, 0.72f * s, 0.22f * s, np);
    }

    @Override
    protected void onDraw(Canvas canvas) {
        super.onDraw(canvas);
        if (orbR <= 0f) return;

        final long now = SystemClock.uptimeMillis();
        final float dtS = Math.min(0.032f, Math.max(0f, (now - lastFrame) / 1000f));
        lastFrame = now;
        tickCountdown();

        final float t = reduceMotion ? 1.2f : (now - startUptime) / 1000f;

        // Yay: kararlı ve hafif yaylanan ölçek
        if (reduceMotion) {
            sc = scTarget;
        } else {
            float acc = 420f * (scTarget - sc) - 24f * scVel;
            scVel += acc * dtS;
            sc += scVel * dtS;
        }

        final long remainingMs = Math.max(0, totalMs - elapsedMs);
        // Countdown ring drains: starts full, shrink-clears over time
        final float progress = totalMs > 0 ? Math.min(1f, remainingMs / (float) totalMs) : 0f;
        final float urgent = totalMs > 0 ? clamp01((3000f - remainingMs) / 3000f) : 0f; // son 3 sn: 0 -> 1
        final float loop = (t % 2.4f) / 2.4f;

        // Işıma
        float glowA = 200f + 45f * (float) Math.sin(loop * TWO_PI) + 20f * urgent;
        glowP.setAlpha((int) Math.max(0, Math.min(255, glowA)));
        canvas.drawCircle(cx, cy, glowR, glowP);

        // Yıldız tozu: yavaş dönen, göz kırpan küçük noktalar
        for (int i = 0; i < PARTICLES; i++) {
            float ang = pAng[i] + t * pSpd[i];
            float r = orbR * pRad[i] + (float) Math.sin(t * 0.9f + pPhase[i]) * 3f * d;
            float tw = 0.5f + 0.5f * (float) Math.sin(t * 1.7f + pPhase[i]);
            sparkP.setAlpha((int) (40 + 170 * tw * tw));
            canvas.drawCircle(cx + (float) Math.cos(ang) * r, cy + (float) Math.sin(ang) * r, pSize[i] * d, sparkP);
        }

        // Süzülen notalar
        if (noteBmp != null) {
            for (int n = 0; n < 3; n++) {
                float period = 3.6f + n * 0.5f;
                float tt = t - n * 1.1f;
                if (tt < 0f) continue;
                float p = (tt / period) % 1f;
                float fade = p < 0.2f ? p / 0.2f : (p > 0.7f ? (1f - p) / 0.3f : 1f);
                float scale = 0.6f + 0.4f * Math.min(1f, p * 3f);
                float x = cx + noteX[n] * d + (float) Math.sin(TWO_PI * (p + n * 0.3f)) * 8f * d;
                float y = cy + (-52f - 72f * p) * d;
                float half = noteSize[n] * d * scale / 2f;
                noteP.setAlpha((int) (217 * fade));
                rect.set(x - half, y - half, x + half, y + half);
                canvas.drawBitmap(noteBmp, null, rect, noteP);
            }
        }

        // ---- Ölçeklenen grup: halka + cam orb + ikon ----
        float breath = 1f + 0.025f * (float) Math.sin(loop * TWO_PI);
        float s = sc * breath;
        canvas.save();
        canvas.scale(s, s, cx, cy);

        // Geri sayım halkası: ince iz + dolan yay (son 3 sn beyazdan pembeye döner)
        float ringR = orbR + 9f * d;
        canvas.drawCircle(cx, cy, ringR, trackP);
        progP.setColor(lerpColor(RING_WHITE, PINK, urgent));
        rect.set(cx - ringR, cy - ringR, cx + ringR, cy + ringR);
        canvas.drawArc(rect, -90f, 360f * progress, false, progP);

        // Cam orb
        canvas.drawCircle(cx, cy, orbR - 0.5f * d, fillP);
        canvas.drawCircle(cx, cy, orbR - 0.5f * d, strokeP);

        // Cam üzerinde ara sıra gezinen parıltı (6 sn'de bir)
        if (!reduceMotion && sheenShader != null) {
            float phase = (t % 6f) / 6f;
            if (phase < 0.3f) {
                float k = phase / 0.3f;
                k = k * k * (3f - 2f * k);
                float travel = (-1.3f + 2.6f * k) * orbR;
                float cos20 = 0.9397f, sin20 = 0.3420f;
                sheenM.setRotate(20f);
                sheenM.postTranslate(cx + travel - orbR * cos20, cy - orbR * sin20);
                sheenShader.setLocalMatrix(sheenM);
                canvas.drawCircle(cx, cy, orbR - 1f * d, sheenP);
            }
        }

        // İkon: üç yay (içten dışa dalga), nokta, pembe çizgi
        float u = 72f * d;
        float ix = cx - 0.5f * u;
        float iy = cy - 0.5f * u;
        float acx = ix + 0.5f * u;
        float acy = iy + 0.80f * u;
        arcP.setStrokeWidth(0.08f * u);
        float[] radii = {0.18f * u, 0.34f * u, 0.46f * u};
        for (int i = 0; i < 3; i++) {
            float sn = (float) Math.sin(TWO_PI * (loop - i * 0.10f));
            float peak = sn > 0f ? sn * sn : 0f;
            arcP.setAlpha((int) (255 * (0.35f + 0.65f * peak)));
            float r = radii[i];
            rect.set(acx - r, acy - r, acx + r, acy + r);
            canvas.drawArc(rect, -135f, 90f, false, arcP);
        }
        canvas.drawCircle(acx, acy, 0.05f * u, dotP);

        float slash = 1f;
        if (!reduceMotion && enterAt >= 0) {
            float p = clamp01(((now - enterAt) / 1000f - 0.26f) / 0.56f);
            slash = 1f - (1f - p) * (1f - p) * (1f - p);
        }
        if (slash > 0f) {
            slashP.setStrokeWidth(0.09f * u);
            float sx = ix + 0.16f * u, sy = iy + 0.14f * u;
            float ex = ix + 0.86f * u, ey = iy + 0.86f * u;
            canvas.drawLine(sx, sy, sx + (ex - sx) * slash, sy + (ey - sy) * slash, slashP);
        }
        canvas.restore();

        // Tıklama / otomatik geçiş dalgası: iki halka dışarı yayılır
        if (burstAt >= 0) {
            float b = (now - burstAt) / 560f;
            if (b > 1.18f) {
                burstAt = -1;
            } else {
                for (int k = 0; k < 2; k++) {
                    float bk = clamp01(b - k * 0.18f);
                    if (bk <= 0f) continue;
                    float eased = 1f - (1f - bk) * (1f - bk);
                    burstP.setAlpha((int) (180 * (1f - bk)));
                    canvas.drawCircle(cx, cy, orbR * (1f + 0.9f * eased), burstP);
                }
            }
        }

        if (running && !reduceMotion) postInvalidateOnAnimation();
    }

    private static float clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }

    private static int lerpColor(int a, int b, float t) {
        int aa = (int) (Color.alpha(a) + (Color.alpha(b) - Color.alpha(a)) * t);
        int rr = (int) (Color.red(a) + (Color.red(b) - Color.red(a)) * t);
        int gg = (int) (Color.green(a) + (Color.green(b) - Color.green(a)) * t);
        int bb = (int) (Color.blue(a) + (Color.blue(b) - Color.blue(a)) * t);
        return Color.argb(aa, rr, gg, bb);
    }

    @Override
    protected void onDetachedFromWindow() {
        stop();
        super.onDetachedFromWindow();
    }
}
}
