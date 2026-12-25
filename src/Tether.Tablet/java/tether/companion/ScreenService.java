package tether.companion;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.media.session.MediaSession;
import android.media.session.PlaybackState;
import android.net.ConnectivityManager;
import android.net.wifi.WifiManager;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.os.PowerManager;

/**
 * The foreground service that Android 10 and newer require before a screen
 * capture may start. Without it, {@code getMediaProjection} is refused, so
 * the Screen switch on the page would answer nothing.
 *
 * <p>The service only holds the notification that says the tablet screen is
 * being shared. The capture itself stays in {@link ReverseShare}; the service
 * is started as the person taps Screen and stopped when the stream ends.</p>
 */
public final class ScreenService extends Service {
    private static final String CHANNEL = "tether_screen";
    private static final int NOTIFICATION = 8099;
    private static final String PREFS = "tether_tablet";
    private static final String KEY_SERVICE_HOST = "svc_audio_host";
    private static final String KEY_SERVICE_PORT = "svc_audio_port";
    private static final String KEY_SERVICE_PIN = "svc_audio_pin";
    private static final String KEY_SERVICE_AUDIO = "svc_audio_on";

    private final Handler handler = new Handler(Looper.getMainLooper());
    private PowerManager.WakeLock cpuLock;
    private WifiManager.WifiLock wifiLock;
    private MediaSession mediaSession;
    private BroadcastReceiver wakeReceiver;
    private boolean wakeReceiverRegistered;

    private final Runnable delayedReconnect = new Runnable() {
        @Override
        public void run() {
            PcmAudioClient.shared().restartIfStalled();
        }
    };

    /** Remembers active audio endpoint so START_STICKY recovery can resume playback if EMUI restarts the process. */
    static void saveAudioState(Context context, boolean active, String host, int port, String pin) {
        try {
            context.getApplicationContext()
                    .getSharedPreferences(PREFS, Context.MODE_PRIVATE)
                    .edit()
                    .putBoolean(KEY_SERVICE_AUDIO, active)
                    .putString(KEY_SERVICE_HOST, host == null ? "" : host)
                    .putInt(KEY_SERVICE_PORT, port > 0 ? port : 8099)
                    .putString(KEY_SERVICE_PIN, pin == null ? "" : pin)
                    .apply();
        } catch (Exception ignored) {
        }
    }

    /** Starts the service; the notification appears at once. */
    static void start(Context context) {
        Intent intent = new Intent(context, ScreenService.class);
        try {
            if (Build.VERSION.SDK_INT >= 26) context.startForegroundService(intent);
            else context.startService(intent);
        } catch (Exception ignored) {
            // A locked down system may refuse; the projection then says so.
        }
    }

    /** Stops the service and its notification. */
    static void stop(Context context) {
        try {
            context.stopService(new Intent(context, ScreenService.class));
        } catch (Exception ignored) {
            // Already gone.
        }
    }

    @Override
    public int onStartCommand(Intent intent, int flags, int startId) {
        startForeground(NOTIFICATION, buildNotification());
        acquireLocks();
        startMediaSession();
        registerWakeReceiver();

        // If Android/EMUI restarted this sticky service after a low-memory trim,
        // automatically bring native 48 kHz PC audio back without user intervention.
        PcmAudioClient audio = PcmAudioClient.shared();
        audio.init(this);
        if (!audio.isRunning()) {
            SharedPreferences p = getSharedPreferences(PREFS, MODE_PRIVATE);
            if (p.getBoolean(KEY_SERVICE_AUDIO, false)) {
                String savedHost = p.getString(KEY_SERVICE_HOST, "");
                int savedPort = p.getInt(KEY_SERVICE_PORT, 8099);
                String savedPin = p.getString(KEY_SERVICE_PIN, "");
                if (!savedHost.isEmpty() && MainActivity.isPrivateHost(savedHost)) {
                    audio.setPin(savedPin);
                    audio.start(savedHost, savedPort);
                }
            }
        }
        return START_STICKY;
    }

    @Override
    public void onDestroy() {
        handler.removeCallbacksAndMessages(null);
        unregisterWakeReceiver();
        stopMediaSession();
        releaseLocks();
        super.onDestroy();
    }

    @Override
    public void onTaskRemoved(Intent rootIntent) {
        saveAudioState(this, false, "", 8099, "");
        PcmAudioClient.shared().stop();
        handler.removeCallbacksAndMessages(null);
        unregisterWakeReceiver();
        stopMediaSession();
        releaseLocks();
        stopSelf();
        super.onTaskRemoved(rootIntent);
    }

    private void startMediaSession() {
        if (Build.VERSION.SDK_INT < 21 || mediaSession != null) return;
        try {
            MediaSession session = new MediaSession(this, "TetherAudio");
            session.setFlags(MediaSession.FLAG_HANDLES_MEDIA_BUTTONS
                    | MediaSession.FLAG_HANDLES_TRANSPORT_CONTROLS);
            PlaybackState state = new PlaybackState.Builder()
                    .setState(PlaybackState.STATE_PLAYING, PlaybackState.PLAYBACK_POSITION_UNKNOWN, 1.0f)
                    .setActions(PlaybackState.ACTION_PLAY | PlaybackState.ACTION_PAUSE | PlaybackState.ACTION_STOP)
                    .build();
            session.setPlaybackState(state);
            session.setActive(true);
            mediaSession = session;
        } catch (Exception ignored) {
            mediaSession = null;
        }
    }

    private void stopMediaSession() {
        if (Build.VERSION.SDK_INT < 21 || mediaSession == null) return;
        try {
            mediaSession.setActive(false);
            mediaSession.release();
        } catch (Exception ignored) {
        }
        mediaSession = null;
    }

    @SuppressWarnings("deprecation")
    private void registerWakeReceiver() {
        if (wakeReceiverRegistered) return;
        wakeReceiver = new BroadcastReceiver() {
            @Override
            public void onReceive(Context context, Intent intent) {
                if (intent == null || intent.getAction() == null) return;
                acquireLocks();
                PcmAudioClient.shared().restartIfStalled();
                handler.removeCallbacks(delayedReconnect);
                handler.postDelayed(delayedReconnect, 1200);
            }
        };
        IntentFilter filter = new IntentFilter();
        filter.addAction(ConnectivityManager.CONNECTIVITY_ACTION);
        filter.addAction(Intent.ACTION_SCREEN_ON);
        filter.addAction(Intent.ACTION_USER_PRESENT);
        try {
            registerReceiver(wakeReceiver, filter);
            wakeReceiverRegistered = true;
        } catch (Exception ignored) {
            wakeReceiverRegistered = false;
        }
    }

    private void unregisterWakeReceiver() {
        if (!wakeReceiverRegistered || wakeReceiver == null) return;
        try {
            unregisterReceiver(wakeReceiver);
        } catch (Exception ignored) {
        }
        wakeReceiverRegistered = false;
        wakeReceiver = null;
    }

    @SuppressWarnings("deprecation")
    private void acquireLocks() {
        try {
            if (cpuLock == null) {
                PowerManager pm = (PowerManager) getSystemService(POWER_SERVICE);
                if (pm != null) {
                    cpuLock = pm.newWakeLock(PowerManager.PARTIAL_WAKE_LOCK, "tether:reverse_stream");
                    cpuLock.setReferenceCounted(false);
                }
            }
            if (cpuLock != null && !cpuLock.isHeld()) cpuLock.acquire();
        } catch (Exception ignored) {
            // Optional wake lock; streaming still proceeds if vendor restricts it.
        }

        try {
            if (wifiLock == null) {
                WifiManager wm = (WifiManager) getApplicationContext().getSystemService(WIFI_SERVICE);
                if (wm != null) {
                    wifiLock = wm.createWifiLock(WifiManager.WIFI_MODE_FULL_HIGH_PERF, "tether:reverse_wifi");
                    wifiLock.setReferenceCounted(false);
                }
            }
            if (wifiLock != null && !wifiLock.isHeld()) wifiLock.acquire();
        } catch (Exception ignored) {
            // Optional Wi-Fi lock.
        }
    }

    private void releaseLocks() {
        try {
            if (cpuLock != null && cpuLock.isHeld()) cpuLock.release();
        } catch (Exception ignored) {
        }
        cpuLock = null;

        try {
            if (wifiLock != null && wifiLock.isHeld()) wifiLock.release();
        } catch (Exception ignored) {
        }
        wifiLock = null;
    }

    private Notification buildNotification() {
        if (Build.VERSION.SDK_INT >= 26) {
            NotificationManager manager =
                    (NotificationManager) getSystemService(NOTIFICATION_SERVICE);
            if (manager != null && manager.getNotificationChannel(CHANNEL) == null) {
                NotificationChannel channel = new NotificationChannel(
                        CHANNEL,
                        getString(R.string.screen_channel),
                        NotificationManager.IMPORTANCE_LOW);
                channel.setDescription(getString(R.string.screen_channel_note));
                manager.createNotificationChannel(channel);
            }
        }

        Intent open = new Intent(this, MainActivity.class);
        int flags = PendingIntent.FLAG_UPDATE_CURRENT;
        if (Build.VERSION.SDK_INT >= 23) flags |= PendingIntent.FLAG_IMMUTABLE;
        PendingIntent tap = PendingIntent.getActivity(this, 0, open, flags);

        Notification.Builder builder = Build.VERSION.SDK_INT >= 26
                ? new Notification.Builder(this, CHANNEL)
                : new Notification.Builder(this);

        builder.setSmallIcon(R.drawable.ic_screen_share)
                .setContentTitle(getString(R.string.screen_live))
                .setContentText(getString(R.string.screen_live_note))
                .setContentIntent(tap)
                .setOngoing(true);
        if (Build.VERSION.SDK_INT >= 21) {
            builder.setCategory(Notification.CATEGORY_TRANSPORT);
            builder.setVisibility(Notification.VISIBILITY_PUBLIC);
        }

        return builder.build();
    }

    @Override
    public IBinder onBind(Intent intent) {
        return null;
    }
}
