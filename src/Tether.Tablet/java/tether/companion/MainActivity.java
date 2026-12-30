package tether.companion;

import android.Manifest;
import android.app.Activity;
import android.app.AlertDialog;
import android.content.BroadcastReceiver;
import android.content.ClipData;
import android.content.ClipboardManager;
import android.content.ContentValues;
import android.content.Context;
import android.content.DialogInterface;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.content.res.Configuration;
import android.database.Cursor;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.PorterDuff;
import android.graphics.RadialGradient;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.media.projection.MediaProjectionManager;
import android.net.ConnectivityManager;
import android.net.Uri;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Bundle;
import android.os.Environment;
import android.os.Handler;
import android.os.Looper;
import android.os.PowerManager;
import android.os.SystemClock;
import android.provider.MediaStore;
import android.provider.OpenableColumns;
import android.provider.Settings;
import android.text.InputType;
import android.text.TextUtils;
import android.view.Gravity;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.view.inputmethod.EditorInfo;
import android.view.inputmethod.InputMethodManager;
import android.webkit.JavascriptInterface;
import android.webkit.WebResourceError;
import android.webkit.WebResourceRequest;
import android.webkit.WebResourceResponse;
import android.webkit.WebSettings;
import android.webkit.WebView;
import android.webkit.WebViewClient;
import android.widget.EditText;
import android.widget.FrameLayout;
import android.widget.ImageView;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.SeekBar;
import android.widget.TextView;

import org.json.JSONObject;

import java.io.File;
import java.io.FileOutputStream;
import java.io.OutputStream;
import java.util.ArrayList;
import java.util.List;
import java.util.Locale;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/**
 * Tether for Android — faithful twin to Tether for Windows.
 *
 * <p>Implements "The Projection Booth at Dusk": pinned full-height Hero stage
 * showing the live PC desktop preview (or the 7-bar Projection Rose sound-only
 * stage when Screen is paused), floating 4-column Facts sheet, independent
 * right-rail controls, Light/Dark/System palette synced with the player,
 * bidirectional PC Screen/Sound/Mic-Route controls, reverse Tablet Screen &amp;
 * Mic sharing with live VU bar, QR scanner and full-screen live player.</p>
 */
public class MainActivity extends Activity {
    private static final String PREFS = "tether_tablet";
    private static final String KEY_ADDRESS = "address";
    private static final String KEY_THEME = "theme_mode";
    private static final String KEY_AUTO_OPEN = "auto_open";
    private static final String KEY_KEEP_AWAKE = "keep_awake";
    private static final String KEY_UI_SOUNDS = "ui_sounds";
    private static final String KEY_PIN = "pairing_pin";

    private static final String THEME_SYSTEM = "system";
    private static final String THEME_LIGHT = "light";
    private static final String THEME_DARK = "dark";

    private static final int SCREEN_PORT = 8099;
    private static final int CAMERA_REQUEST = 41;
    private static final int SCREEN_REQUEST = 42;
    private static final int MIC_REQUEST = 43;
    private static final int FILE_PICK_REQUEST = 44;

    private final Handler mainHandler = new Handler(Looper.getMainLooper());

    private FrameLayout root;
    private TetherBackdropView backdrop;
    private LinearLayout dashboard;
    private WebView web;
    private QrScannerView scanner;
    private ReverseShare reverse;
    private PcClient pcClient;
    private MjpegPreviewClient previewClient;
    private PcmAudioClient pcmAudio;
    private TetherSounds sounds;

    // Shell header & navigation
    private LinearLayout shellRoot;
    private TextView brandTitle;
    private TextView brandSubtitle;
    private LinearLayout themeTrack;
    private ImageView themeLightBtn;
    private ImageView themeDarkBtn;
    private ImageView themeSystemBtn;
    private LinearLayout tabTrack;
    private LinearLayout streamTabBtn;
    private ImageView streamTabIcon;
    private TextView streamTabText;
    private LinearLayout connectTabBtn;
    private ImageView connectTabIcon;
    private TextView connectTabText;

    // Page hosts
    private FrameLayout pageHost;
    private FrameLayout streamHost;
    private LinearLayout streamWideRow;
    private ScrollView railScroll;
    private ScrollView streamPortraitScroll;
    private LinearLayout streamPortraitStack;
    private LinearLayout railStack;
    private ScrollView connectScroll;
    private LinearLayout connectCardGrid;
    private FrameLayout feedbackBar;
    private TextView feedbackText;

    // Stream page — Hero + Live Preview + Sound-Only + Facts sheet
    private FrameLayout heroFrame;
    private ImageView heroPreviewImage;
    private View heroImageScrim;
    private SoundGlowView soundOnlyGlow;
    private LinearLayout soundOnlyLayer;
    private SoundOnlyBarsView soundOnlyBars;
    private TextView soundOnlyCap;
    private TextView soundOnlyTitle;
    private TextView soundOnlyNote;
    private LinearLayout emptyStateLayer;
    private TextView emptyStateTitle;
    private TextView emptyStateDetail;
    private LinearLayout stateChip;
    private View stateDot;
    private TextView stateDotText;
    private LinearLayout heroFullBtn;
    private ImageView heroFullIcon;
    private TextView heroFullLabel;
    private LinearLayout heroLiveCaption;
    private TextView heroStateLabel;
    private TextView heroStateDetail;
    private LinearLayout factsSheet;
    private TextView factWatchLabel;
    private TextView factWatchValue;
    private TextView factDataLabel;
    private TextView factDataValue;
    private TextView factScreenLabel;
    private TextView factScreenValue;
    private TextView factSoundLabel;
    private TextView factSoundValue;

    // Stream page — Right rail cards
    private LinearLayout sourcesCard;
    private TextView sourcesTitle;
    private TextView sourcesSubtitle;
    private FrameLayout pcScreenTile;
    private ImageView pcScreenIcon;
    private TextView pcScreenTitle;
    private TextView pcScreenNote;
    private TetherSwitchView pcScreenSwitch;
    private LinearLayout pcSourceBtn;
    private ImageView pcSourceIcon;
    private TextView pcSourceLabel;
    private LinearLayout pcQualityBtn;
    private ImageView pcQualityIcon;
    private TextView pcQualityLabel;
    private FrameLayout pcSoundTile;
    private ImageView pcSoundIcon;
    private TextView pcSoundTitle;
    private TextView pcSoundNote;
    private TetherSwitchView pcSoundSwitch;

    private LinearLayout remoteCard;
    private TextView remoteTitle;
    private TextView remoteSubtitle;
    private LinearLayout pcVolRow;
    private FrameLayout pcVolMuteBtn;
    private ImageView pcVolMuteIcon;
    private SeekBar pcVolSeek;
    private TextView pcVolValue;
    private boolean pcVolTracking;
    private long pcVolLastSendAt;
    private TextView pcFilesLabel;
    private final List<LinearLayout> remoteGlassBtns = new ArrayList<LinearLayout>();
    private final List<ImageView> remoteGlassIcons = new ArrayList<ImageView>();
    private final List<Integer> remoteGlassIconKinds = new ArrayList<Integer>();
    private final List<TextView> remoteGlassLabels = new ArrayList<TextView>();

    private LinearLayout linkCard;
    private TextView linkTitle;
    private LinearLayout copyUrlBtn;
    private ImageView copyUrlIcon;
    private TextView copyUrlLabel;
    private TextView urlText;
    private LinearLayout openStreamBtn;
    private ImageView openStreamIcon;
    private TextView openStreamLabel;

    private LinearLayout reverseCard;
    private TextView reverseTitle;
    private TextView reverseSubtitle;
    private FrameLayout revScreenTile;
    private ImageView revScreenIcon;
    private TextView revScreenTitle;
    private TextView revScreenNote;
    private TetherSwitchView revScreenSwitch;
    private FrameLayout revMicTile;
    private ImageView revMicIcon;
    private TextView revMicTitle;
    private TextView revMicNote;
    private TetherSwitchView revMicSwitch;
    private FrameLayout railMicTrack;
    private View railMicFill;

    // Connect page — Scan strip + 3 equal cards
    private LinearLayout scanCard;
    private FrameLayout scanHeroTile;
    private ImageView scanHeroIcon;
    private TextView scanTitle;
    private TextView scanBody;
    private LinearLayout scanPrimaryBtn;
    private ImageView scanPrimaryIcon;
    private TextView scanPrimaryLabel;
    private LinearLayout findNetBtn;
    private ImageView findNetIcon;
    private TextView findNetLabel;

    private LinearLayout addrCard;
    private TextView addrTitle;
    private TextView addrBody;
    private TextView addrCaption;
    private EditText addressField;
    private LinearLayout connectBtn;
    private ImageView connectBtnIcon;
    private TextView connectBtnLabel;
    private LinearLayout copyAddrBtn;
    private ImageView copyAddrIcon;
    private TextView copyAddrLabel;
    private TextView discoverStatus;

    private LinearLayout micCard;
    private TextView micTitle;
    private TextView micBody;
    private TextView micLevelCaption;
    private FrameLayout micCardTrack;
    private View micCardFill;
    private TextView micRouteCaption;
    private LinearLayout micRouteTrack;
    private TextView routeOffBtn;
    private TextView routeCableBtn;
    private TextView routeSpeakersBtn;
    private TextView micRouteNote;

    private LinearLayout prefsCard;
    private TextView prefsTitle;
    private TextView prefsBody;
    private TextView autoOpenTitle;
    private TextView autoOpenNote;
    private TetherSwitchView autoOpenSwitch;
    private TextView keepAwakeTitle;
    private TextView keepAwakeNote;
    private TetherSwitchView keepAwakeSwitch;
    private TextView uiSoundsTitle;
    private TextView uiSoundsNote;
    private TetherSwitchView uiSoundsSwitch;
    private TextView batteryTitle;
    private TextView batteryNote;
    private TextView batteryBtn;
    private TextView versionLabel;
    private TextView promiseLabel;

    // State
    private String themeMode = THEME_SYSTEM;
    private TetherPalette palette = TetherPalette.DARK;
    private boolean onConnectTab;
    private boolean autoOpenStream;
    private boolean keepAwake;
    private boolean uiSoundsEnabled = true;
    private String host = "";
    private String hostName = "";
    private String pairingPin = "";
    private int screenPort = SCREEN_PORT;
    private boolean pinDialogOpen;
    private long pinDismissedAt;
    private boolean discovering;
    private boolean syncingControls;
    private PcClient.Status lastStatus = PcClient.Status.offline();
    private boolean pollingActive;
    private boolean activityResumed;
    private boolean hasHeroFrame;
    private Bitmap lastHeroBitmap;
    private Boolean wideLayoutApplied;
    private WifiManager.WifiLock appWifiLock;
    private BroadcastReceiver systemReceiver;
    private boolean systemReceiverRegistered;
    private int offlineStreak;
    private long lastAutoDiscoverMs;
    private boolean hasSyncedSound;
    private boolean lastSyncedSound;
    private boolean webPageLoaded;

    private final Runnable delayedWakeRunnable = new Runnable() {
        @Override
        public void run() {
            wakeWebView();
            if (reverse != null) reverse.reconnectNow();
            if (pcmAudio != null && pcmAudio.isRunning() && !pcmAudio.isPlaying() && !host.isEmpty()) {
                pcmAudio.restart(host, screenPort);
            }
            if (!host.isEmpty()) pollStatusOnce();
            else maybeRediscoverPc();
            syncHeroPreviewStream();
        }
    };

    private final Runnable nativeAudioMeterPoller = new Runnable() {
        @Override
        public void run() {
            if (!activityResumed || web == null || web.getVisibility() != View.VISIBLE) return;
            pushNativeAudioToWeb();
            mainHandler.postDelayed(this, 80);
        }
    };

    private final Runnable statusPoller = new Runnable() {
        @Override
        public void run() {
            if (!pollingActive) return;
            if (host.isEmpty()) {
                maybeRediscoverPc();
            } else if (web != null && web.getVisibility() != View.VISIBLE) {
                pcClient.fetchStatus(host, screenPort, new PcClient.Callback() {
                    @Override
                    public void onStatus(PcClient.Status status) {
                        applyPcStatus(status);
                    }
                });
            }
            mainHandler.postDelayed(this, 1600);
        }
    };

    private final Runnable levelPoller = new Runnable() {
        @Override
        public void run() {
            if (!pollingActive) return;
            updateMicMeterViews();
            mainHandler.postDelayed(this, 140);
        }
    };

    private final Runnable hideFeedbackRunnable = new Runnable() {
        @Override
        public void run() {
            if (feedbackBar != null) feedbackBar.setVisibility(View.GONE);
        }
    };

    @Override
    protected void onCreate(Bundle savedInstanceState) {
        super.onCreate(savedInstanceState);

        SharedPreferences p = prefs();
        themeMode = p.getString(KEY_THEME, THEME_SYSTEM);
        autoOpenStream = p.getBoolean(KEY_AUTO_OPEN, false);
        keepAwake = p.getBoolean(KEY_KEEP_AWAKE, true);
        uiSoundsEnabled = p.getBoolean(KEY_UI_SOUNDS, true);
        pairingPin = p.getString(KEY_PIN, "");

        sounds = new TetherSounds();
        sounds.setEnabled(uiSoundsEnabled);

        Intent launch = getIntent();
        if (launch != null) {
            String extraTheme = launch.getStringExtra("tether_theme");
            if (THEME_LIGHT.equals(extraTheme) || THEME_DARK.equals(extraTheme) || THEME_SYSTEM.equals(extraTheme)) {
                themeMode = extraTheme;
            }
        }
        palette = resolvePalette();

        pcClient = new PcClient();
        pcmAudio = PcmAudioClient.shared();
        pcmAudio.init(this);
        previewClient = new MjpegPreviewClient(new MjpegPreviewClient.Listener() {
            @Override
            public void onFrame(Bitmap bitmap) {
                onHeroFrameArrived(bitmap);
            }
        });
        applyPairingPin(pairingPin, false);
        buildUi();

        String saved = p.getString(KEY_ADDRESS, "");
        if (!saved.isEmpty()) {
            parseAndStoreEndpoint(saved, false);
            addressField.setText(formatSavedAddress());
        }

        boolean startOnConnect = launch != null && "connect".equalsIgnoreCase(launch.getStringExtra("tether_tab"));
        applyTheme();
        applyKeepAwakeFlag();
        applyResponsiveLayout();
        selectTab(startOnConnect, false);
        updateReverseUi();

        Uri incoming = launch == null ? null : launch.getData();
        if (incoming != null) {
            openStream(incoming.toString());
            return;
        }

        // Never let WebView paint over dashboard on cold launch when a dashboard tab was explicitly requested.
        boolean explicitDashboard = launch != null && launch.hasExtra("tether_tab");
        if (explicitDashboard) {
            autoOpenStream = false;
        }
        acquireAppWifiLock();
        registerSystemReceiver();
        findOnNetwork(false);
    }

    @Override
    protected void onNewIntent(Intent intent) {
        super.onNewIntent(intent);
        if (intent == null) return;
        String extraTheme = intent.getStringExtra("tether_theme");
        if (THEME_LIGHT.equals(extraTheme) || THEME_DARK.equals(extraTheme) || THEME_SYSTEM.equals(extraTheme)) {
            themeMode = extraTheme;
            palette = resolvePalette();
            applyTheme();
            syncWebTheme();
        }
        String extraTab = intent.getStringExtra("tether_tab");
        if ("connect".equalsIgnoreCase(extraTab)) {
            if (web != null && web.getVisibility() == View.VISIBLE) showDashboard();
            selectTab(true, false);
        } else if ("stream".equalsIgnoreCase(extraTab)) {
            if (web != null && web.getVisibility() == View.VISIBLE) showDashboard();
            selectTab(false, false);
        }

        if (intent.getData() != null) {
            openStream(intent.getData().toString());
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        activityResumed = true;
        acquireAppWifiLock();
        updateBatteryOptUi();
        if (scanner != null) scanner.resume();
        if (web != null) {
            try {
                web.onResume();
                web.resumeTimers();
            } catch (Exception ignored) {
            }
        }
        startPolling();
        if (web != null && web.getVisibility() == View.VISIBLE) {
            goFullscreen();
            wakeWebView();
            startNativeAudioMeter();
            scheduleDelayedWake();
        } else {
            stopNativeAudioMeter();
            if (!host.isEmpty()) pollStatusOnce();
            if (!host.isEmpty() && lastStatus.reachable && lastStatus.screen && !onConnectTab && scanner == null) {
                previewClient.restart(host, screenPort);
            } else {
                syncHeroPreviewStream();
            }
        }
        if (pcmAudio != null && pcmAudio.isRunning() && !pcmAudio.isPlaying() && !host.isEmpty()) {
            pcmAudio.restart(host, screenPort);
        }
        if (reverse != null) reverse.reconnectNow();
    }

    @Override
    protected void onPause() {
        activityResumed = false;
        stopPolling();
        stopNativeAudioMeter();
        stopHeroPreview();
        if (scanner != null) scanner.pause();
        super.onPause();
    }

    @Override
    public void onConfigurationChanged(Configuration newConfig) {
        super.onConfigurationChanged(newConfig);
        palette = resolvePalette();
        applyTheme();
        syncWebTheme();
        applyResponsiveLayout();
        if (reverse != null) reverse.onDisplayChanged();
        if (scanner != null) scanner.updateOrientation();
    }

    @Override
    public void onWindowFocusChanged(boolean hasFocus) {
        super.onWindowFocusChanged(hasFocus);
        if (hasFocus && web != null && web.getVisibility() == View.VISIBLE) {
            goFullscreen();
        }
    }

    @Override
    protected void onDestroy() {
        activityResumed = false;
        unregisterSystemReceiver();
        releaseAppWifiLock();
        stopPolling();
        stopNativeAudioMeter();
        stopHeroPreview();
        mainHandler.removeCallbacksAndMessages(null);
        closeScanner();
        boolean keepBackground = !isFinishing()
                && ((pcmAudio != null && pcmAudio.isRunning())
                || (reverse != null && (reverse.isScreenOn() || reverse.isMicOn())));
        if (!keepBackground) {
            ScreenService.saveAudioState(this, false, "", screenPort, "");
            if (pcmAudio != null) {
                pcmAudio.stop();
            }
            if (reverse != null) {
                reverse.stopAll();
            }
            ScreenService.stop(this);
        }
        pcmAudio = null;
        reverse = null;
        if (sounds != null) {
            sounds.release();
            sounds = null;
        }
        if (pcClient != null) {
            pcClient.shutdown();
            pcClient = null;
        }
        if (web != null) {
            web.stopLoading();
            web.destroy();
            web = null;
        }
        super.onDestroy();
    }

    @SuppressWarnings("deprecation")
    private void acquireAppWifiLock() {
        try {
            if (appWifiLock == null) {
                WifiManager wm = (WifiManager) getApplicationContext().getSystemService(Context.WIFI_SERVICE);
                if (wm != null) {
                    appWifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "tether:app_wifi");
                    appWifiLock.setReferenceCounted(false);
                }
            }
            if (appWifiLock != null && !appWifiLock.isHeld()) appWifiLock.acquire();
        } catch (Exception ignored) {
            // Best-effort Wi-Fi keep-alive.
        }
    }

    private void releaseAppWifiLock() {
        try {
            if (appWifiLock != null && appWifiLock.isHeld()) appWifiLock.release();
        } catch (Exception ignored) {
        }
        appWifiLock = null;
    }

    @SuppressWarnings("deprecation")
    private void registerSystemReceiver() {
        if (systemReceiverRegistered) return;
        systemReceiver = new BroadcastReceiver() {
            @Override
            public void onReceive(Context context, Intent intent) {
                if (intent == null || intent.getAction() == null) return;
                String action = intent.getAction();
                if (Intent.ACTION_SCREEN_ON.equals(action)
                        || Intent.ACTION_USER_PRESENT.equals(action)
                        || ConnectivityManager.CONNECTIVITY_ACTION.equals(action)) {
                    onSystemWakeOrNetwork();
                }
            }
        };
        IntentFilter filter = new IntentFilter();
        filter.addAction(Intent.ACTION_SCREEN_ON);
        filter.addAction(Intent.ACTION_USER_PRESENT);
        filter.addAction(ConnectivityManager.CONNECTIVITY_ACTION);
        try {
            registerReceiver(systemReceiver, filter);
            systemReceiverRegistered = true;
        } catch (Exception ignored) {
            systemReceiverRegistered = false;
        }
    }

    private void unregisterSystemReceiver() {
        if (!systemReceiverRegistered || systemReceiver == null) return;
        try {
            unregisterReceiver(systemReceiver);
        } catch (Exception ignored) {
        }
        systemReceiverRegistered = false;
        systemReceiver = null;
    }

    private void onSystemWakeOrNetwork() {
        offlineStreak = 0;
        lastAutoDiscoverMs = 0;
        if (web != null) {
            try {
                web.onResume();
                web.resumeTimers();
            } catch (Exception ignored) {
            }
            if (web.getVisibility() == View.VISIBLE) {
                wakeWebView();
            }
        }
        if (reverse != null) reverse.reconnectNow();
        if (pcmAudio != null && pcmAudio.isRunning() && !pcmAudio.isPlaying() && !host.isEmpty()) {
            pcmAudio.restart(host, screenPort);
        }
        if (!host.isEmpty()) pollStatusOnce();
        else maybeRediscoverPc();
        if (activityResumed && !onConnectTab && (web == null || web.getVisibility() != View.VISIBLE)
                && scanner == null && !host.isEmpty() && lastStatus.reachable && lastStatus.screen) {
            previewClient.restart(host, screenPort);
        }
        // Huawei EMUI often re-associates Wi-Fi ~800-1200 ms after screen-on;
        // fire one follow-up wake pass so stalled sockets recover on the first try.
        scheduleDelayedWake();
    }

    private void scheduleDelayedWake() {
        mainHandler.removeCallbacks(delayedWakeRunnable);
        mainHandler.postDelayed(delayedWakeRunnable, 1200);
    }

    private void wakeWebView() {
        if (web == null || web.getVisibility() != View.VISIBLE) return;
        try {
            web.evaluateJavascript("window.__tetherWake && window.__tetherWake()", null);
        } catch (Exception ignored) {
        }
    }

    private void startNativeAudioMeter() {
        mainHandler.removeCallbacks(nativeAudioMeterPoller);
        if (activityResumed && web != null && web.getVisibility() == View.VISIBLE) {
            mainHandler.post(nativeAudioMeterPoller);
        }
    }

    private void stopNativeAudioMeter() {
        mainHandler.removeCallbacks(nativeAudioMeterPoller);
    }

    private void pushNativeAudioToWeb() {
        if (web == null || web.getVisibility() != View.VISIBLE || pcmAudio == null) return;
        boolean playingNow = pcmAudio.isPlaying();
        float rmsVal = pcmAudio.getRms();
        float peakVal = pcmAudio.getPeak();
        String script = String.format(Locale.US,
                "window.__tetherNativeAudio && window.__tetherNativeAudio(%s,%.4f,%.4f)",
                playingNow ? "true" : "false", rmsVal, peakVal);
        try {
            web.evaluateJavascript(script, null);
        } catch (Exception ignored) {
        }
    }

    private void syncNativeAudioAndService(boolean wantAudio) {
        if (pcmAudio == null) return;
        if (wantAudio && !host.isEmpty()) {
            ScreenService.saveAudioState(this, true, host, screenPort, pairingPin);
            pcmAudio.start(host, screenPort);
        } else {
            ScreenService.saveAudioState(this, false, "", screenPort, "");
            pcmAudio.stop();
        }
        syncForegroundService();
    }

    private void syncForegroundService() {
        boolean needService = (pcmAudio != null && pcmAudio.isRunning())
                || (reverse != null && (reverse.isScreenOn() || reverse.isMicOn()));
        if (needService) ScreenService.start(this);
        else ScreenService.stop(this);
    }

    @Override
    public void onBackPressed() {
        if (scanner != null) {
            closeScanner();
            return;
        }
        if (web != null && web.getVisibility() == View.VISIBLE) {
            if (web.canGoBack()) web.goBack();
            else showDashboard();
            return;
        }
        if (onConnectTab) {
            selectTab(false, true);
            return;
        }
        super.onBackPressed();
    }

    // ----- UI Construction ----------------------------------------------------

    private void buildUi() {
        root = new FrameLayout(this);

        backdrop = new TetherBackdropView(this);
        root.addView(backdrop, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        dashboard = buildDashboard();
        root.addView(dashboard, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        web = buildWebView();
        root.addView(web, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        setContentView(root);
    }

    private WebView buildWebView() {
        if (getIntent() != null && getIntent().getBooleanExtra("tether_debug", false)) {
            WebView.setWebContentsDebuggingEnabled(true);
        }

        WebView view = new WebView(this);
        view.setBackgroundColor(Color.BLACK);
        view.setVisibility(View.GONE);
        WebSettings settings = view.getSettings();
        settings.setJavaScriptEnabled(true);
        settings.setDomStorageEnabled(true);
        settings.setLoadWithOverviewMode(true);
        settings.setUseWideViewPort(true);
        settings.setBuiltInZoomControls(false);
        settings.setDisplayZoomControls(false);
        settings.setAllowFileAccess(false);
        settings.setAllowContentAccess(false);
        settings.setCacheMode(WebSettings.LOAD_NO_CACHE);
        if (Build.VERSION.SDK_INT >= 17) settings.setMediaPlaybackRequiresUserGesture(false);

        reverse = new ReverseShare(this, new ReverseShare.Listener() {
            @Override
            public void onReverseState(boolean screen, boolean mic) {
                notifyReverse(screen, mic);
                updateReverseUi();
            }
        });
        view.addJavascriptInterface(new Bridge(), "TetherNative");

        view.setWebViewClient(new WebViewClient() {
            @Override
            public boolean shouldOverrideUrlLoading(WebView v, String url) {
                if (isLocal(url)) return false;
                showFeedback(getString(R.string.lan_only), palette.bad);
                return true;
            }

            @Override
            public WebResourceResponse shouldInterceptRequest(WebView v, WebResourceRequest request) {
                String url = request == null || request.getUrl() == null ? null : request.getUrl().toString();
                if (!isLocal(url)) {
                    return new WebResourceResponse("text/plain", "utf-8",
                            new java.io.ByteArrayInputStream(new byte[0]));
                }
                // Native PcmAudioClient already plays 48 kHz stereo via /audio/pcm;
                // block WebView from ever opening a second /audio/stream (prevents echo
                // even if an older cached page or older PC build is active).
                if (url != null && url.contains("/audio/stream")) {
                    if (Build.VERSION.SDK_INT >= 21) {
                        return new WebResourceResponse("text/plain", "utf-8", 204, "No Content", null,
                                new java.io.ByteArrayInputStream(new byte[0]));
                    }
                    return new WebResourceResponse("text/plain", "utf-8",
                            new java.io.ByteArrayInputStream(new byte[0]));
                }
                return null;
            }

            @Override
            public void onPageFinished(WebView v, String url) {
                if (url != null && !"about:blank".equals(url)) webPageLoaded = true;
                if (reverse != null) notifyReverse(reverse.isScreenOn(), reverse.isMicOn());
                syncWebTheme();
                if (pcmAudio != null && url != null && !"about:blank".equals(url)) {
                    int pct = Math.round(pcmAudio.getVolume() * 100f);
                    try {
                        v.evaluateJavascript("window.__tetherSyncVolume && window.__tetherSyncVolume(" + pct + ")", null);
                    } catch (Exception ignored) {
                    }
                    pushNativeAudioToWeb();
                }
                if (url != null && url.contains("/audio") && !url.endsWith("/")) {
                    v.loadUrl(screenUrl(host, screenPort) + "?theme=" + (palette.dark ? THEME_DARK : THEME_LIGHT) + "&nativeAudio=1");
                }
            }

            @Override
            public void onReceivedError(WebView v, int code, String description, String failingUrl) {
                String page = v.getUrl();
                if (!webPageLoaded && page != null && failingUrl != null && page.equals(failingUrl)) fail(description);
            }

            @Override
            public void onReceivedError(WebView v, WebResourceRequest request, WebResourceError error) {
                if (!webPageLoaded && request.isForMainFrame()) fail(String.valueOf(error.getDescription()));
            }
        });
        return view;
    }

    private LinearLayout buildDashboard() {
        shellRoot = new LinearLayout(this);
        shellRoot.setOrientation(LinearLayout.VERTICAL);
        shellRoot.setPadding(dp(18), dp(10), dp(18), dp(10));

        // 1. Unified compact header row: Mark + Wordmark + context subtitle | Theme pill | Stream/Connect tabs
        LinearLayout topBar = new LinearLayout(this);
        topBar.setOrientation(LinearLayout.HORIZONTAL);
        topBar.setGravity(Gravity.CENTER_VERTICAL);
        topBar.setPadding(0, 0, 0, dp(10));

        ImageView mark = new ImageView(this);
        mark.setImageResource(R.drawable.logo);
        topBar.addView(mark, new LinearLayout.LayoutParams(dp(30), dp(30)));

        LinearLayout words = new LinearLayout(this);
        words.setOrientation(LinearLayout.VERTICAL);
        words.setPadding(dp(10), 0, dp(10), 0);
        brandTitle = new TextView(this);
        brandTitle.setText(R.string.app_name);
        brandTitle.setTextSize(18);
        brandTitle.setTypeface(Typeface.DEFAULT_BOLD);
        words.addView(brandTitle);

        brandSubtitle = new TextView(this);
        brandSubtitle.setText("Your PC, live on this tablet");
        brandSubtitle.setTextSize(10.5f);
        brandSubtitle.setSingleLine(true);
        brandSubtitle.setEllipsize(TextUtils.TruncateAt.END);
        words.addView(brandSubtitle);
        topBar.addView(words, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        // Theme switcher pill (Sun / Moon / Monitor)
        themeTrack = new LinearLayout(this);
        themeTrack.setOrientation(LinearLayout.HORIZONTAL);
        themeTrack.setGravity(Gravity.CENTER_VERTICAL);
        themeTrack.setPadding(dp(4), dp(4), dp(4), dp(4));

        themeLightBtn = makeThemeIconBtn("Light theme", THEME_LIGHT);
        themeDarkBtn = makeThemeIconBtn("Dark theme", THEME_DARK);
        themeSystemBtn = makeThemeIconBtn("Follow system theme", THEME_SYSTEM);
        themeTrack.addView(themeLightBtn, new LinearLayout.LayoutParams(dp(32), dp(28)));
        themeTrack.addView(themeDarkBtn, new LinearLayout.LayoutParams(dp(32), dp(28)));
        themeTrack.addView(themeSystemBtn, new LinearLayout.LayoutParams(dp(32), dp(28)));

        LinearLayout.LayoutParams themeTrackLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        themeTrackLp.rightMargin = dp(10);
        topBar.addView(themeTrack, themeTrackLp);

        // Segmented tab track (Stream | Connect)
        tabTrack = new LinearLayout(this);
        tabTrack.setOrientation(LinearLayout.HORIZONTAL);
        tabTrack.setGravity(Gravity.CENTER_VERTICAL);
        tabTrack.setPadding(dp(4), dp(4), dp(4), dp(4));

        streamTabBtn = new LinearLayout(this);
        streamTabIcon = new ImageView(this);
        streamTabText = new TextView(this);
        buildTabButton(streamTabBtn, streamTabIcon, streamTabText, "Stream", false);
        LinearLayout.LayoutParams tabLp1 = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(32));
        tabLp1.rightMargin = dp(2);
        tabTrack.addView(streamTabBtn, tabLp1);

        connectTabBtn = new LinearLayout(this);
        connectTabIcon = new ImageView(this);
        connectTabText = new TextView(this);
        buildTabButton(connectTabBtn, connectTabIcon, connectTabText, "Connect", true);
        tabTrack.addView(connectTabBtn, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(32)));

        topBar.addView(tabTrack, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        shellRoot.addView(topBar, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        // 2. Page host (Stream + Connect)
        pageHost = new FrameLayout(this);
        streamHost = buildStreamPage();
        connectScroll = buildConnectPage();
        pageHost.addView(streamHost, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        pageHost.addView(connectScroll, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        shellRoot.addView(pageHost, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, 0, 1f));

        // 3. Smoked feedback strip at window foot (collapsed when empty)
        feedbackBar = new FrameLayout(this);
        feedbackBar.setPadding(dp(14), dp(8), dp(14), dp(8));
        feedbackBar.setVisibility(View.GONE);
        feedbackText = new TextView(this);
        feedbackText.setTextSize(11.5f);
        feedbackBar.addView(feedbackText, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        LinearLayout.LayoutParams fbLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        fbLp.topMargin = dp(8);
        shellRoot.addView(feedbackBar, fbLp);

        return shellRoot;
    }

    private ImageView makeThemeIconBtn(String desc, final String mode) {
        ImageView iv = new ImageView(this);
        iv.setScaleType(ImageView.ScaleType.CENTER);
        iv.setContentDescription(desc);
        iv.setClickable(true);
        iv.setFocusable(false);
        TetherUi.attachSpringPress(iv, sounds, TetherSounds.CLICK);
        iv.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                setThemeMode(mode);
            }
        });
        return iv;
    }

    private void buildTabButton(LinearLayout btn, ImageView icon, TextView label, String text, final boolean connect) {
        btn.setOrientation(LinearLayout.HORIZONTAL);
        btn.setGravity(Gravity.CENTER);
        btn.setPadding(dp(13), 0, dp(13), 0);
        btn.setMinimumWidth(dp(92));
        btn.setClickable(true);
        btn.setFocusable(false);
        TetherUi.attachSpringPress(btn, sounds, TetherSounds.TAB);
        btn.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                selectTab(connect, true);
            }
        });

        LinearLayout.LayoutParams iconLp = new LinearLayout.LayoutParams(dp(13), dp(13));
        iconLp.rightMargin = dp(6);
        btn.addView(icon, iconLp);

        label.setText(text);
        label.setTextSize(12);
        btn.addView(label);
    }

    // ----- Stream Page (Pinned Live Hero + Independent Right Rail) -----------

    private FrameLayout buildStreamPage() {
        FrameLayout container = new FrameLayout(this);

        // Wide layout: Hero pinned full-height on left, independent ScrollView for rail on right
        streamWideRow = new LinearLayout(this);
        streamWideRow.setOrientation(LinearLayout.HORIZONTAL);
        streamWideRow.setBaselineAligned(false);

        railScroll = new ScrollView(this);
        railScroll.setVerticalScrollBarEnabled(false);
        railScroll.setDescendantFocusability(ViewGroup.FOCUS_BEFORE_DESCENDANTS);
        railScroll.setFocusableInTouchMode(true);

        // Portrait layout: stacked inside one vertical ScrollView
        streamPortraitScroll = new ScrollView(this);
        streamPortraitScroll.setFillViewport(true);
        streamPortraitScroll.setVerticalScrollBarEnabled(false);
        streamPortraitScroll.setDescendantFocusability(ViewGroup.FOCUS_BEFORE_DESCENDANTS);
        streamPortraitScroll.setFocusableInTouchMode(true);
        streamPortraitStack = new LinearLayout(this);
        streamPortraitStack.setOrientation(LinearLayout.VERTICAL);
        streamPortraitScroll.addView(streamPortraitStack, new ScrollView.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        heroFrame = buildHeroStage();

        railStack = new LinearLayout(this);
        railStack.setOrientation(LinearLayout.VERTICAL);
        railStack.addView(buildSourcesCard());
        railStack.addView(buildLinkCard());
        railStack.addView(buildQuickRemoteCard());
        railStack.addView(buildReverseCard());

        container.addView(streamWideRow, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        container.addView(streamPortraitScroll, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        return container;
    }

    private FrameLayout buildHeroStage() {
        FrameLayout frame = new FrameLayout(this);
        TetherUi.clipRounded(frame, this, 22);
        frame.setClickable(true);
        frame.setFocusable(false);
        frame.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (!host.isEmpty()) openStream(screenUrl(host, screenPort));
                else findOnNetwork(true);
            }
        });

        // Layer 1: Live PC desktop preview image
        heroPreviewImage = new ImageView(this);
        heroPreviewImage.setScaleType(ImageView.ScaleType.CENTER_CROP);
        heroPreviewImage.setVisibility(View.GONE);
        frame.addView(heroPreviewImage, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Layer 2: Soft bottom dark scrim (only shown over live video!)
        heroImageScrim = new View(this);
        heroImageScrim.setBackground(TetherUi.imageBottomScrim());
        heroImageScrim.setVisibility(View.GONE);
        frame.addView(heroImageScrim, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(220), Gravity.BOTTOM));

        // Layer 3: Sound-Only Rose radial glow + 7-bar visualizer (mirrors Desktop BuildSoundOnlyView)
        soundOnlyGlow = new SoundGlowView(this);
        soundOnlyGlow.setVisibility(View.GONE);
        frame.addView(soundOnlyGlow, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        soundOnlyLayer = new LinearLayout(this);
        soundOnlyLayer.setOrientation(LinearLayout.VERTICAL);
        soundOnlyLayer.setGravity(Gravity.CENTER);
        soundOnlyLayer.setPadding(dp(24), dp(36), dp(24), dp(104));
        soundOnlyLayer.setVisibility(View.GONE);

        soundOnlyBars = new SoundOnlyBarsView(this);
        LinearLayout.LayoutParams barsLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        barsLp.bottomMargin = dp(14);
        soundOnlyLayer.addView(soundOnlyBars, barsLp);

        soundOnlyCap = new TextView(this);
        soundOnlyCap.setText("SOUND ONLY");
        soundOnlyCap.setTextSize(9.5f);
        soundOnlyCap.setTypeface(Typeface.DEFAULT_BOLD);
        soundOnlyCap.setLetterSpacing(0.14f);
        soundOnlyCap.setGravity(Gravity.CENTER);
        soundOnlyLayer.addView(soundOnlyCap, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        soundOnlyTitle = new TextView(this);
        soundOnlyTitle.setText("The PC sound is live");
        soundOnlyTitle.setTextSize(22);
        soundOnlyTitle.setTypeface(Typeface.DEFAULT_BOLD);
        soundOnlyTitle.setGravity(Gravity.CENTER);
        soundOnlyTitle.setPadding(0, dp(6), 0, 0);
        soundOnlyLayer.addView(soundOnlyTitle);

        soundOnlyNote = new TextView(this);
        soundOnlyNote.setText("Screen is off at the PC. Turn Screen on to show the desktop.");
        soundOnlyNote.setTextSize(11.5f);
        soundOnlyNote.setGravity(Gravity.CENTER);
        soundOnlyNote.setPadding(0, dp(6), 0, 0);
        soundOnlyLayer.addView(soundOnlyNote);

        frame.addView(soundOnlyLayer, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Layer 4: Empty / Offline / Paused / Waiting stage
        emptyStateLayer = new LinearLayout(this);
        emptyStateLayer.setOrientation(LinearLayout.VERTICAL);
        emptyStateLayer.setGravity(Gravity.CENTER);
        emptyStateLayer.setPadding(dp(24), dp(36), dp(24), dp(104));

        ImageView stageLogo = new ImageView(this);
        stageLogo.setImageResource(R.drawable.logo);
        stageLogo.setAlpha(0.92f);
        emptyStateLayer.addView(stageLogo, new LinearLayout.LayoutParams(dp(56), dp(56)));

        emptyStateTitle = new TextView(this);
        emptyStateTitle.setText("Looking for PC");
        emptyStateTitle.setTextSize(21);
        emptyStateTitle.setTypeface(Typeface.DEFAULT_BOLD);
        emptyStateTitle.setGravity(Gravity.CENTER);
        emptyStateTitle.setPadding(0, dp(14), 0, 0);
        emptyStateLayer.addView(emptyStateTitle);

        emptyStateDetail = new TextView(this);
        emptyStateDetail.setText("Keep Tether open on the PC on the same Wi-Fi.");
        emptyStateDetail.setTextSize(11.5f);
        emptyStateDetail.setGravity(Gravity.CENTER);
        emptyStateDetail.setPadding(0, dp(6), 0, 0);
        emptyStateLayer.addView(emptyStateDetail);

        frame.addView(emptyStateLayer, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // Layer 5a: Top-left status tally pill
        stateChip = new LinearLayout(this);
        stateChip.setOrientation(LinearLayout.HORIZONTAL);
        stateChip.setGravity(Gravity.CENTER_VERTICAL);
        stateChip.setPadding(dp(11), dp(6), dp(12), dp(6));

        stateDot = new View(this);
        LinearLayout.LayoutParams dotLp = new LinearLayout.LayoutParams(dp(8), dp(8));
        dotLp.rightMargin = dp(7);
        stateChip.addView(stateDot, dotLp);

        stateDotText = new TextView(this);
        stateDotText.setText("SEARCHING");
        stateDotText.setTextSize(9.5f);
        stateDotText.setTypeface(Typeface.DEFAULT_BOLD);
        stateChip.addView(stateDotText);

        FrameLayout.LayoutParams chipLp = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.TOP | Gravity.START);
        chipLp.leftMargin = dp(16);
        chipLp.topMargin = dp(16);
        frame.addView(stateChip, chipLp);

        // Layer 5b: Top-right Full screen shortcut pill
        heroFullBtn = new LinearLayout(this);
        heroFullIcon = new ImageView(this);
        heroFullLabel = new TextView(this);
        buildInlineButton(heroFullBtn, heroFullIcon, heroFullLabel, "Full screen", 30, 11,
                new View.OnClickListener() {
                    @Override
                    public void onClick(View v) {
                        if (!host.isEmpty()) openStream(screenUrl(host, screenPort));
                    }
                });
        heroFullBtn.setVisibility(View.GONE);
        FrameLayout.LayoutParams fullLp = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(30), Gravity.TOP | Gravity.END);
        fullLp.rightMargin = dp(16);
        fullLp.topMargin = dp(16);
        frame.addView(heroFullBtn, fullLp);

        // Layer 6: Bottom live caption (only shown over live video) + pinned 4-column Facts Sheet
        LinearLayout heroBottom = new LinearLayout(this);
        heroBottom.setOrientation(LinearLayout.VERTICAL);
        heroBottom.setPadding(dp(16), dp(12), dp(16), dp(16));

        heroLiveCaption = new LinearLayout(this);
        heroLiveCaption.setOrientation(LinearLayout.VERTICAL);
        heroLiveCaption.setPadding(dp(4), 0, dp(4), dp(12));
        heroLiveCaption.setVisibility(View.GONE);

        heroStateLabel = new TextView(this);
        heroStateLabel.setText("Live");
        heroStateLabel.setTextSize(24);
        heroStateLabel.setTypeface(Typeface.DEFAULT_BOLD);
        heroLiveCaption.addView(heroStateLabel);

        heroStateDetail = new TextView(this);
        heroStateDetail.setText("Tap anywhere for full screen and live PC audio.");
        heroStateDetail.setTextSize(11.5f);
        heroStateDetail.setPadding(0, dp(2), 0, 0);
        heroLiveCaption.addView(heroStateDetail);
        heroBottom.addView(heroLiveCaption);

        factsSheet = new LinearLayout(this);
        factsSheet.setOrientation(LinearLayout.HORIZONTAL);
        factsSheet.setPadding(dp(16), dp(11), dp(16), dp(12));
        TetherUi.setElevation(factsSheet, this, 4);

        factWatchLabel = new TextView(this);
        factWatchValue = new TextView(this);
        factsSheet.addView(makeFactCol(factWatchLabel, "WATCHING", factWatchValue, "0"));

        factDataLabel = new TextView(this);
        factDataValue = new TextView(this);
        factsSheet.addView(makeFactCol(factDataLabel, "DATA", factDataValue, "0 KB/s"));

        factScreenLabel = new TextView(this);
        factScreenValue = new TextView(this);
        factsSheet.addView(makeFactCol(factScreenLabel, "SCREEN", factScreenValue, "\u2014"));

        factSoundLabel = new TextView(this);
        factSoundValue = new TextView(this);
        factsSheet.addView(makeFactCol(factSoundLabel, "SOUND", factSoundValue, "\u2014"));

        heroBottom.addView(factsSheet, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        frame.addView(heroBottom, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT,
                Gravity.BOTTOM));

        return frame;
    }

    private LinearLayout makeFactCol(TextView cap, String label, TextView val, String initial) {
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        cap.setText(label);
        cap.setTextSize(9.5f);
        cap.setTypeface(Typeface.DEFAULT_BOLD);
        col.addView(cap);

        val.setText(initial);
        val.setTextSize(13.5f);
        val.setTypeface(Typeface.DEFAULT_BOLD);
        val.setSingleLine(true);
        val.setEllipsize(TextUtils.TruncateAt.END);
        val.setPadding(0, dp(3), 0, 0);
        col.addView(val);

        return col;
    }

    private LinearLayout buildSourcesCard() {
        sourcesCard = makeGlassCard(15, 12);
        sourcesTitle = new TextView(this);
        sourcesTitle.setText("Sources");
        sourcesTitle.setTextSize(14);
        sourcesTitle.setTypeface(Typeface.DEFAULT_BOLD);
        sourcesCard.addView(sourcesTitle);

        sourcesSubtitle = new TextView(this);
        sourcesSubtitle.setText("Control what your PC sends here.");
        sourcesSubtitle.setTextSize(10.5f);
        sourcesSubtitle.setPadding(0, dp(1), 0, dp(9));
        sourcesCard.addView(sourcesSubtitle);

        pcScreenTile = new FrameLayout(this);
        pcScreenIcon = new ImageView(this);
        pcScreenTitle = new TextView(this);
        pcScreenNote = new TextView(this);
        pcScreenSwitch = new TetherSwitchView(this);
        pcScreenSwitch.setOnCheckedChangeListener(new TetherSwitchView.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(TetherSwitchView view, boolean checked) {
                if (!syncingControls) {
                    if (sounds != null) { sounds.haptic(view, false); sounds.play(checked ? TetherSounds.TOGGLE_ON : TetherSounds.TOGGLE_OFF); }
                    sendPcControl("{\"screen\":" + (checked ? "true" : "false") + "}");
                }
            }
        });
        sourcesCard.addView(makeSwitchRow(pcScreenTile, pcScreenIcon, pcScreenTitle, "Screen",
                pcScreenNote, "Live PC desktop", pcScreenSwitch));

        pcSourceBtn = new LinearLayout(this);
        pcSourceBtn.setOrientation(LinearLayout.HORIZONTAL);
        pcSourceBtn.setGravity(Gravity.CENTER_VERTICAL);
        pcSourceBtn.setPadding(dp(11), dp(7), dp(11), dp(7));
        pcSourceBtn.setClickable(true);
        pcSourceBtn.setFocusable(false);
        TetherUi.attachSpringPress(pcSourceBtn, sounds, TetherSounds.CLICK);
        pcSourceBtn.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                openCaptureSourcePicker();
            }
        });
        pcSourceIcon = new ImageView(this);
        LinearLayout.LayoutParams sIconLp = new LinearLayout.LayoutParams(dp(13), dp(13));
        sIconLp.rightMargin = dp(8);
        pcSourceBtn.addView(pcSourceIcon, sIconLp);

        pcSourceLabel = new TextView(this);
        pcSourceLabel.setText("Source: Primary screen");
        pcSourceLabel.setTextSize(11);
        pcSourceLabel.setSingleLine(true);
        pcSourceLabel.setEllipsize(TextUtils.TruncateAt.END);
        pcSourceBtn.addView(pcSourceLabel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        LinearLayout.LayoutParams sBtnLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(32));
        sBtnLp.topMargin = dp(8);
        sourcesCard.addView(pcSourceBtn, sBtnLp);

        pcQualityBtn = new LinearLayout(this);
        pcQualityBtn.setOrientation(LinearLayout.HORIZONTAL);
        pcQualityBtn.setGravity(Gravity.CENTER_VERTICAL);
        pcQualityBtn.setPadding(dp(11), dp(7), dp(11), dp(7));
        pcQualityBtn.setClickable(true);
        pcQualityBtn.setFocusable(false);
        TetherUi.attachSpringPress(pcQualityBtn, sounds, TetherSounds.CLICK);
        pcQualityBtn.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                openQualityPicker();
            }
        });
        pcQualityIcon = new ImageView(this);
        LinearLayout.LayoutParams qIconLp = new LinearLayout.LayoutParams(dp(13), dp(13));
        qIconLp.rightMargin = dp(8);
        pcQualityBtn.addView(pcQualityIcon, qIconLp);

        pcQualityLabel = new TextView(this);
        pcQualityLabel.setText("Quality: Balanced \u00b7 720p");
        pcQualityLabel.setTextSize(11);
        pcQualityLabel.setSingleLine(true);
        pcQualityLabel.setEllipsize(TextUtils.TruncateAt.END);
        pcQualityBtn.addView(pcQualityLabel, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        LinearLayout.LayoutParams qBtnLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(32));
        qBtnLp.topMargin = dp(6);
        sourcesCard.addView(pcQualityBtn, qBtnLp);

        View gap = new View(this);
        sourcesCard.addView(gap, new LinearLayout.LayoutParams(1, dp(8)));

        pcSoundTile = new FrameLayout(this);
        pcSoundIcon = new ImageView(this);
        pcSoundTitle = new TextView(this);
        pcSoundNote = new TextView(this);
        pcSoundSwitch = new TetherSwitchView(this);
        pcSoundSwitch.setOnCheckedChangeListener(new TetherSwitchView.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(TetherSwitchView view, boolean checked) {
                if (!syncingControls) {
                    if (sounds != null) { sounds.haptic(view, false); sounds.play(checked ? TetherSounds.TOGGLE_ON : TetherSounds.TOGGLE_OFF); }
                    sendPcControl("{\"sound\":" + (checked ? "true" : "false") + "}");
                }
            }
        });
        sourcesCard.addView(makeSwitchRow(pcSoundTile, pcSoundIcon, pcSoundTitle, "Sound",
                pcSoundNote, "PC system audio (48 kHz)", pcSoundSwitch));

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(10);
        sourcesCard.setLayoutParams(lp);
        return sourcesCard;
    }

    private LinearLayout buildLinkCard() {
        linkCard = makeGlassCard(15, 12);

        LinearLayout head = new LinearLayout(this);
        head.setOrientation(LinearLayout.HORIZONTAL);
        head.setGravity(Gravity.CENTER_VERTICAL);

        linkTitle = new TextView(this);
        linkTitle.setText("Link");
        linkTitle.setTextSize(14);
        linkTitle.setTypeface(Typeface.DEFAULT_BOLD);
        head.addView(linkTitle, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        copyUrlBtn = new LinearLayout(this);
        copyUrlIcon = new ImageView(this);
        copyUrlLabel = new TextView(this);
        buildInlineButton(copyUrlBtn, copyUrlIcon, copyUrlLabel, "Copy", 26, 10, new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                copyCurrentLink();
            }
        });
        head.addView(copyUrlBtn);
        linkCard.addView(head);

        urlText = new TextView(this);
        urlText.setText("Not connected yet");
        urlText.setTypeface(Typeface.MONOSPACE);
        urlText.setTextSize(11);
        urlText.setPadding(0, dp(6), 0, 0);
        linkCard.addView(urlText);

        openStreamBtn = new LinearLayout(this);
        openStreamIcon = new ImageView(this);
        openStreamLabel = new TextView(this);
        buildInlineButton(openStreamBtn, openStreamIcon, openStreamLabel, "Open live stream", 36, 12,
                new View.OnClickListener() {
                    @Override
                    public void onClick(View v) {
                        if (!host.isEmpty()) openStream(screenUrl(host, screenPort));
                        else findOnNetwork(true);
                    }
                });
        LinearLayout.LayoutParams btnLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(36));
        btnLp.topMargin = dp(10);
        linkCard.addView(openStreamBtn, btnLp);

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(10);
        linkCard.setLayoutParams(lp);
        return linkCard;
    }

    private LinearLayout buildQuickRemoteCard() {
        remoteCard = makeGlassCard(15, 12);

        remoteTitle = new TextView(this);
        remoteTitle.setText("Quick remote");
        remoteTitle.setTextSize(14);
        remoteTitle.setTypeface(Typeface.DEFAULT_BOLD);
        remoteCard.addView(remoteTitle);

        remoteSubtitle = new TextView(this);
        remoteSubtitle.setText("Media, clipboard & Wi-Fi file drop.");
        remoteSubtitle.setTextSize(10.5f);
        remoteSubtitle.setPadding(0, dp(1), 0, dp(8));
        remoteCard.addView(remoteSubtitle);

        // Row 0: 1-Tap Gen-Z Vibe Modes (configures PC + launches fullscreen in that mode)
        LinearLayout vibeRow = makeRemoteRow(0);
        addRemoteChip(vibeRow, TetherIcons.ZAP, "Gaming", TetherSounds.TAB, new View.OnClickListener() {
            @Override public void onClick(View v) { launchVibeMode("gaming", "{\"quality\":\"smooth\",\"adaptive\":true,\"sound\":true}"); }
        });
        addRemoteChip(vibeRow, TetherIcons.SPARKLES, "Cinema", TetherSounds.TAB, new View.OnClickListener() {
            @Override public void onClick(View v) { launchVibeMode("cinema", "{\"quality\":\"sharp\",\"sound\":true}"); }
        });
        addRemoteChip(vibeRow, TetherIcons.EYE, "Study", TetherSounds.TAB, new View.OnClickListener() {
            @Override public void onClick(View v) { launchVibeMode("study", "{\"quality\":\"sharp\",\"adaptive\":true}"); }
        });
        addRemoteChip(vibeRow, TetherIcons.DESKTOP, "Present", TetherSounds.TAB, new View.OnClickListener() {
            @Override public void onClick(View v) { launchVibeMode("present", "{\"quality\":\"balanced\",\"adaptive\":true}"); }
        });
        remoteCard.addView(vibeRow);

        // Row 1: Media playback
        LinearLayout mediaRow = makeRemoteRow(6);
        addRemoteChip(mediaRow, TetherIcons.PREV, "Prev", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { sendRemoteShortcut("media_prev", "Previous track"); }
        });
        addRemoteChip(mediaRow, TetherIcons.PLAY, "Play", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { sendRemoteShortcut("media_play", "Play / Pause"); }
        });
        addRemoteChip(mediaRow, TetherIcons.NEXT, "Next", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { sendRemoteShortcut("media_next", "Next track"); }
        });
        remoteCard.addView(mediaRow);

        // Live PC Master Volume slider row (real WASAPI volume 0..100 + mute toggle)
        pcVolRow = new LinearLayout(this);
        pcVolRow.setOrientation(LinearLayout.HORIZONTAL);
        pcVolRow.setGravity(Gravity.CENTER_VERTICAL);
        pcVolRow.setPadding(dp(8), dp(5), dp(10), dp(5));

        pcVolMuteBtn = new FrameLayout(this);
        pcVolMuteBtn.setClickable(true);
        pcVolMuteBtn.setFocusable(false);
        TetherUi.attachSpringPress(pcVolMuteBtn, sounds, TetherSounds.CLICK);
        pcVolMuteIcon = new ImageView(this);
        pcVolMuteIcon.setScaleType(ImageView.ScaleType.CENTER);
        pcVolMuteBtn.addView(pcVolMuteIcon, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        pcVolMuteBtn.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
                    showFeedback("Connect to your PC first.", palette.warn);
                    return;
                }
                final boolean nextMuted = !lastStatus.pcMuted;
                pcClient.postVolume(host, screenPort, -1, Boolean.valueOf(nextMuted), new PcClient.ActionCallback() {
                    @Override
                    public void onDone(boolean ok, int code, String message) {
                        if (ok) pollStatusOnce();
                        else if (code == 403) showFeedback("View-only mode on PC.", palette.warn);
                    }
                });
            }
        });
        LinearLayout.LayoutParams muteLp = new LinearLayout.LayoutParams(dp(26), dp(26));
        muteLp.rightMargin = dp(6);
        pcVolRow.addView(pcVolMuteBtn, muteLp);

        pcVolSeek = new SeekBar(this);
        pcVolSeek.setMax(100);
        pcVolSeek.setProgress(70);
        pcVolSeek.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override
            public void onProgressChanged(SeekBar seekBar, int progress, boolean fromUser) {
                if (!fromUser) return;
                if (pcVolValue != null) pcVolValue.setText(progress + "%");
                long now = SystemClock.elapsedRealtime();
                if (now - pcVolLastSendAt >= 85 && !host.isEmpty() && pcClient != null && lastStatus.reachable) {
                    pcVolLastSendAt = now;
                    pcClient.postVolume(host, screenPort, progress, null, null);
                }
            }

            @Override
            public void onStartTrackingTouch(SeekBar seekBar) {
                pcVolTracking = true;
            }

            @Override
            public void onStopTrackingTouch(SeekBar seekBar) {
                pcVolTracking = false;
                if (!host.isEmpty() && pcClient != null && lastStatus.reachable) {
                    pcClient.postVolume(host, screenPort, seekBar.getProgress(), null, new PcClient.ActionCallback() {
                        @Override
                        public void onDone(boolean ok, int code, String message) {
                            if (code == 403) showFeedback("View-only mode on PC.", palette.warn);
                        }
                    });
                }
            }
        });
        pcVolRow.addView(pcVolSeek, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));

        pcVolValue = new TextView(this);
        pcVolValue.setText("--%");
        pcVolValue.setTextSize(10.5f);
        pcVolValue.setTypeface(Typeface.MONOSPACE);
        pcVolValue.setGravity(Gravity.END);
        LinearLayout.LayoutParams volTxtLp = new LinearLayout.LayoutParams(dp(34), ViewGroup.LayoutParams.WRAP_CONTENT);
        volTxtLp.leftMargin = dp(4);
        pcVolRow.addView(pcVolValue, volTxtLp);

        LinearLayout.LayoutParams volRowLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        volRowLp.topMargin = dp(6);
        remoteCard.addView(pcVolRow, volRowLp);

        // Row 2: Bidirectional clipboard sync
        LinearLayout clipRow = makeRemoteRow(6);
        addRemoteChip(clipRow, TetherIcons.CLIP_PULL, "Copy PC", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { pullClipboardFromPc(); }
        });
        addRemoteChip(clipRow, TetherIcons.CLIP_PUSH, "Send clip", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { pushClipboardToPc(); }
        });
        remoteCard.addView(clipRow);

        // Row 3: LAN File Drop & 1-Tap Full-Res PC Screenshot
        LinearLayout fileRow = makeRemoteRow(6);
        addRemoteChip(fileRow, TetherIcons.CAMERA, "Shot", TetherSounds.SHUTTER, new View.OnClickListener() {
            @Override public void onClick(View v) { capturePcScreenshot(); }
        });
        addRemoteChip(fileRow, TetherIcons.UPLOAD, "Send file", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { pickFileToSendToPc(); }
        });
        pcFilesLabel = addRemoteChip(fileRow, TetherIcons.FILES, "Files", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { openPcFilesPicker(); }
        });
        remoteCard.addView(fileRow);

        // Row 4: Power Tools (Live Window Manager, Open Link on PC, Macro Deck)
        LinearLayout proRow = makeRemoteRow(6);
        addRemoteChip(proRow, TetherIcons.WINDOW, "Apps", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { openWindowManagerDialog(); }
        });
        addRemoteChip(proRow, TetherIcons.LINK_OPEN, "Send URL", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { openSendUrlDialog(); }
        });
        addRemoteChip(proRow, TetherIcons.ZAP, "Macros", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { openMacrosPicker(); }
        });
        remoteCard.addView(proRow);

        // Row 5: PC quick shortcuts & power
        LinearLayout actRow = makeRemoteRow(6);
        addRemoteChip(actRow, TetherIcons.DESKTOP, "Desktop", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { sendRemoteShortcut("win_d", "Desktop"); }
        });
        addRemoteChip(actRow, TetherIcons.MOON, "Screen off", TetherSounds.CLICK, new View.OnClickListener() {
            @Override public void onClick(View v) { sendRemoteShortcut("monitor_off", "Monitor sleep"); }
        });
        addRemoteChip(actRow, TetherIcons.LOCK, "Power", TetherSounds.WARN, new View.OnClickListener() {
            @Override public void onClick(View v) { openPowerDialog(); }
        });
        remoteCard.addView(actRow);

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(10);
        remoteCard.setLayoutParams(lp);
        return remoteCard;
    }

    private LinearLayout makeRemoteRow(int topMarginDp) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        if (topMarginDp > 0) lp.topMargin = dp(topMarginDp);
        row.setLayoutParams(lp);
        return row;
    }

    private TextView addRemoteChip(LinearLayout row, int iconKind, String text, int cue, View.OnClickListener onClick) {
        LinearLayout btn = new LinearLayout(this);
        btn.setOrientation(LinearLayout.HORIZONTAL);
        btn.setGravity(Gravity.CENTER);
        btn.setClickable(true);
        btn.setFocusable(false);
        btn.setPadding(dp(6), dp(6), dp(6), dp(6));
        TetherUi.attachSpringPress(btn, sounds, cue);
        btn.setOnClickListener(onClick);

        ImageView ico = new ImageView(this);
        LinearLayout.LayoutParams icoLp = new LinearLayout.LayoutParams(dp(12), dp(12));
        icoLp.rightMargin = dp(5);
        btn.addView(ico, icoLp);

        TextView lbl = new TextView(this);
        lbl.setText(text);
        lbl.setTextSize(10.5f);
        lbl.setTypeface(Typeface.DEFAULT_BOLD);
        lbl.setSingleLine(true);
        lbl.setEllipsize(TextUtils.TruncateAt.END);
        btn.addView(lbl);

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, dp(32), 1f);
        if (row.getChildCount() > 0) lp.leftMargin = dp(6);
        row.addView(btn, lp);

        remoteGlassBtns.add(btn);
        remoteGlassIcons.add(ico);
        remoteGlassIconKinds.add(iconKind);
        remoteGlassLabels.add(lbl);
        return lbl;
    }

    private LinearLayout buildReverseCard() {
        reverseCard = makeGlassCard(15, 12);

        reverseTitle = new TextView(this);
        reverseTitle.setText("Tablet to PC");
        reverseTitle.setTextSize(14);
        reverseTitle.setTypeface(Typeface.DEFAULT_BOLD);
        reverseCard.addView(reverseTitle);

        reverseSubtitle = new TextView(this);
        reverseSubtitle.setText("Share this tablet back to your PC.");
        reverseSubtitle.setTextSize(10.5f);
        reverseSubtitle.setPadding(0, dp(1), 0, dp(9));
        reverseCard.addView(reverseSubtitle);

        revScreenTile = new FrameLayout(this);
        revScreenIcon = new ImageView(this);
        revScreenTitle = new TextView(this);
        revScreenNote = new TextView(this);
        revScreenSwitch = new TetherSwitchView(this);
        revScreenSwitch.setOnCheckedChangeListener(new TetherSwitchView.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(TetherSwitchView view, boolean checked) {
                if (syncingControls) return;
                if (checked) {
                    if (host.isEmpty()) {
                        view.setChecked(false, false);
                        showFeedback("Connect to a PC first.", palette.warn);
                        return;
                    }
                    view.setChecked(false, false);
                    askScreen();
                } else if (reverse != null) {
                    reverse.stopScreen();
                }
            }
        });
        reverseCard.addView(makeSwitchRow(revScreenTile, revScreenIcon, revScreenTitle, "Tablet screen",
                revScreenNote, "Mirror this screen to PC", revScreenSwitch));

        View gap = new View(this);
        reverseCard.addView(gap, new LinearLayout.LayoutParams(1, dp(8)));

        revMicTile = new FrameLayout(this);
        revMicIcon = new ImageView(this);
        revMicTitle = new TextView(this);
        revMicNote = new TextView(this);
        revMicSwitch = new TetherSwitchView(this);
        revMicSwitch.setOnCheckedChangeListener(new TetherSwitchView.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(TetherSwitchView view, boolean checked) {
                if (syncingControls) return;
                if (checked) {
                    if (host.isEmpty()) {
                        view.setChecked(false, false);
                        showFeedback("Connect to a PC first.", palette.warn);
                        return;
                    }
                    view.setChecked(false, false);
                    askMic();
                } else if (reverse != null) {
                    reverse.stopMic();
                }
            }
        });
        reverseCard.addView(makeSwitchRow(revMicTile, revMicIcon, revMicTitle, "Tablet mic",
                revMicNote, "Send microphone to PC", revMicSwitch));

        railMicTrack = new FrameLayout(this);
        railMicFill = new View(this);
        railMicTrack.addView(railMicFill, new FrameLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT));
        LinearLayout.LayoutParams meterLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(4));
        meterLp.topMargin = dp(8);
        reverseCard.addView(railMicTrack, meterLp);

        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        lp.bottomMargin = dp(2);
        reverseCard.setLayoutParams(lp);
        return reverseCard;
    }

    // ----- Connect Page (Scan Strip + 3 Equal Bench Cards) -------------------

    private ScrollView buildConnectPage() {
        ScrollView scroll = new ScrollView(this);
        scroll.setFillViewport(true);
        scroll.setVerticalScrollBarEnabled(false);
        scroll.setDescendantFocusability(ViewGroup.FOCUS_BEFORE_DESCENDANTS);
        scroll.setFocusableInTouchMode(true);

        LinearLayout stack = new LinearLayout(this);
        stack.setOrientation(LinearLayout.VERTICAL);

        scanCard = makeGlassCard(18, 15);
        LinearLayout scanRow = new LinearLayout(this);
        scanRow.setOrientation(LinearLayout.HORIZONTAL);
        scanRow.setGravity(Gravity.CENTER_VERTICAL);

        scanHeroTile = new FrameLayout(this);
        scanHeroIcon = new ImageView(this);
        scanHeroIcon.setScaleType(ImageView.ScaleType.CENTER);
        scanHeroTile.addView(scanHeroIcon, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        LinearLayout.LayoutParams tileLp = new LinearLayout.LayoutParams(dp(58), dp(58));
        tileLp.rightMargin = dp(16);
        scanRow.addView(scanHeroTile, tileLp);

        LinearLayout scanWords = new LinearLayout(this);
        scanWords.setOrientation(LinearLayout.VERTICAL);

        scanTitle = new TextView(this);
        scanTitle.setText("Scan to open");
        scanTitle.setTextSize(20);
        scanTitle.setTypeface(Typeface.DEFAULT_BOLD);
        scanWords.addView(scanTitle);

        scanBody = new TextView(this);
        scanBody.setText("Point the tablet camera at the QR code on your PC. Tether also finds your PC automatically over Wi-Fi.");
        scanBody.setTextSize(11.5f);
        scanBody.setPadding(0, dp(3), 0, dp(10));
        scanWords.addView(scanBody);

        LinearLayout scanBtns = new LinearLayout(this);
        scanBtns.setOrientation(LinearLayout.HORIZONTAL);

        scanPrimaryBtn = new LinearLayout(this);
        scanPrimaryIcon = new ImageView(this);
        scanPrimaryLabel = new TextView(this);
        buildInlineButton(scanPrimaryBtn, scanPrimaryIcon, scanPrimaryLabel, "Scan QR code", 36, 12,
                new View.OnClickListener() {
                    @Override
                    public void onClick(View v) {
                        startScan();
                    }
                });
        LinearLayout.LayoutParams spLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(36));
        spLp.rightMargin = dp(10);
        scanBtns.addView(scanPrimaryBtn, spLp);

        findNetBtn = new LinearLayout(this);
        findNetIcon = new ImageView(this);
        findNetLabel = new TextView(this);
        buildInlineButton(findNetBtn, findNetIcon, findNetLabel, "Find on network", 36, 12,
                new View.OnClickListener() {
                    @Override
                    public void onClick(View v) {
                        findOnNetwork(true);
                    }
                });
        scanBtns.addView(findNetBtn, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, dp(36)));

        scanWords.addView(scanBtns);
        scanRow.addView(scanWords, new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f));
        scanCard.addView(scanRow);

        LinearLayout.LayoutParams scanLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        scanLp.bottomMargin = dp(12);
        stack.addView(scanCard, scanLp);

        connectCardGrid = new LinearLayout(this);
        connectCardGrid.setOrientation(LinearLayout.HORIZONTAL);
        connectCardGrid.setBaselineAligned(false);

        connectCardGrid.addView(buildAddressCard());
        connectCardGrid.addView(buildMicRouteCard());
        connectCardGrid.addView(buildPreferencesCard());

        stack.addView(connectCardGrid, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        scroll.addView(stack, new ScrollView.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
        return scroll;
    }

    private LinearLayout buildAddressCard() {
        addrCard = makeGlassCard(16, 14);

        addrTitle = new TextView(this);
        addrTitle.setText("PC address");
        addrTitle.setTextSize(15);
        addrTitle.setTypeface(Typeface.DEFAULT_BOLD);
        addrCard.addView(addrTitle);

        addrBody = new TextView(this);
        addrBody.setText("Filled in automatically over Wi-Fi. Type an address only as a fallback.");
        addrBody.setTextSize(11);
        addrBody.setPadding(0, dp(3), 0, dp(10));
        addrCard.addView(addrBody);

        addrCaption = new TextView(this);
        addrCaption.setText("LOCAL ADDRESS");
        addrCaption.setTextSize(9.5f);
        addrCaption.setTypeface(Typeface.DEFAULT_BOLD);
        addrCaption.setPadding(0, 0, 0, dp(5));
        addrCard.addView(addrCaption);

        addressField = new EditText(this);
        addressField.setHint(R.string.address_hint);
        addressField.setSingleLine(true);
        addressField.setTextSize(12);
        addressField.setTypeface(Typeface.MONOSPACE);
        addressField.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        addressField.setImeOptions(EditorInfo.IME_ACTION_GO);
        addressField.setPadding(dp(11), dp(8), dp(11), dp(8));
        addressField.setOnEditorActionListener(new TextView.OnEditorActionListener() {
            @Override
            public boolean onEditorAction(TextView v, int actionId, android.view.KeyEvent event) {
                if (actionId == EditorInfo.IME_ACTION_GO || actionId == EditorInfo.IME_ACTION_DONE) {
                    connectFromField();
                    return true;
                }
                return false;
            }
        });
        LinearLayout.LayoutParams fieldLp = new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(36));
        fieldLp.bottomMargin = dp(10);
        addrCard.addView(addressField, fieldLp);

        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);

        connectBtn = new LinearLayout(this);
        connectBtnIcon = new ImageView(this);
        connectBtnLabel = new TextView(this);
        buildInlineButton(connectBtn, connectBtnIcon, connectBtnLabel, "Connect", 34, 12, new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                connectFromField();
            }
        });
        LinearLayout.LayoutParams cLp = new LinearLayout.LayoutParams(0, dp(34), 1f);
        cLp.rightMargin = dp(8);
        row.addView(connectBtn, cLp);

        copyAddrBtn = new LinearLayout(this);
        copyAddrIcon = new ImageView(this);
        copyAddrLabel = new TextView(this);
        buildInlineButton(copyAddrBtn, copyAddrIcon, copyAddrLabel, "Copy link", 34, 12, new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                copyCurrentLink();
            }
        });
        row.addView(copyAddrBtn, new LinearLayout.LayoutParams(0, dp(34), 1f));
        addrCard.addView(row);

        discoverStatus = new TextView(this);
        discoverStatus.setText("Searching for your PC...");
        discoverStatus.setTextSize(10.5f);
        discoverStatus.setPadding(0, dp(10), 0, 0);
        addrCard.addView(discoverStatus);

        return addrCard;
    }

    private LinearLayout buildMicRouteCard() {
        micCard = makeGlassCard(16, 14);

        micTitle = new TextView(this);
        micTitle.setText("Tablet microphone");
        micTitle.setTextSize(15);
        micTitle.setTypeface(Typeface.DEFAULT_BOLD);
        micCard.addView(micTitle);

        micBody = new TextView(this);
        micBody.setText("Pick where this tablet's microphone plays on your PC.");
        micBody.setTextSize(11);
        micBody.setPadding(0, dp(3), 0, dp(10));
        micCard.addView(micBody);

        micLevelCaption = new TextView(this);
        micLevelCaption.setText("LEVEL");
        micLevelCaption.setTextSize(9.5f);
        micLevelCaption.setTypeface(Typeface.DEFAULT_BOLD);
        micLevelCaption.setPadding(0, 0, 0, dp(5));
        micCard.addView(micLevelCaption);

        micCardTrack = new FrameLayout(this);
        micCardFill = new View(this);
        micCardTrack.addView(micCardFill, new FrameLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT));
        micCard.addView(micCardTrack, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, dp(6)));

        micRouteCaption = new TextView(this);
        micRouteCaption.setText("PC OUTPUT ROUTE");
        micRouteCaption.setTextSize(9.5f);
        micRouteCaption.setTypeface(Typeface.DEFAULT_BOLD);
        micRouteCaption.setPadding(0, dp(12), 0, dp(5));
        micCard.addView(micRouteCaption);

        micRouteTrack = new LinearLayout(this);
        micRouteTrack.setOrientation(LinearLayout.HORIZONTAL);
        micRouteTrack.setPadding(dp(3), dp(3), dp(3), dp(3));

        routeOffBtn = makeRoutePill("Off", "off");
        routeCableBtn = makeRoutePill("PC mic", "cable");
        routeSpeakersBtn = makeRoutePill("Speakers", "speakers");

        micRouteTrack.addView(routeOffBtn, new LinearLayout.LayoutParams(0, dp(30), 1f));
        micRouteTrack.addView(routeCableBtn, new LinearLayout.LayoutParams(0, dp(30), 1f));
        micRouteTrack.addView(routeSpeakersBtn, new LinearLayout.LayoutParams(0, dp(30), 1f));
        micCard.addView(micRouteTrack, new LinearLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        micRouteNote = new TextView(this);
        micRouteNote.setText("Connect to a PC to control where the tablet microphone plays.");
        micRouteNote.setTextSize(10.5f);
        micRouteNote.setPadding(0, dp(9), 0, 0);
        micCard.addView(micRouteNote);

        return micCard;
    }

    private TextView makeRoutePill(String label, final String route) {
        TextView tv = new TextView(this);
        tv.setText(label);
        tv.setTextSize(11);
        tv.setGravity(Gravity.CENTER);
        tv.setClickable(true);
        tv.setFocusable(false);
        TetherUi.attachSpringPress(tv, sounds, TetherSounds.TAB);
        tv.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                if (host.isEmpty()) {
                    showFeedback("Connect to a PC first.", palette.warn);
                    return;
                }
                sendPcControl("{\"micRoute\":\"" + route + "\"}");
            }
        });
        return tv;
    }

    private LinearLayout buildPreferencesCard() {
        prefsCard = makeGlassCard(16, 14);

        prefsTitle = new TextView(this);
        prefsTitle.setText("Companion");
        prefsTitle.setTextSize(15);
        prefsTitle.setTypeface(Typeface.DEFAULT_BOLD);
        prefsCard.addView(prefsTitle);

        prefsBody = new TextView(this);
        prefsBody.setText("Preferences stay on this tablet.");
        prefsBody.setTextSize(11);
        prefsBody.setPadding(0, dp(3), 0, dp(10));
        prefsCard.addView(prefsBody);

        autoOpenTitle = new TextView(this);
        autoOpenNote = new TextView(this);
        autoOpenSwitch = new TetherSwitchView(this);
        autoOpenSwitch.setChecked(autoOpenStream, false);
        autoOpenSwitch.setOnCheckedChangeListener(new TetherSwitchView.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(TetherSwitchView view, boolean checked) {
                autoOpenStream = checked;
                prefs().edit().putBoolean(KEY_AUTO_OPEN, checked).apply();
                if (sounds != null) { sounds.haptic(view, false); sounds.play(checked ? TetherSounds.TOGGLE_ON : TetherSounds.TOGGLE_OFF); }
            }
        });
        prefsCard.addView(makePrefRow(autoOpenTitle, "Auto-open stream",
                autoOpenNote, "Jump into full screen when PC is found", autoOpenSwitch));

        View gap = new View(this);
        prefsCard.addView(gap, new LinearLayout.LayoutParams(1, dp(10)));

        keepAwakeTitle = new TextView(this);
        keepAwakeNote = new TextView(this);
        keepAwakeSwitch = new TetherSwitchView(this);
        keepAwakeSwitch.setChecked(keepAwake, false);
        keepAwakeSwitch.setOnCheckedChangeListener(new TetherSwitchView.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(TetherSwitchView view, boolean checked) {
                keepAwake = checked;
                prefs().edit().putBoolean(KEY_KEEP_AWAKE, checked).apply();
                applyKeepAwakeFlag();
                if (sounds != null) { sounds.haptic(view, false); sounds.play(checked ? TetherSounds.TOGGLE_ON : TetherSounds.TOGGLE_OFF); }
            }
        });
        prefsCard.addView(makePrefRow(keepAwakeTitle, "Keep screen awake",
                keepAwakeNote, "Prevent dimming while Tether is open", keepAwakeSwitch));

        View gap2 = new View(this);
        prefsCard.addView(gap2, new LinearLayout.LayoutParams(1, dp(10)));

        uiSoundsTitle = new TextView(this);
        uiSoundsNote = new TextView(this);
        uiSoundsSwitch = new TetherSwitchView(this);
        uiSoundsSwitch.setChecked(uiSoundsEnabled, false);
        uiSoundsSwitch.setOnCheckedChangeListener(new TetherSwitchView.OnCheckedChangeListener() {
            @Override
            public void onCheckedChanged(TetherSwitchView view, boolean checked) {
                uiSoundsEnabled = checked;
                prefs().edit().putBoolean(KEY_UI_SOUNDS, checked).apply();
                if (sounds != null) {
                    sounds.setEnabled(checked);
                    if (checked) { sounds.haptic(view, false); sounds.play(TetherSounds.TOGGLE_ON); }
                }
            }
        });
        prefsCard.addView(makePrefRow(uiSoundsTitle, "UI sounds & haptics",
                uiSoundsNote, "Subtle tactile chimes and feedback on tap", uiSoundsSwitch));

        View gap3 = new View(this);
        prefsCard.addView(gap3, new LinearLayout.LayoutParams(1, dp(10)));

        batteryTitle = new TextView(this);
        batteryNote = new TextView(this);
        batteryBtn = new TextView(this);
        batteryBtn.setTextSize(11);
        batteryBtn.setTypeface(Typeface.DEFAULT_BOLD);
        batteryBtn.setGravity(Gravity.CENTER);
        batteryBtn.setPadding(dp(12), dp(7), dp(12), dp(7));
        batteryBtn.setClickable(true);
        batteryBtn.setFocusable(true);
        TetherUi.attachSpringPress(batteryBtn, sounds, TetherSounds.CLICK);
        batteryBtn.setOnClickListener(new View.OnClickListener() {
            @Override
            public void onClick(View v) {
                requestBatteryExemption();
            }
        });
        prefsCard.addView(makePrefRow(batteryTitle, "Background playback",
                batteryNote, "Stop Android/EMUI from sleeping Tether when locked", batteryBtn));
        updateBatteryOptUi();

        versionLabel = new TextView(this);
        versionLabel.setText(getString(R.string.version_label, versionName()));
        versionLabel.setTextSize(10.5f);
        versionLabel.setPadding(0, dp(12), 0, 0);
        prefsCard.addView(versionLabel);

        promiseLabel = new TextView(this);
        promiseLabel.setText("No account, no cloud: the tablet talks to this PC only.");
        promiseLabel.setTextSize(10);
        promiseLabel.setPadding(0, dp(3), 0, 0);
        prefsCard.addView(promiseLabel);

        return prefsCard;
    }

    // ----- Reusable Card / Row Builders --------------------------------------

    private LinearLayout makeGlassCard(int padH, int padV) {
        LinearLayout card = new LinearLayout(this);
        card.setOrientation(LinearLayout.VERTICAL);
        card.setPadding(dp(padH), dp(padV), dp(padH), dp(padV));
        TetherUi.setElevation(card, this, 4);
        return card;
    }

    private LinearLayout makeSwitchRow(FrameLayout tile, ImageView icon,
                                       TextView title, String titleText,
                                       TextView note, String noteText,
                                       TetherSwitchView toggle) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);

        icon.setScaleType(ImageView.ScaleType.CENTER);
        tile.addView(icon, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
        LinearLayout.LayoutParams tileLp = new LinearLayout.LayoutParams(dp(30), dp(30));
        tileLp.rightMargin = dp(10);
        row.addView(tile, tileLp);

        LinearLayout words = new LinearLayout(this);
        words.setOrientation(LinearLayout.VERTICAL);
        title.setText(titleText);
        title.setTextSize(12.5f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        words.addView(title);

        note.setText(noteText);
        note.setTextSize(10f);
        words.addView(note);

        LinearLayout.LayoutParams wordsLp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        wordsLp.rightMargin = dp(8);
        row.addView(words, wordsLp);
        row.addView(toggle);
        return row;
    }

    private LinearLayout makePrefRow(TextView title, String titleText,
                                     TextView note, String noteText,
                                     View toggle) {
        LinearLayout row = new LinearLayout(this);
        row.setOrientation(LinearLayout.HORIZONTAL);
        row.setGravity(Gravity.CENTER_VERTICAL);

        LinearLayout words = new LinearLayout(this);
        words.setOrientation(LinearLayout.VERTICAL);
        title.setText(titleText);
        title.setTextSize(12.5f);
        title.setTypeface(Typeface.DEFAULT_BOLD);
        words.addView(title);

        note.setText(noteText);
        note.setTextSize(10f);
        words.addView(note);

        LinearLayout.LayoutParams wordsLp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
        wordsLp.rightMargin = dp(8);
        row.addView(words, wordsLp);
        row.addView(toggle);
        return row;
    }

    private void buildInlineButton(LinearLayout btn, ImageView icon, TextView label,
                                   String text, int heightDp, int iconDp,
                                   View.OnClickListener onClick) {
        btn.setOrientation(LinearLayout.HORIZONTAL);
        btn.setGravity(Gravity.CENTER);
        btn.setPadding(dp(12), 0, dp(12), 0);
        btn.setMinimumHeight(dp(heightDp));
        btn.setClickable(true);
        btn.setFocusable(false);
        TetherUi.attachSpringPress(btn, sounds, TetherSounds.CLICK);
        btn.setOnClickListener(onClick);

        LinearLayout.LayoutParams iconLp = new LinearLayout.LayoutParams(dp(iconDp), dp(iconDp));
        iconLp.rightMargin = dp(6);
        btn.addView(icon, iconLp);

        label.setText(text);
        label.setTextSize(11.5f);
        label.setTypeface(Typeface.DEFAULT_BOLD);
        btn.addView(label);
    }

    private void buildTextOnlyButton(LinearLayout btn, TextView label, String text, int heightDp,
                                     View.OnClickListener onClick) {
        btn.setOrientation(LinearLayout.HORIZONTAL);
        btn.setGravity(Gravity.CENTER);
        btn.setPadding(dp(12), 0, dp(12), 0);
        btn.setMinimumHeight(dp(heightDp));
        btn.setClickable(true);
        btn.setFocusable(false);
        TetherUi.attachSpringPress(btn, sounds, TetherSounds.CLICK);
        btn.setOnClickListener(onClick);

        label.setText(text);
        label.setTextSize(11.5f);
        label.setTypeface(Typeface.DEFAULT_BOLD);
        btn.addView(label);
    }

    // ----- Responsive Layout & Tab Switching ----------------------------------

    private static void detachFromParent(View v) {
        if (v != null && v.getParent() instanceof ViewGroup) {
            ((ViewGroup) v.getParent()).removeView(v);
        }
    }

    private void applyResponsiveLayout() {
        int widthDp = Math.round(getResources().getDisplayMetrics().widthPixels
                / getResources().getDisplayMetrics().density);
        boolean wide = widthDp >= 700;
        brandSubtitle.setVisibility(widthDp >= 540 ? View.VISIBLE : View.GONE);

        if (wideLayoutApplied == null || wideLayoutApplied.booleanValue() != wide) {
            wideLayoutApplied = wide;
            detachFromParent(heroFrame);
            detachFromParent(railStack);
            detachFromParent(railScroll);
            streamWideRow.removeAllViews();
            streamPortraitStack.removeAllViews();
            railScroll.removeAllViews();

            if (wide) {
                streamWideRow.setVisibility(View.VISIBLE);
                streamPortraitScroll.setVisibility(View.GONE);

                LinearLayout.LayoutParams heroLp = new LinearLayout.LayoutParams(
                        0, ViewGroup.LayoutParams.MATCH_PARENT, 1f);
                heroLp.rightMargin = dp(16);
                streamWideRow.addView(heroFrame, heroLp);

                railScroll.addView(railStack, new ScrollView.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
                streamWideRow.addView(railScroll, new LinearLayout.LayoutParams(
                        dp(312), ViewGroup.LayoutParams.MATCH_PARENT));
                railScroll.scrollTo(0, 0);
            } else {
                streamWideRow.setVisibility(View.GONE);
                streamPortraitScroll.setVisibility(View.VISIBLE);

                LinearLayout.LayoutParams heroLp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, dp(300));
                heroLp.bottomMargin = dp(12);
                streamPortraitStack.addView(heroFrame, heroLp);

                streamPortraitStack.addView(railStack, new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));
                streamPortraitScroll.scrollTo(0, 0);
            }
        }

        // Connect page: 3 equal cards side-by-side in landscape, stacked in portrait
        connectCardGrid.setOrientation(wide ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        LinearLayout[] bench = new LinearLayout[]{addrCard, micCard, prefsCard};
        for (int i = 0; i < bench.length; i++) {
            LinearLayout.LayoutParams lp;
            if (wide) {
                lp = new LinearLayout.LayoutParams(0, ViewGroup.LayoutParams.MATCH_PARENT, 1f);
                lp.rightMargin = i < bench.length - 1 ? dp(12) : 0;
                lp.bottomMargin = dp(4);
            } else {
                lp = new LinearLayout.LayoutParams(
                        ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT);
                lp.bottomMargin = dp(10);
            }
            bench[i].setLayoutParams(lp);
        }

        // Fact columns equal weights
        for (int i = 0; i < factsSheet.getChildCount(); i++) {
            LinearLayout.LayoutParams colLp = new LinearLayout.LayoutParams(
                    0, ViewGroup.LayoutParams.WRAP_CONTENT, 1f);
            if (i > 0) colLp.leftMargin = dp(10);
            factsSheet.getChildAt(i).setLayoutParams(colLp);
        }
    }

    private void selectTab(boolean connect, boolean animate) {
        onConnectTab = connect;
        streamHost.setVisibility(connect ? View.GONE : View.VISIBLE);
        connectScroll.setVisibility(connect ? View.VISIBLE : View.GONE);
        if (connect) {
            connectScroll.scrollTo(0, 0);
            stopHeroPreview();
        } else {
            railScroll.scrollTo(0, 0);
            streamPortraitScroll.scrollTo(0, 0);
            syncHeroPreviewStream();
        }

        brandSubtitle.setText(connect
                ? "Scan, microphone route, and PC link settings"
                : "Your PC, live on this tablet");
        updateTabVisuals();

        if (animate) {
            View target = connect ? connectScroll : streamHost;
            target.setAlpha(0f);
            target.setTranslationY(dp(8));
            target.animate().alpha(1f).translationY(0f).setDuration(220).start();
        }
    }

    // ----- Theme Engine (Light / Dark / Follow System, synced with WebView) --

    private void setThemeMode(String mode) {
        if (themeMode.equals(mode)) return;
        themeMode = mode;
        prefs().edit().putString(KEY_THEME, mode).apply();
        palette = resolvePalette();
        applyTheme();
        syncWebTheme();
    }

    private TetherPalette resolvePalette() {
        if (THEME_LIGHT.equals(themeMode)) return TetherPalette.LIGHT;
        if (THEME_DARK.equals(themeMode)) return TetherPalette.DARK;
        int night = getResources().getConfiguration().uiMode & Configuration.UI_MODE_NIGHT_MASK;
        return TetherPalette.of(night == Configuration.UI_MODE_NIGHT_YES);
    }

    private void applyTheme() {
        TetherPalette p = palette;
        backdrop.setPalette(p);

        brandTitle.setTextColor(p.text);
        brandSubtitle.setTextColor(p.muted);

        themeTrack.setBackground(TetherUi.solidRound(this, p.trackSurface, 13));
        tabTrack.setBackground(TetherUi.solidRound(this, p.trackSurface, 13));
        updateThemeButtons();
        updateTabVisuals();

        // Sound-only & empty stage copy
        soundOnlyGlow.setGlowColor(p.soundGlow);
        soundOnlyBars.setBarColor(p.accent);
        soundOnlyCap.setTextColor(p.accentText);
        soundOnlyTitle.setTextColor(p.text);
        soundOnlyNote.setTextColor(p.muted);
        emptyStateTitle.setTextColor(p.text);
        emptyStateDetail.setTextColor(p.muted);

        // Live overlay typography (always light ink over video)
        heroStateLabel.setTextColor(p.onImageText);
        heroStateDetail.setTextColor(p.onImageMuted);

        // Right-rail glass cards
        sourcesCard.setBackground(TetherUi.cardBg(this, p));
        sourcesTitle.setTextColor(p.text);
        sourcesSubtitle.setTextColor(p.muted);
        pcScreenTile.setBackground(TetherUi.solidRound(this, p.chip, 10));
        pcScreenIcon.setImageDrawable(TetherIcons.icon(TetherIcons.EYE, p.text, dp(15)));
        pcScreenTitle.setTextColor(p.text);
        pcScreenNote.setTextColor(p.muted);
        pcScreenSwitch.setPalette(p);
        pcSourceBtn.setBackground(TetherUi.glassButtonBg(this, p, 10));
        pcSourceIcon.setImageDrawable(TetherIcons.icon(TetherIcons.MONITOR, p.accentText, dp(13)));
        pcSourceLabel.setTextColor(p.text);
        pcQualityBtn.setBackground(TetherUi.glassButtonBg(this, p, 10));
        pcQualityIcon.setImageDrawable(TetherIcons.icon(TetherIcons.EYE, p.accentText, dp(13)));
        pcQualityLabel.setTextColor(p.text);

        pcSoundTile.setBackground(TetherUi.solidRound(this, p.chip, 10));
        pcSoundIcon.setImageDrawable(TetherIcons.icon(TetherIcons.ACTIVITY, p.text, dp(15)));
        pcSoundTitle.setTextColor(p.text);
        pcSoundNote.setTextColor(p.muted);
        pcSoundSwitch.setPalette(p);

        linkCard.setBackground(TetherUi.cardBg(this, p));
        linkTitle.setTextColor(p.text);
        copyUrlBtn.setBackground(TetherUi.glassButtonBg(this, p, 10));
        copyUrlIcon.setImageDrawable(TetherIcons.icon(TetherIcons.COPY, p.text, dp(11)));
        copyUrlLabel.setTextColor(p.text);
        urlText.setTextColor(p.accentText);
        openStreamBtn.setBackground(TetherUi.primaryButtonBg(this, p));
        openStreamIcon.setImageDrawable(TetherIcons.icon(TetherIcons.ARROW_UP, p.onAccent, dp(13)));
        openStreamLabel.setTextColor(p.onAccent);

        remoteCard.setBackground(TetherUi.cardBg(this, p));
        remoteTitle.setTextColor(p.text);
        remoteSubtitle.setTextColor(p.muted);
        if (pcVolRow != null) {
            pcVolRow.setBackground(TetherUi.solidRound(this, p.chip, 10));
            pcVolMuteBtn.setBackground(TetherUi.glassButtonBg(this, p, 8));
            pcVolMuteIcon.setImageDrawable(TetherIcons.icon(
                    lastStatus.pcMuted ? TetherIcons.VOL_MUTE : TetherIcons.VOL_UP,
                    lastStatus.pcMuted ? p.bad : p.text, dp(12)));
            if (pcVolSeek.getProgressDrawable() != null) {
                pcVolSeek.getProgressDrawable().setColorFilter(p.accent, PorterDuff.Mode.SRC_IN);
            }
            if (pcVolSeek.getThumb() != null) {
                pcVolSeek.getThumb().setColorFilter(p.accent, PorterDuff.Mode.SRC_IN);
            }
            pcVolValue.setTextColor(p.muted);
        }
        for (int i = 0; i < remoteGlassBtns.size(); i++) {
            remoteGlassBtns.get(i).setBackground(TetherUi.glassButtonBg(this, p, 10));
            remoteGlassLabels.get(i).setTextColor(p.text);
            int kind = remoteGlassIconKinds.get(i);
            int tint = (kind == TetherIcons.CAMERA || kind == TetherIcons.WINDOW || kind == TetherIcons.ZAP || kind == TetherIcons.LINK_OPEN)
                    ? p.accentText : p.text;
            remoteGlassIcons.get(i).setImageDrawable(TetherIcons.icon(kind, tint, dp(12)));
        }

        reverseCard.setBackground(TetherUi.cardBg(this, p));
        reverseTitle.setTextColor(p.text);
        reverseSubtitle.setTextColor(p.muted);
        revScreenTile.setBackground(TetherUi.solidRound(this, p.chip, 10));
        revScreenIcon.setImageDrawable(TetherIcons.icon(TetherIcons.TABLET, p.text, dp(15)));
        revScreenTitle.setTextColor(p.text);
        revScreenNote.setTextColor(p.muted);
        revScreenSwitch.setPalette(p);

        revMicTile.setBackground(TetherUi.solidRound(this, p.chip, 10));
        revMicIcon.setImageDrawable(TetherIcons.icon(TetherIcons.MIC, p.text, dp(15)));
        revMicTitle.setTextColor(p.text);
        revMicNote.setTextColor(p.muted);
        revMicSwitch.setPalette(p);
        railMicTrack.setBackground(TetherUi.solidRound(this, p.trackBg, 3));
        railMicFill.setBackground(TetherUi.solidRound(this, p.accent, 3));

        // Connect page cards
        scanCard.setBackground(TetherUi.cardBg(this, p));
        scanHeroTile.setBackground(TetherUi.solidRound(this, p.chip, 14));
        scanHeroIcon.setImageDrawable(TetherIcons.icon(TetherIcons.SCAN, p.accent, dp(26)));
        scanTitle.setTextColor(p.text);
        scanBody.setTextColor(p.muted);
        scanPrimaryBtn.setBackground(TetherUi.primaryButtonBg(this, p));
        scanPrimaryIcon.setImageDrawable(TetherIcons.icon(TetherIcons.SCAN, p.onAccent, dp(12)));
        scanPrimaryLabel.setTextColor(p.onAccent);
        findNetBtn.setBackground(TetherUi.glassButtonBg(this, p, 12));
        findNetIcon.setImageDrawable(TetherIcons.icon(TetherIcons.REFRESH, p.text, dp(12)));
        findNetLabel.setTextColor(p.text);

        addrCard.setBackground(TetherUi.cardBg(this, p));
        addrTitle.setTextColor(p.text);
        addrBody.setTextColor(p.muted);
        addrCaption.setTextColor(p.faint);
        addressField.setBackground(TetherUi.fieldBg(this, p));
        addressField.setTextColor(p.text);
        addressField.setHintTextColor(p.faint);
        connectBtn.setBackground(TetherUi.glassButtonBg(this, p, 10));
        connectBtnIcon.setImageDrawable(TetherIcons.icon(TetherIcons.WIFI, p.accentText, dp(12)));
        connectBtnLabel.setTextColor(p.text);
        copyAddrBtn.setBackground(TetherUi.glassButtonBg(this, p, 10));
        copyAddrIcon.setImageDrawable(TetherIcons.icon(TetherIcons.COPY, p.text, dp(12)));
        copyAddrLabel.setTextColor(p.text);
        discoverStatus.setTextColor(p.accentText);

        micCard.setBackground(TetherUi.cardBg(this, p));
        micTitle.setTextColor(p.text);
        micBody.setTextColor(p.muted);
        micLevelCaption.setTextColor(p.faint);
        micCardTrack.setBackground(TetherUi.solidRound(this, p.trackBg, 3));
        micCardFill.setBackground(TetherUi.solidRound(this, p.accent, 3));
        micRouteCaption.setTextColor(p.faint);
        micRouteTrack.setBackground(TetherUi.solidRound(this, p.trackSurface, 11));
        micRouteNote.setTextColor(p.muted);
        updateMicRouteButtons(lastStatus.micRoute);

        prefsCard.setBackground(TetherUi.cardBg(this, p));
        prefsTitle.setTextColor(p.text);
        prefsBody.setTextColor(p.muted);
        autoOpenTitle.setTextColor(p.text);
        autoOpenNote.setTextColor(p.muted);
        autoOpenSwitch.setPalette(p);
        keepAwakeTitle.setTextColor(p.text);
        keepAwakeNote.setTextColor(p.muted);
        keepAwakeSwitch.setPalette(p);
        uiSoundsTitle.setTextColor(p.text);
        uiSoundsNote.setTextColor(p.muted);
        uiSoundsSwitch.setPalette(p);
        if (batteryTitle != null) batteryTitle.setTextColor(p.text);
        if (batteryNote != null) batteryNote.setTextColor(p.muted);
        updateBatteryOptUi();
        versionLabel.setTextColor(p.faint);
        promiseLabel.setTextColor(p.faint);

        feedbackBar.setBackground(TetherUi.sheetBg(this, p, 14));
        applySystemBarTheme();
        applyPcStatus(lastStatus);
    }

    private void updateThemeButtons() {
        TetherPalette p = palette;
        boolean isLight = THEME_LIGHT.equals(themeMode);
        boolean isDark = THEME_DARK.equals(themeMode);
        boolean isSys = THEME_SYSTEM.equals(themeMode);

        themeLightBtn.setBackground(isLight ? TetherUi.solidRound(this, p.activePill, 9) : null);
        themeDarkBtn.setBackground(isDark ? TetherUi.solidRound(this, p.activePill, 9) : null);
        themeSystemBtn.setBackground(isSys ? TetherUi.solidRound(this, p.activePill, 9) : null);

        themeLightBtn.setImageDrawable(TetherIcons.icon(TetherIcons.SUN, isLight ? p.text : p.muted, dp(14)));
        themeDarkBtn.setImageDrawable(TetherIcons.icon(TetherIcons.MOON, isDark ? p.text : p.muted, dp(14)));
        themeSystemBtn.setImageDrawable(TetherIcons.icon(TetherIcons.MONITOR, isSys ? p.text : p.muted, dp(14)));
    }

    private void updateTabVisuals() {
        TetherPalette p = palette;
        boolean streamActive = !onConnectTab;

        streamTabBtn.setBackground(streamActive ? TetherUi.solidRound(this, p.activePill, 9) : null);
        streamTabIcon.setImageDrawable(TetherIcons.icon(TetherIcons.EYE, streamActive ? p.text : p.muted, dp(13)));
        streamTabText.setTextColor(streamActive ? p.text : p.muted);
        streamTabText.setTypeface(streamActive ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);

        connectTabBtn.setBackground(!streamActive ? TetherUi.solidRound(this, p.activePill, 9) : null);
        connectTabIcon.setImageDrawable(TetherIcons.icon(TetherIcons.WIFI, !streamActive ? p.text : p.muted, dp(13)));
        connectTabText.setTextColor(!streamActive ? p.text : p.muted);
        connectTabText.setTypeface(!streamActive ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);
    }

    private void applySystemBarTheme() {
        if (Build.VERSION.SDK_INT >= 21) {
            getWindow().setStatusBarColor(palette.windowStart);
            getWindow().setNavigationBarColor(palette.windowEnd);
        }
        if (Build.VERSION.SDK_INT >= 23 && (web == null || web.getVisibility() != View.VISIBLE) && scanner == null) {
            int flags = getWindow().getDecorView().getSystemUiVisibility();
            if (palette.dark) flags &= ~View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR;
            else flags |= View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR;
            getWindow().getDecorView().setSystemUiVisibility(flags);
        }
    }

    private void syncWebTheme() {
        if (web == null) return;
        String resolved = palette.dark ? THEME_DARK : THEME_LIGHT;
        web.setBackgroundColor(palette.windowStart);
        String script = "window.__tetherSetTheme && window.__tetherSetTheme('" + resolved + "')";
        try {
            web.evaluateJavascript(script, null);
        } catch (Exception ignored) {
        }
    }

    // ----- Live Hero Desktop Preview -----------------------------------------

    private void syncHeroPreviewStream() {
        boolean dashboardVisible = activityResumed && !onConnectTab
                && (web == null || web.getVisibility() != View.VISIBLE)
                && scanner == null;
        boolean wantLivePicture = dashboardVisible && !host.isEmpty()
                && lastStatus.reachable && lastStatus.screen;

        if (wantLivePicture) {
            previewClient.start(host, screenPort);
        } else {
            stopHeroPreview();
        }
    }

    private void stopHeroPreview() {
        if (previewClient != null) previewClient.stop();
        hasHeroFrame = false;
        if (heroPreviewImage != null) {
            heroPreviewImage.setImageBitmap(null);
            heroPreviewImage.setVisibility(View.GONE);
        }
        lastHeroBitmap = null;
    }

    private void onHeroFrameArrived(Bitmap bitmap) {
        if (bitmap == null || !lastStatus.reachable || !lastStatus.screen) return;
        lastHeroBitmap = bitmap;
        heroPreviewImage.setImageBitmap(bitmap);
        if (!hasHeroFrame) {
            hasHeroFrame = true;
            updateHeroSurfaceMode();
        }
    }

    /**
     * Switches the Hero cleanly between:
     * 1) Live PC screen video (dark bed + bottom scrim + light-on-image overlays)
     * 2) Sound-Only stage (frosted theme glass + Rose glow + 7 animated bars + no duplicate caption)
     * 3) Paused / Searching / Offline stage (frosted theme glass + Tether mark + clear guidance)
     */
    private void updateHeroSurfaceMode() {
        TetherPalette p = palette;
        boolean liveVideo = lastStatus.reachable && lastStatus.screen && hasHeroFrame;
        boolean soundOnly = lastStatus.reachable && !lastStatus.screen && lastStatus.sound;

        heroPreviewImage.setVisibility(liveVideo ? View.VISIBLE : View.GONE);
        heroImageScrim.setVisibility(liveVideo ? View.VISIBLE : View.GONE);
        heroLiveCaption.setVisibility(liveVideo ? View.VISIBLE : View.GONE);

        soundOnlyGlow.setVisibility(soundOnly ? View.VISIBLE : View.GONE);
        soundOnlyLayer.setVisibility(soundOnly ? View.VISIBLE : View.GONE);

        emptyStateLayer.setVisibility(!liveVideo && !soundOnly ? View.VISIBLE : View.GONE);
        heroFullBtn.setVisibility(lastStatus.reachable ? View.VISIBLE : View.GONE);

        if (liveVideo) {
            heroFrame.setBackground(TetherUi.solidRound(this, p.frameBg, 22));
            stateChip.setBackground(TetherUi.solidRound(this, p.stateChipBg, 11));
            stateDotText.setTextColor(p.onImageText);

            heroFullBtn.setBackground(TetherUi.solidRound(this, p.stateChipBg, 10));
            heroFullIcon.setImageDrawable(TetherIcons.icon(TetherIcons.FULLSCREEN, p.onImageText, dp(11)));
            heroFullLabel.setTextColor(p.onImageText);

            factsSheet.setBackground(TetherUi.sheetOverImageBg(this, p, 16));
            applyFactsColors(p.onImageMuted, p.onImageText);
        } else {
            heroFrame.setBackground(TetherUi.stageBg(this, p));
            stateChip.setBackground(TetherUi.solidRound(this, p.stateChipOverStageBg, 11));
            stateDotText.setTextColor(p.text);

            heroFullBtn.setBackground(TetherUi.glassButtonBg(this, p, 10));
            heroFullIcon.setImageDrawable(TetherIcons.icon(TetherIcons.FULLSCREEN, p.text, dp(11)));
            heroFullLabel.setTextColor(p.text);

            factsSheet.setBackground(TetherUi.sheetBg(this, p, 16));
            applyFactsColors(p.muted, p.text);
        }
    }

    private void applyFactsColors(int labelColor, int valueColor) {
        factWatchLabel.setTextColor(labelColor);
        factWatchValue.setTextColor(valueColor);
        factDataLabel.setTextColor(labelColor);
        factDataValue.setTextColor(valueColor);
        factScreenLabel.setTextColor(labelColor);
        factScreenValue.setTextColor(valueColor);
        factSoundLabel.setTextColor(labelColor);
        factSoundValue.setTextColor(valueColor);
    }

    // ----- Live Status Sync & Bidirectional Control --------------------------

    private void startPolling() {
        if (pollingActive) return;
        pollingActive = true;
        mainHandler.post(statusPoller);
        mainHandler.post(levelPoller);
    }

    private void stopPolling() {
        pollingActive = false;
        mainHandler.removeCallbacks(statusPoller);
        mainHandler.removeCallbacks(levelPoller);
    }

    private void pollStatusOnce() {
        if (host.isEmpty() || pcClient == null) return;
        pcClient.fetchStatus(host, screenPort, new PcClient.Callback() {
            @Override
            public void onStatus(PcClient.Status status) {
                applyPcStatus(status);
            }
        });
    }

    private void openCaptureSourcePicker() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first to pick a screen or app.", palette.warn);
            return;
        }
        pcSourceLabel.setText("Loading screens & apps...");
        pcClient.fetchSources(host, screenPort, new PcClient.SourcesCallback() {
            @Override
            public void onSources(String activeId, final List<PcClient.CaptureSource> sources) {
                updateSourcePillLabel(lastStatus);
                if (sources == null || sources.isEmpty()) {
                    showFeedback("Update Tether on your PC to pick a specific screen or app.", palette.warn);
                    return;
                }
                CharSequence[] labels = new CharSequence[sources.size()];
                int checked = -1;
                for (int i = 0; i < sources.size(); i++) {
                    PcClient.CaptureSource item = sources.get(i);
                    String prefix = "window".equalsIgnoreCase(item.kind) ? "[App] " : "[Screen] ";
                    String tail = item.detail == null || item.detail.isEmpty() ? "" : (" (" + item.detail + ")");
                    labels[i] = prefix + item.label + tail;
                    if (item.id.equalsIgnoreCase(activeId)) checked = i;
                }
                new AlertDialog.Builder(MainActivity.this)
                        .setTitle("Share screen or app")
                        .setSingleChoiceItems(labels, checked, new DialogInterface.OnClickListener() {
                            @Override
                            public void onClick(DialogInterface dialog, int which) {
                                dialog.dismiss();
                                if (which >= 0 && which < sources.size()) {
                                    PcClient.CaptureSource picked = sources.get(which);
                                    sendPcControl("{\"source\":" + JSONObject.quote(picked.id) + "}");
                                }
                            }
                        })
                        .setNegativeButton("Cancel", null)
                        .show();
            }
        });
    }

    private void updateSourcePillLabel(PcClient.Status s) {
        if (pcSourceLabel == null) return;
        if (s == null || !s.reachable) {
            pcSourceLabel.setText("Pick screen or app");
            pcScreenNote.setText("Live PC desktop");
            if (pcQualityLabel != null) pcQualityLabel.setText("Quality: Balanced \u00b7 720p");
            if (pcFilesLabel != null) pcFilesLabel.setText("PC files");
            return;
        }
        String lbl = (s.sourceLabel == null || s.sourceLabel.isEmpty()) ? "Primary screen" : s.sourceLabel;
        boolean isWin = s.sourceId != null && s.sourceId.startsWith("window:");
        pcSourceLabel.setText((isWin ? "App: " : "Screen: ") + lbl);
        pcScreenNote.setText(isWin ? ("Window \u00b7 " + lbl) : lbl);

        if (pcQualityLabel != null) {
            String q = s.quality == null ? "balanced" : s.quality.toLowerCase(Locale.US);
            String qName = "sharp".equals(q) ? "Sharp \u00b7 1080p"
                    : ("smooth".equals(q) ? "Smooth \u00b7 60fps"
                    : ("low".equals(q) ? "Low Wi-Fi \u00b7 540p" : "Balanced \u00b7 720p"));
            pcQualityLabel.setText("Quality: " + qName);
        }
        if (pcFilesLabel != null) {
            pcFilesLabel.setText(s.fileCount > 0 ? ("Files (" + s.fileCount + ")") : "Files");
        }
        if (pcVolSeek != null && pcVolValue != null && !pcVolTracking) {
            if (s.pcVol >= 0) {
                pcVolSeek.setProgress(s.pcVol);
                pcVolValue.setText(s.pcMuted ? "Mute" : (s.pcVol + "%"));
                pcVolMuteIcon.setImageDrawable(TetherIcons.icon(
                        s.pcMuted ? TetherIcons.VOL_MUTE : TetherIcons.VOL_UP,
                        s.pcMuted ? palette.bad : palette.text, dp(12)));
            } else {
                pcVolValue.setText("--%");
            }
        }
        if (remoteSubtitle != null) {
            if (s.ramTotalGb > 0) {
                remoteSubtitle.setText(String.format(Locale.US,
                        "CPU %d%% \u00b7 RAM %d%% (%.1f/%.0fG)%s",
                        s.cpuPct, s.ramPct, s.ramUsedGb, s.ramTotalGb,
                        s.batteryPct >= 0 ? (" \u00b7 " + (s.onAc ? "AC " : "Bat ") + s.batteryPct + "%") : ""));
            } else {
                remoteSubtitle.setText("Media, windows, URLs & Wi-Fi file drop.");
            }
        }
    }

    private void openQualityPicker() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first to change quality.", palette.warn);
            return;
        }
        final String[] ids = new String[]{"sharp", "balanced", "smooth", "low"};
        final CharSequence[] labels = new CharSequence[]{
                "Sharp \u00b7 1080p 30 fps",
                "Balanced \u00b7 720p 30 fps",
                "Smooth \u00b7 720p 60 fps",
                "Low Wi-Fi \u00b7 540p 20 fps"
        };
        String cur = lastStatus.quality == null ? "balanced" : lastStatus.quality.toLowerCase(Locale.US);
        int checked = 1;
        for (int i = 0; i < ids.length; i++) {
            if (ids[i].equals(cur)) checked = i;
        }
        new AlertDialog.Builder(this)
                .setTitle("Stream quality")
                .setSingleChoiceItems(labels, checked, new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        dialog.dismiss();
                        if (which >= 0 && which < ids.length) {
                            sendPcControl("{\"quality\":" + JSONObject.quote(ids[which]) + "}");
                        }
                    }
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void sendRemoteShortcut(String key, final String label) {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        pcClient.postInput(host, screenPort, "{\"type\":\"shortcut\",\"key\":" + JSONObject.quote(key) + "}",
                new PcClient.ActionCallback() {
                    @Override
                    public void onDone(boolean ok, int code, String message) {
                        if (ok) {
                            showFeedback(label, palette.ok);
                        } else if (code == 403) {
                            showFeedback("View-only mode on PC (enable Remote control).", palette.warn);
                        } else if (code == 404) {
                            showFeedback("Update Tether on PC to use remote control.", palette.warn);
                        } else {
                            showFeedback("PC did not accept the shortcut.", palette.bad);
                        }
                    }
                });
    }

    private void openPowerDialog() {
        if (host.isEmpty() || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        new AlertDialog.Builder(this)
                .setTitle("PC Power")
                .setItems(new CharSequence[]{"Lock Windows PC", "Put PC to Sleep", "Turn off PC monitor"},
                        new DialogInterface.OnClickListener() {
                            @Override
                            public void onClick(DialogInterface dialog, int which) {
                                if (which == 0) confirmLockPc();
                                else if (which == 1) confirmSleepPc();
                                else if (which == 2) sendRemoteShortcut("monitor_off", "Monitor sleep");
                            }
                        })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void confirmSleepPc() {
        new AlertDialog.Builder(this)
                .setTitle("Sleep PC")
                .setMessage("Suspend your Windows PC to sleep mode?")
                .setPositiveButton("Sleep now", new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        sendRemoteShortcut("sleep_pc", "Putting PC to sleep");
                    }
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void openWindowManagerDialog() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        showFeedback("Loading open PC windows...", palette.muted);
        pcClient.fetchWindows(host, screenPort, new PcClient.WindowsCallback() {
            @Override
            public void onWindows(final List<PcClient.PcWindow> windows) {
                if (windows == null || windows.isEmpty()) {
                    showFeedback("No open PC windows detected.", palette.warn);
                    return;
                }
                CharSequence[] labels = new CharSequence[windows.size()];
                for (int i = 0; i < windows.size(); i++) {
                    labels[i] = windows.get(i).title;
                }
                new AlertDialog.Builder(MainActivity.this)
                        .setTitle("Open PC Windows (" + windows.size() + ")")
                        .setItems(labels, new DialogInterface.OnClickListener() {
                            @Override
                            public void onClick(DialogInterface dialog, int which) {
                                if (which >= 0 && which < windows.size()) {
                                    openWindowActionDialog(windows.get(which));
                                }
                            }
                        })
                        .setNegativeButton("Close", null)
                        .show();
            }
        });
    }

    private void openWindowActionDialog(final PcClient.PcWindow win) {
        final String[] actions = new String[]{"focus", "snap_left", "snap_right", "maximize", "minimize", "capture", "close"};
        final CharSequence[] labels = new CharSequence[]{
                "Bring to Front (Focus)",
                "Snap Left Half",
                "Snap Right Half",
                "Maximize",
                "Minimize",
                "Stream Only This App",
                "Close Window"
        };
        new AlertDialog.Builder(this)
                .setTitle(win.title)
                .setItems(labels, new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, final int which) {
                        if (which < 0 || which >= actions.length) return;
                        pcClient.postWindowAction(host, screenPort, win.id, actions[which], new PcClient.ActionCallback() {
                            @Override
                            public void onDone(boolean ok, int code, String message) {
                                if (ok) {
                                    if (sounds != null) sounds.play(TetherSounds.SUCCESS);
                                    showFeedback(labels[which] + ": " + win.title, palette.ok);
                                    if ("capture".equals(actions[which])) pollStatusOnce();
                                } else {
                                    if (sounds != null) sounds.play(TetherSounds.WARN);
                                    showFeedback(message == null || message.isEmpty() ? "Window action failed." : message, palette.warn);
                                }
                            }
                        });
                    }
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void openSendUrlDialog() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        final EditText input = new EditText(this);
        input.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI);
        input.setHint("https://example.com");
        input.setSingleLine(true);
        input.setPadding(dp(16), dp(12), dp(16), dp(12));
        String clip = readAndroidClipboard();
        if (clip.startsWith("http://") || clip.startsWith("https://")) {
            input.setText(clip);
            input.setSelection(clip.length());
        }
        new AlertDialog.Builder(this)
                .setTitle("Open link on PC")
                .setMessage("Launch a web page directly in your PC browser.")
                .setView(input)
                .setPositiveButton("Open on PC", new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        String raw = input.getText().toString().trim();
                        if (raw.isEmpty()) return;
                        if (!raw.startsWith("http://") && !raw.startsWith("https://")) raw = "https://" + raw;
                        pcClient.openUrlOnPc(host, screenPort, raw, new PcClient.ActionCallback() {
                            @Override
                            public void onDone(boolean ok, int code, String message) {
                                if (ok) {
                                    if (sounds != null) sounds.play(TetherSounds.SUCCESS);
                                    showFeedback("Opened link in PC browser.", palette.ok);
                                } else {
                                    if (sounds != null) sounds.play(TetherSounds.WARN);
                                    showFeedback(message == null || message.isEmpty() ? "Could not open link." : message, palette.warn);
                                }
                            }
                        });
                    }
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void openMacrosPicker() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        final String[] keys = new String[]{
                "alt_tab", "task_mgr", "desk_left", "desk_right", "snip_tool",
                "browser_back", "browser_refresh", "browser_fwd", "new_tab", "close_tab",
                "f11", "zoom_in", "zoom_out", "emoji_picker", "start_menu"
        };
        final CharSequence[] labels = new CharSequence[]{
                "Switch App (Alt+Tab)",
                "Task Manager (Ctrl+Shift+Esc)",
                "Previous Desktop (Win+Ctrl+Left)",
                "Next Desktop (Win+Ctrl+Right)",
                "Snipping Tool (Win+Shift+S)",
                "Browser Back",
                "Browser Reload (F5)",
                "Browser Forward",
                "New Tab (Ctrl+T)",
                "Close Tab (Ctrl+W)",
                "Fullscreen Toggle (F11)",
                "Zoom In (Ctrl +)",
                "Zoom Out (Ctrl -)",
                "Emoji Picker (Win+.)",
                "Start Menu"
        };
        new AlertDialog.Builder(this)
                .setTitle("PC Quick Macros")
                .setItems(labels, new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        if (which >= 0 && which < keys.length) {
                            sendRemoteShortcut(keys[which], String.valueOf(labels[which]));
                        }
                    }
                })
                .setNegativeButton("Close", null)
                .show();
    }

    private void confirmLockPc() {
        if (host.isEmpty() || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        new AlertDialog.Builder(this)
                .setTitle("Lock PC")
                .setMessage("Lock your Windows PC immediately?")
                .setPositiveButton("Lock now", new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        sendRemoteShortcut("lock_pc", "PC locked");
                    }
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void pullClipboardFromPc() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        pcClient.getClipboard(host, screenPort, new PcClient.TextCallback() {
            @Override
            public void onText(boolean ok, String text) {
                if (!ok) {
                    showFeedback("Could not read PC clipboard.", palette.warn);
                    return;
                }
                if (text == null || text.isEmpty()) {
                    showFeedback("PC clipboard is empty.", palette.warn);
                    return;
                }
                writeAndroidClipboard(text);
                showFeedback("Copied from PC (" + text.length() + " chars).", palette.ok);
            }
        });
    }

    private void pushClipboardToPc() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        String local = readAndroidClipboard();
        if (local.isEmpty()) {
            showFeedback("Tablet clipboard is empty.", palette.warn);
            return;
        }
        pcClient.postClipboard(host, screenPort, local, new PcClient.ActionCallback() {
            @Override
            public void onDone(boolean ok, int code, String message) {
                if (ok) showFeedback("Clipboard sent to PC.", palette.ok);
                else showFeedback("Could not send clipboard to PC.", palette.bad);
            }
        });
    }

    private void writeAndroidClipboard(String text) {
        TabletFileHelper.writeClipboard(this, text);
    }

    private String readAndroidClipboard() {
        return TabletFileHelper.readClipboard(this);
    }

    private void applyPairingPin(String pin, boolean save) {
        pairingPin = pin == null ? "" : pin.trim();
        if (pcClient != null) pcClient.setPin(pairingPin);
        if (previewClient != null) previewClient.setPin(pairingPin);
        if (pcmAudio != null) pcmAudio.setPin(pairingPin);
        if (save) prefs().edit().putString(KEY_PIN, pairingPin).apply();
    }

    private void showPinPromptDialog() {
        if (pinDialogOpen || !activityResumed || host.isEmpty()) return;
        if (SystemClock.elapsedRealtime() - pinDismissedAt < 10000) return;
        pinDialogOpen = true;

        final EditText input = new EditText(this);
        input.setInputType(InputType.TYPE_CLASS_NUMBER);
        input.setHint("4-6 digit PIN");
        input.setGravity(Gravity.CENTER);
        input.setTextSize(20);
        input.setPadding(dp(16), dp(12), dp(16), dp(12));

        new AlertDialog.Builder(this)
                .setTitle("Pairing PIN required")
                .setMessage("Enter the PIN (4-6 digits) shown on Tether Desktop (Tablet tab).")
                .setView(input)
                .setPositiveButton("Unlock", new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        pinDialogOpen = false;
                        final String entered = input.getText().toString().trim();
                        if (entered.length() < 4 || entered.length() > 6) {
                            showFeedback("Enter 4-6 digits.", palette.warn);
                            return;
                        }
                        pcClient.verifyPin(host, screenPort, entered, new PcClient.ActionCallback() {
                            @Override
                            public void onDone(boolean ok, int code, String message) {
                                if (ok) {
                                    applyPairingPin(entered, true);
                                    showFeedback("Unlocked PC.", palette.ok);
                                    pollStatusOnce();
                                } else {
                                    showFeedback(message == null || message.isEmpty() ? "Wrong PIN." : message, palette.bad);
                                }
                            }
                        });
                    }
                })
                .setNegativeButton("Cancel", new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        pinDialogOpen = false;
                        pinDismissedAt = SystemClock.elapsedRealtime();
                    }
                })
                .setOnCancelListener(new DialogInterface.OnCancelListener() {
                    @Override
                    public void onCancel(DialogInterface dialog) {
                        pinDialogOpen = false;
                        pinDismissedAt = SystemClock.elapsedRealtime();
                    }
                })
                .show();
    }

    private void capturePcScreenshot() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        showFeedback("Capturing PC screenshot...", palette.accentText);
        pcClient.takeScreenshot(host, screenPort, new PcClient.ActionCallback() {
            @Override
            public void onDone(boolean ok, int code, String name) {
                if (ok && name != null && !name.isEmpty()) {
                    downloadPcFile(new PcClient.SharedFile(name, 0));
                    pollStatusOnce();
                } else {
                    showFeedback(name == null || name.isEmpty() ? "Screenshot unavailable." : name, palette.bad);
                }
            }
        });
    }

    private void pickFileToSendToPc() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first to send files.", palette.warn);
            return;
        }
        try {
            Intent intent = new Intent(Intent.ACTION_OPEN_DOCUMENT);
            intent.addCategory(Intent.CATEGORY_OPENABLE);
            intent.setType("*/*");
            startActivityForResult(intent, FILE_PICK_REQUEST);
        } catch (Exception ex) {
            showFeedback("File picker unavailable on this tablet.", palette.bad);
        }
    }

    private void openPcFilesPicker() {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        showFeedback("Loading PC shared files...", palette.muted);
        pcClient.fetchFiles(host, screenPort, new PcClient.FilesCallback() {
            @Override
            public void onFiles(final List<PcClient.SharedFile> files) {
                if (files == null || files.isEmpty()) {
                    showFeedback("No shared files on PC yet (use Share files on PC).", palette.warn);
                    return;
                }
                CharSequence[] items = new CharSequence[files.size()];
                for (int i = 0; i < files.size(); i++) {
                    PcClient.SharedFile f = files.get(i);
                    items[i] = f.name + "  (" + formatFileSize(f.size) + ")";
                }
                new AlertDialog.Builder(MainActivity.this)
                        .setTitle("PC shared files")
                        .setItems(items, new DialogInterface.OnClickListener() {
                            @Override
                            public void onClick(DialogInterface dialog, int which) {
                                if (which >= 0 && which < files.size()) {
                                    openPcFileActionDialog(files.get(which));
                                }
                            }
                        })
                        .setNegativeButton("Close", null)
                        .show();
            }
        });
    }

    private void openPcFileActionDialog(final PcClient.SharedFile file) {
        new AlertDialog.Builder(this)
                .setTitle(file.name)
                .setItems(new CharSequence[]{"Download to tablet", "Remove from PC"}, new DialogInterface.OnClickListener() {
                    @Override
                    public void onClick(DialogInterface dialog, int which) {
                        if (which == 0) {
                            downloadPcFile(file);
                        } else if (which == 1) {
                            pcClient.deleteFile(host, screenPort, file.name, new PcClient.ActionCallback() {
                                @Override
                                public void onDone(boolean ok, int code, String msg) {
                                    if (ok) {
                                        showFeedback("Removed from PC: " + file.name, palette.ok);
                                        pollStatusOnce();
                                    } else {
                                        showFeedback("Could not remove file.", palette.bad);
                                    }
                                }
                            });
                        }
                    }
                })
                .setNegativeButton("Cancel", null)
                .show();
    }

    private void downloadPcFile(final PcClient.SharedFile file) {
        try {
            final TabletFileHelper.DownloadTarget target = TabletFileHelper.openDownloadTarget(this, file.name);
            showFeedback("Downloading " + file.name + "...", palette.accentText);
            pcClient.downloadFile(host, screenPort, file.name, target.stream, new PcClient.ActionCallback() {
                @Override
                public void onDone(boolean ok, int code, String message) {
                    if (ok) showFeedback("Saved to " + target.folderLabel + ": " + file.name, palette.ok);
                    else showFeedback(message, palette.bad);
                }
            });
        } catch (Exception ex) {
            showFeedback("Download error: " + ex.getMessage(), palette.bad);
        }
    }

    private String queryDisplayName(Uri uri) {
        return TabletFileHelper.queryDisplayName(this, uri);
    }

    private static String formatFileSize(long bytes) {
        return HostAddressValidator.formatFileSize(bytes);
    }

    private void sendPcControl(String jsonBody) {
        if (host.isEmpty() || pcClient == null) {
            showFeedback("Connect to a PC first.", palette.warn);
            return;
        }
        pcClient.postControl(host, screenPort, jsonBody, new PcClient.Callback() {
            @Override
            public void onStatus(PcClient.Status status) {
                if (status.reachable) {
                    applyPcStatus(status);
                } else if (status.httpCode == 404 || status.httpCode == 405) {
                    showFeedback("Update Tether on your PC to v1.0 to toggle controls remotely.", palette.warn);
                    pollStatusOnce();
                } else {
                    showFeedback("The PC did not answer the control command.", palette.bad);
                    pollStatusOnce();
                }
            }
        });
    }

    private void applyPcStatus(PcClient.Status s) {
        if (s == null) s = PcClient.Status.offline();
        lastStatus = s;
        TetherPalette p = palette;

        if (!s.hostName.isEmpty()) hostName = s.hostName;

        int dotColor;
        if (!s.reachable) {
            if (s.httpCode == 401) {
                offlineStreak = 0;
                dotColor = p.warn;
                stateDotText.setText("LOCKED");
                emptyStateTitle.setText("Pairing PIN required");
                emptyStateDetail.setText("Enter the PIN (4-6 digits) shown on your PC to unlock.");
                factWatchValue.setText("0");
                factDataValue.setText("0 KB/s");
                factScreenValue.setText("PIN");
                factSoundValue.setText("PIN");
                openStreamLabel.setText("Enter pairing PIN");
                showPinPromptDialog();
            } else {
                if (activityResumed) {
                    offlineStreak++;
                    long nowMs = SystemClock.elapsedRealtime();
                    if (offlineStreak >= 3 && !discovering && nowMs - lastAutoDiscoverMs > 15000) {
                        lastAutoDiscoverMs = nowMs;
                        findOnNetwork(false);
                    }
                }
                dotColor = host.isEmpty() ? p.warn : p.bad;
                stateDotText.setText(host.isEmpty() ? "SEARCHING" : "OFFLINE");
                emptyStateTitle.setText(host.isEmpty() ? "Looking for PC" : "PC not reachable");
                emptyStateDetail.setText(host.isEmpty()
                        ? "Open Tether on your PC on the same Wi-Fi, or scan the QR code."
                        : "No answer at " + formatSavedAddress() + ". Tap Find on network.");
                factWatchValue.setText("0");
                factDataValue.setText("0 KB/s");
                factScreenValue.setText("\u2014");
                factSoundValue.setText("\u2014");
                openStreamLabel.setText(host.isEmpty() ? "Find PC on network" : "Try opening stream");
            }
        } else {
            offlineStreak = 0;
            String pcTitle = hostName.isEmpty() ? host : (hostName + " \u00b7 " + host);

            if (!s.screen && !s.sound) {
                dotColor = p.warn;
                stateDotText.setText("PAUSED");
                emptyStateTitle.setText("Paused on PC");
                emptyStateDetail.setText("Turn on Screen or Sound to start streaming from " + pcTitle + ".");
                openStreamLabel.setText("Open player");
            } else if (!s.screen) {
                dotColor = p.warn;
                stateDotText.setText("SOUND");
                soundOnlyNote.setText("Screen is off on " + (hostName.isEmpty() ? "your PC" : hostName)
                        + ". Turn Screen on to bring back video.");
                openStreamLabel.setText("Listen live");
            } else {
                dotColor = p.ok;
                stateDotText.setText(s.clients > 0 ? "LIVE" : "READY");
                heroStateLabel.setText(s.clients > 0 ? "Live" : "Ready");
                heroStateDetail.setText(pcTitle + " \u00b7 Tap for full screen and sound");
                emptyStateTitle.setText("Loading PC desktop...");
                emptyStateDetail.setText("Connecting to " + pcTitle + " on Wi-Fi.");
                openStreamLabel.setText("Open live stream");
            }

            factWatchValue.setText(String.valueOf(s.clients));
            factDataValue.setText(formatRate(s.kbPerSecond));
            String res = (s.screenHeight > 0 ? s.screenHeight : 720) + "p";
            factScreenValue.setText(s.screen
                    ? (s.fps >= 1 ? res + " \u00b7 " + Math.round(s.fps) + " fps" : res)
                    : "Off");
            factSoundValue.setText(s.sound ? "48 kHz" : "Off");
        }

        GradientDrawable dot = new GradientDrawable();
        dot.setShape(GradientDrawable.OVAL);
        dot.setColor(dotColor);
        stateDot.setBackground(dot);

        urlText.setText(host.isEmpty() ? "Not connected yet" : screenUrl(host, screenPort));

        syncingControls = true;
        try {
            pcScreenSwitch.setEnabled(s.reachable);
            pcSoundSwitch.setEnabled(s.reachable);
            pcScreenSwitch.setChecked(s.reachable && s.screen, false);
            pcSoundSwitch.setChecked(s.reachable && s.sound, false);
        } finally {
            syncingControls = false;
        }
        updateSourcePillLabel(s);

        updateMicRouteButtons(s.micRoute);
        if (!s.reachable) {
            micRouteNote.setText("Connect to your PC to pick where the tablet microphone plays.");
        } else if ("cable".equals(s.micRoute)) {
            micRouteNote.setText(s.micDevice.isEmpty()
                    ? (s.micHasCable ? "Routed to virtual PC microphone." : "No virtual cable found on PC.")
                    : "Playing into " + s.micDevice + ".");
        } else if ("speakers".equals(s.micRoute)) {
            micRouteNote.setText(s.sound
                    ? "Playing on PC speakers. Turn off PC Sound or use headphones to avoid echo."
                    : "Playing on PC speakers.");
        } else {
            micRouteNote.setText(s.micHasCable
                    ? "Virtual cable ready on PC. Pick PC mic to use this tablet as a Windows mic."
                    : "Microphone route is off.");
        }

        if (s.reachable) {
            if (!hasSyncedSound || lastSyncedSound != s.sound) {
                hasSyncedSound = true;
                lastSyncedSound = s.sound;
                syncNativeAudioAndService(s.sound);
            }
        } else if (s.httpCode == 401) {
            if (!hasSyncedSound || lastSyncedSound) {
                hasSyncedSound = true;
                lastSyncedSound = false;
                syncNativeAudioAndService(false);
            }
        }
        syncHeroPreviewStream();
        updateHeroSurfaceMode();
    }

    private boolean isBatteryOptimizationIgnored() {
        if (Build.VERSION.SDK_INT < 23) return true;
        try {
            PowerManager pm = (PowerManager) getSystemService(Context.POWER_SERVICE);
            return pm != null && pm.isIgnoringBatteryOptimizations(getPackageName());
        } catch (Exception ignored) {
            return false;
        }
    }

    private void updateBatteryOptUi() {
        if (batteryBtn == null) return;
        TetherPalette p = palette;
        boolean ok = isBatteryOptimizationIgnored();
        batteryBtn.setText(ok ? "Allowed" : "Allow");
        batteryBtn.setTextColor(ok ? p.ok : p.warn);
        batteryBtn.setBackground(TetherUi.glassButtonBg(this, p, 10));
        if (batteryNote != null) {
            batteryNote.setText(ok
                    ? "Unrestricted: keeps playing when screen is locked"
                    : "Tap Allow so Android/EMUI does not kill audio on lock");
        }
    }

    @SuppressWarnings("deprecation")
    private void requestBatteryExemption() {
        if (Build.VERSION.SDK_INT < 23) {
            showFeedback("Background playback is already unrestricted.", palette.ok);
            return;
        }
        if (isBatteryOptimizationIgnored()) {
            try {
                startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS));
            } catch (Exception ignored) {
                showFeedback("Already unrestricted in Battery settings.", palette.ok);
            }
            return;
        }
        try {
            Intent intent = new Intent(Settings.ACTION_REQUEST_IGNORE_BATTERY_OPTIMIZATIONS);
            intent.setData(Uri.parse("package:" + getPackageName()));
            startActivity(intent);
        } catch (Exception fallback) {
            try {
                startActivity(new Intent(Settings.ACTION_IGNORE_BATTERY_OPTIMIZATION_SETTINGS));
            } catch (Exception ignored) {
                showFeedback("Open Settings > Battery > App launch and set Tether to Manual.", palette.warn);
            }
        }
    }

    private void updateMicRouteButtons(String active) {
        TetherPalette p = palette;
        TextView[] buttons = new TextView[]{routeOffBtn, routeCableBtn, routeSpeakersBtn};
        String[] keys = new String[]{"off", "cable", "speakers"};
        for (int i = 0; i < buttons.length; i++) {
            boolean selected = keys[i].equals(active);
            buttons[i].setBackground(selected ? TetherUi.solidRound(this, p.activePill, 8) : null);
            buttons[i].setTextColor(selected ? p.text : p.muted);
            buttons[i].setTypeface(selected ? Typeface.DEFAULT_BOLD : Typeface.DEFAULT);
        }
    }

    private void updateReverseUi() {
        boolean scr = reverse != null && reverse.isScreenOn();
        boolean mic = reverse != null && reverse.isMicOn();
        syncingControls = true;
        try {
            revScreenSwitch.setChecked(scr, false);
            revMicSwitch.setChecked(mic, false);
        } finally {
            syncingControls = false;
        }
        revScreenNote.setText(scr ? "Live \u00b7 sending to PC" : "Mirror this screen to PC");
        revMicNote.setText(mic ? "Live \u00b7 streaming microphone" : "Send microphone to PC");
    }

    private void updateMicMeterViews() {
        float localLevel = reverse != null ? reverse.getMicLevel() : 0f;
        float level = Math.max(localLevel, (float) lastStatus.micLevel);
        level = Math.max(0f, Math.min(1f, level));

        setMeterWidth(railMicTrack, railMicFill, level);
        setMeterWidth(micCardTrack, micCardFill, level);
    }

    private static void setMeterWidth(FrameLayout track, View fill, float level) {
        int full = track.getWidth();
        if (full <= 0) return;
        int w = Math.round(full * level);
        ViewGroup.LayoutParams lp = fill.getLayoutParams();
        if (lp.width != w) {
            lp.width = w;
            fill.setLayoutParams(lp);
        }
    }

    private void showFeedback(String message, int color) {
        if (feedbackBar == null || feedbackText == null) return;
        feedbackText.setText(message);
        feedbackText.setTextColor(color);
        feedbackBar.setVisibility(View.VISIBLE);
        mainHandler.removeCallbacks(hideFeedbackRunnable);
        mainHandler.postDelayed(hideFeedbackRunnable, 4400);
    }

    // ----- Discovery & Connection --------------------------------------------

    private void maybeRediscoverPc() {
        if (!activityResumed || discovering || !host.isEmpty()) return;
        long nowMs = SystemClock.elapsedRealtime();
        if (nowMs - lastAutoDiscoverMs < 10000) return;
        lastAutoDiscoverMs = nowMs;
        findOnNetwork(false);
    }

    private void findOnNetwork(final boolean asked) {
        if (discovering) return;
        discovering = true;
        lastAutoDiscoverMs = SystemClock.elapsedRealtime();
        discoverStatus.setText(R.string.searching);

        Discovery.find(4500, new Discovery.Callback() {
            @Override
            public void done(Discovery.Found found) {
                discovering = false;
                if (found == null) {
                    discoverStatus.setText(R.string.not_found);
                    if (asked) showFeedback(getString(R.string.not_found), palette.warn);
                    if (!host.isEmpty()) pollStatusOnce();
                    return;
                }

                hostName = found.name == null ? "" : found.name.trim();
                discoverStatus.setText(hostName.isEmpty()
                        ? getString(R.string.found)
                        : "Found " + hostName + " (" + found.host + ")");
                parseAndStoreEndpoint(found.host + ":" + found.port, true);
                addressField.setText(formatSavedAddress());
                pollStatusOnce();

                if (asked || autoOpenStream) {
                    openStream(screenUrl(found.host, found.port));
                } else {
                    showFeedback("Connected to " + (hostName.isEmpty() ? found.host : hostName) + ".", palette.ok);
                }
            }
        });
    }

    private void connectFromField() {
        String text = addressField.getText().toString().trim();
        if (text.isEmpty()) {
            showFeedback(getString(R.string.address_invalid), palette.warn);
            return;
        }
        InputMethodManager keyboard = (InputMethodManager) getSystemService(Context.INPUT_METHOD_SERVICE);
        if (keyboard != null) keyboard.hideSoftInputFromWindow(addressField.getWindowToken(), 0);
        if (parseAndStoreEndpoint(text, true)) {
            openStream(screenUrl(host, screenPort));
        }
    }

    private boolean parseAndStoreEndpoint(String link, boolean save) {
        String clean = link == null ? "" : link.trim();
        if (clean.isEmpty()) return false;

        String address = stripScheme(clean);
        address = address.replaceAll("/.*$", "");
        address = address.replaceAll("^//", "");

        int port = SCREEN_PORT;
        int colon = address.lastIndexOf(':');
        if (colon > 0 && colon > address.lastIndexOf(']')) {
            try {
                port = Integer.parseInt(address.substring(colon + 1));
                address = address.substring(0, colon);
            } catch (NumberFormatException ignored) {
            }
        }
        if (port <= 0 || port > 65535) port = SCREEN_PORT;
        if (address.startsWith("[") && address.endsWith("]")) {
            address = address.substring(1, address.length() - 1);
        }
        if (address.isEmpty()) return false;
        if (!isPrivateHost(address)) {
            showFeedback(getString(R.string.lan_only), palette.bad);
            return false;
        }

        host = address;
        screenPort = port;
        if (reverse != null) reverse.setEndpoint(host, port);
        if (pcmAudio != null && pcmAudio.isRunning()) pcmAudio.start(host, port);
        if (save) {
            String stored = formatSavedAddress();
            prefs().edit().putString(KEY_ADDRESS, stored).apply();
            if (addressField != null) addressField.setText(stored);
        }
        return true;
    }

    private void launchVibeMode(String vibeMode, String controlJson) {
        if (host.isEmpty() || pcClient == null || !lastStatus.reachable) {
            showFeedback("Connect to your PC first.", palette.warn);
            return;
        }
        sendPcControl(controlJson);
        if (sounds != null) sounds.play(TetherSounds.SUCCESS);
        openStreamWithMode(screenUrl(host, screenPort), vibeMode);
    }

    private void openStream(String link) {
        openStreamWithMode(link, null);
    }

    private void openStreamWithMode(String link, String vibeMode) {
        if (!parseAndStoreEndpoint(link, true)) return;

        stopHeroPreview();
        webPageLoaded = false;
        String resolved = palette.dark ? THEME_DARK : THEME_LIGHT;
        String modeParam = (vibeMode != null && !vibeMode.isEmpty()) ? ("&mode=" + vibeMode) : "";
        String url = screenUrl(host, screenPort) + "?theme=" + resolved + "&nativeAudio=1" + modeParam + "&_t=" + System.currentTimeMillis();
        web.setBackgroundColor(palette.windowStart);
        dashboard.setVisibility(View.GONE);
        web.setVisibility(View.VISIBLE);
        try {
            web.onResume();
            web.resumeTimers();
        } catch (Exception ignored) {
        }
        web.loadUrl(url);
        goFullscreen();
        if (lastStatus.reachable && lastStatus.sound) {
            syncNativeAudioAndService(true);
        }
        startNativeAudioMeter();
    }

    private void showDashboard() {
        webPageLoaded = false;
        stopNativeAudioMeter();
        if (web != null) {
            web.stopLoading();
            web.loadUrl("about:blank");
            web.setVisibility(View.GONE);
        }
        dashboard.setVisibility(View.VISIBLE);
        leaveFullscreen();
        applyKeepAwakeFlag();
        applySystemBarTheme();
        pollStatusOnce();
        syncHeroPreviewStream();
    }

    private void fail(String description) {
        showFeedback(getString(R.string.not_reachable), palette.bad);
        showDashboard();
    }

    private void copyCurrentLink() {
        if (host.isEmpty()) {
            showFeedback("No PC address to copy yet.", palette.warn);
            return;
        }
        ClipboardManager cb = (ClipboardManager) getSystemService(Context.CLIPBOARD_SERVICE);
        if (cb != null) {
            cb.setPrimaryClip(ClipData.newPlainText("Tether", screenUrl(host, screenPort)));
            showFeedback("Link copied.", palette.ok);
        }
    }

    private void applyKeepAwakeFlag() {
        if (keepAwake || (web != null && web.getVisibility() == View.VISIBLE)) {
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        } else {
            getWindow().clearFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        }
    }

    private void goFullscreen() {
        getWindow().addFlags(WindowManager.LayoutParams.FLAG_KEEP_SCREEN_ON);
        if (Build.VERSION.SDK_INT >= 19) {
            getWindow().getDecorView().setSystemUiVisibility(
                    View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                            | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                            | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                            | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION
                            | View.SYSTEM_UI_FLAG_FULLSCREEN
                            | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY);
        } else {
            getWindow().addFlags(WindowManager.LayoutParams.FLAG_FULLSCREEN);
        }
    }

    private void leaveFullscreen() {
        if (Build.VERSION.SDK_INT >= 19) {
            getWindow().getDecorView().setSystemUiVisibility(View.SYSTEM_UI_FLAG_VISIBLE);
        } else {
            getWindow().clearFlags(WindowManager.LayoutParams.FLAG_FULLSCREEN);
        }
    }

    // ----- Reverse Sharing & WebView Bridge ----------------------------------

    private final class Bridge {
        @JavascriptInterface
        public void startScreen() {
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    askScreen();
                }
            });
        }

        @JavascriptInterface
        public void stopScreen() {
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    if (reverse != null) reverse.stopScreen();
                }
            });
        }

        @JavascriptInterface
        public void startMic() {
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    askMic();
                }
            });
        }

        @JavascriptInterface
        public void stopMic() {
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    if (reverse != null) reverse.stopMic();
                }
            });
        }

        @JavascriptInterface
        public void showDashboard() {
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    MainActivity.this.showDashboard();
                }
            });
        }

        @JavascriptInterface
        public void setAudioVolume(final float level) {
            if (pcmAudio != null) pcmAudio.setVolume(level);
        }

        @JavascriptInterface
        public float getAudioVolume() {
            return pcmAudio != null ? pcmAudio.getVolume() : 1.0f;
        }

        @JavascriptInterface
        public void onPcSoundState(final boolean soundOn) {
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    syncNativeAudioAndService(soundOn);
                }
            });
        }

        @JavascriptInterface
        public void setClipboardText(final String text) {
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    writeAndroidClipboard(text);
                }
            });
        }

        @JavascriptInterface
        public String getClipboardText() {
            final String[] holder = new String[]{""};
            final CountDownLatch latch = new CountDownLatch(1);
            runOnUiThread(new Runnable() {
                @Override
                public void run() {
                    try {
                        holder[0] = readAndroidClipboard();
                    } catch (Exception ignored) {
                    } finally {
                        latch.countDown();
                    }
                }
            });
            try {
                latch.await(400, TimeUnit.MILLISECONDS);
            } catch (InterruptedException ignored) {
            }
            return holder[0];
        }

        @JavascriptInterface
        public String getPairingPin() {
            return pairingPin == null ? "" : pairingPin;
        }
    }

    private void askScreen() {
        if (reverse == null || reverse.isScreenOn()) return;
        MediaProjectionManager manager =
                (MediaProjectionManager) getSystemService(Context.MEDIA_PROJECTION_SERVICE);
        if (manager == null) {
            showFeedback(getString(R.string.screen_unavailable), palette.bad);
            return;
        }
        ScreenService.start(this);
        try {
            startActivityForResult(manager.createScreenCaptureIntent(), SCREEN_REQUEST);
        } catch (Exception failed) {
            ScreenService.stop(this);
            showFeedback(getString(R.string.screen_unavailable), palette.bad);
        }
    }

    private void askMic() {
        if (reverse == null || reverse.isMicOn()) return;
        if (Build.VERSION.SDK_INT >= 23 &&
                checkSelfPermission(Manifest.permission.RECORD_AUDIO) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.RECORD_AUDIO}, MIC_REQUEST);
            return;
        }
        ScreenService.start(this);
        reverse.startMic();
        syncForegroundService();
    }

    @Override
    protected void onActivityResult(int requestCode, int resultCode, Intent data) {
        if (requestCode == SCREEN_REQUEST) {
            if (reverse != null && resultCode == RESULT_OK && data != null) {
                reverse.startScreen(resultCode, data);
            } else {
                updateReverseUi();
            }
            syncForegroundService();
            return;
        }
        if (requestCode == FILE_PICK_REQUEST) {
            if (resultCode == RESULT_OK && data != null && data.getData() != null && pcClient != null && !host.isEmpty()) {
                Uri uri = data.getData();
                String name = queryDisplayName(uri);
                showFeedback("Sending " + name + " to PC...", palette.accentText);
                pcClient.uploadFile(host, screenPort, name, getContentResolver(), uri, new PcClient.ActionCallback() {
                    @Override
                    public void onDone(boolean ok, int code, String message) {
                        if (ok) {
                            showFeedback("Sent to PC Downloads\\Tether: " + message, palette.ok);
                            pollStatusOnce();
                        } else {
                            showFeedback(message, palette.bad);
                        }
                    }
                });
            }
            return;
        }
        super.onActivityResult(requestCode, resultCode, data);
    }

    private void notifyReverse(boolean screen, boolean mic) {
        syncForegroundService();
        if (web == null) return;
        String script = "window.__tetherReverse && window.__tetherReverse("
                + (screen ? "true" : "false") + "," + (mic ? "true" : "false") + ")";
        try {
            web.evaluateJavascript(script, null);
        } catch (Exception ignored) {
        }
    }

    // ----- QR Camera Scanner -------------------------------------------------

    private void startScan() {
        if (Build.VERSION.SDK_INT >= 23 &&
                checkSelfPermission(Manifest.permission.CAMERA) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[]{Manifest.permission.CAMERA}, CAMERA_REQUEST);
            return;
        }
        openScanner();
    }

    @Override
    public void onRequestPermissionsResult(int requestCode, String[] permissions, int[] results) {
        if (requestCode == MIC_REQUEST) {
            if (results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) {
                if (reverse != null) reverse.startMic();
            } else {
                showFeedback(getString(R.string.mic_denied), palette.warn);
                updateReverseUi();
            }
            return;
        }
        if (requestCode != CAMERA_REQUEST) {
            super.onRequestPermissionsResult(requestCode, permissions, results);
            return;
        }
        if (results.length > 0 && results[0] == PackageManager.PERMISSION_GRANTED) {
            openScanner();
        } else {
            showFeedback(getString(R.string.camera_denied), palette.warn);
        }
    }

    private void openScanner() {
        if (scanner != null) return;
        stopHeroPreview();
        QrScannerView view = new QrScannerView(this, new QrScannerView.Callback() {
            @Override
            public void onCode(String text) {
                closeScanner();
                openStream(text);
            }

            @Override
            public void onCancel() {
                closeScanner();
            }
        });
        scanner = view;
        goFullscreen();
        root.addView(view, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));
    }

    private void closeScanner() {
        QrScannerView view = scanner;
        scanner = null;
        if (view == null) return;
        view.stop();
        if (view.getParent() instanceof ViewGroup) {
            ((ViewGroup) view.getParent()).removeView(view);
        }
        if (web == null || web.getVisibility() != View.VISIBLE) {
            leaveFullscreen();
            applyKeepAwakeFlag();
            applySystemBarTheme();
            syncHeroPreviewStream();
        }
    }

    // ----- Ambient Rose Glow for Sound-Only Hero -----------------------------

    private static final class SoundGlowView extends View {
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private int glowColor = 0x2AD2688C;

        SoundGlowView(Context context) {
            super(context);
        }

        void setGlowColor(int color) {
            this.glowColor = color;
            rebuild(getWidth(), getHeight());
            invalidate();
        }

        @Override
        protected void onSizeChanged(int w, int h, int oldw, int oldh) {
            super.onSizeChanged(w, h, oldw, oldh);
            rebuild(w, h);
        }

        private void rebuild(int w, int h) {
            if (w <= 0 || h <= 0) return;
            float r = Math.max(w, h) * 0.45f;
            paint.setShader(new RadialGradient(
                    w * 0.5f, h * 0.36f, r,
                    new int[]{glowColor, glowColor & 0x00FFFFFF},
                    new float[]{0f, 1f},
                    Shader.TileMode.CLAMP));
        }

        @Override
        protected void onDraw(Canvas canvas) {
            if (getWidth() > 0 && getHeight() > 0) {
                canvas.drawRect(0, 0, getWidth(), getHeight(), paint);
            }
        }
    }

    // ----- Helpers -----------------------------------------------------------

    private String formatSavedAddress() {
        if (host.isEmpty()) return "";
        if (screenPort == SCREEN_PORT) return host;
        return host.indexOf(':') >= 0 ? "[" + host + "]:" + screenPort : host + ":" + screenPort;
    }

    private static String formatRate(double kbPerSecond) {
        return HostAddressValidator.formatRate(kbPerSecond);
    }

    private static String stripScheme(String link) {
        return HostAddressValidator.stripScheme(link);
    }

    static boolean isLocal(String link) {
        return HostAddressValidator.isLocal(link);
    }

    static boolean isPrivateHost(String host) {
        return HostAddressValidator.isPrivateHost(host);
    }

    static boolean isPrivateIpv6(String host) {
        return HostAddressValidator.isPrivateIpv6(host);
    }

    private static String screenUrl(String host, int port) {
        return HostAddressValidator.screenUrl(host, port);
    }

    private SharedPreferences prefs() {
        return getSharedPreferences(PREFS, MODE_PRIVATE);
    }

    private String versionName() {
        try {
            return getPackageManager().getPackageInfo(getPackageName(), 0).versionName;
        } catch (Exception missing) {
            return "1.0";
        }
    }

    private int dp(float value) {
        return TetherUi.dp(this, value);
    }
}
