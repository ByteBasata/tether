package tether.companion;

import android.content.Context;
import android.media.AudioAttributes;
import android.media.AudioFocusRequest;
import android.media.AudioFormat;
import android.media.AudioManager;
import android.media.AudioTrack;
import android.os.Build;
import android.os.Process;
import android.os.SystemClock;

import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;

/**
 * Native Android 48 kHz 16-bit stereo PCM player reading directly from the PC's
 * {@code /audio/pcm} route into {@link AudioTrack}.
 *
 * <p>Plays immediately on both the Dashboard and the full-screen stage without
 * browser autoplay limits, and keeps playing smoothly when the tablet screen
 * locks as long as {@link ScreenService} holds the foreground wake/Wi-Fi locks.</p>
 */
final class PcmAudioClient {
    private static final PcmAudioClient SHARED = new PcmAudioClient();

    static PcmAudioClient shared() {
        return SHARED;
    }

    private static final int SAMPLE_RATE = 48000;
    private static final int FRAME_BYTES = 4; // 16-bit stereo LE
    private static final int READ_CHUNK_BYTES = 3840; // 20 ms of 48 kHz stereo
    private static final int CONNECT_TIMEOUT_MS = 4000;
    private static final int READ_TIMEOUT_MS = 10000;

    private volatile Context appContext;
    private volatile int generation;
    private volatile boolean running;
    private volatile boolean playing;
    private volatile float volume = 1.0f;
    private volatile float duckMultiplier = 1.0f;
    private volatile float rms;
    private volatile float peak;
    private volatile HttpURLConnection activeConn;
    private volatile AudioTrack activeTrack;
    private volatile String authPin = "";
    private volatile String activeHost = "";
    private volatile int activePort = 8099;
    private volatile long lastDataAtMs;
    private Thread worker;
    private String activeUrl = "";
    private Object audioFocusRequest;
    private boolean focusHeld;

    private final AudioManager.OnAudioFocusChangeListener focusListener =
            new AudioManager.OnAudioFocusChangeListener() {
                @Override
                public void onAudioFocusChange(int focusChange) {
                    if (focusChange == AudioManager.AUDIOFOCUS_LOSS_TRANSIENT_CAN_DUCK) {
                        duckMultiplier = 0.25f;
                    } else if (focusChange == AudioManager.AUDIOFOCUS_GAIN) {
                        duckMultiplier = 1.0f;
                    }
                    AudioTrack track = activeTrack;
                    if (track != null) {
                        applyVolume(track, volume * duckMultiplier);
                    }
                }
            };

    void init(Context context) {
        if (context != null) {
            appContext = context.getApplicationContext();
        }
    }

    void setPin(String pin) {
        authPin = pin == null ? "" : pin.trim();
    }

    String getActiveHost() {
        return activeHost;
    }

    int getActivePort() {
        return activePort;
    }

    /** Re-opens the PCM socket immediately if it is running and has gone quiet or stalled. */
    synchronized void restartIfStalled() {
        if (!running || activeHost.isEmpty()) return;
        long now = SystemClock.elapsedRealtime();
        if (!playing || (lastDataAtMs > 0 && now - lastDataAtMs > 2500)) {
            startInternal(activeHost, activePort, true);
        }
    }

    synchronized void start(final String host, final int port) {
        startInternal(host, port, false);
    }

    /** Forces a fresh TCP connection right away after tablet wake or Wi-Fi bounce. */
    synchronized void restart(final String host, final int port) {
        if (!running) return;
        startInternal(host, port, true);
    }

    private void startInternal(final String host, final int port, boolean force) {
        if (host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            stop();
            return;
        }
        String address = host.indexOf(':') >= 0 && !host.startsWith("[") ? "[" + host + "]" : host;
        final String url = "http://" + address + ":" + port + "/audio/pcm";
        if (!force && running && url.equals(activeUrl)) return;

        stop();
        final int myGen = ++generation;
        activeHost = host;
        activePort = port;
        activeUrl = url;
        running = true;
        requestAudioFocus();
        worker = new Thread(new Runnable() {
            @Override
            public void run() {
                pumpLoop(url, myGen);
            }
        }, "tether-pcm-audio");
        worker.setDaemon(true);
        worker.start();
    }

    synchronized void stop() {
        generation++;
        running = false;
        playing = false;
        rms = 0f;
        peak = 0f;
        activeUrl = "";
        lastDataAtMs = 0;
        abandonAudioFocus();

        final HttpURLConnection conn = activeConn;
        activeConn = null;
        if (conn != null) {
            Thread closer = new Thread(new Runnable() {
                @Override
                public void run() {
                    try {
                        conn.disconnect();
                    } catch (Exception ignored) {
                    }
                }
            }, "tether-pcm-close");
            closer.setDaemon(true);
            closer.start();
        }

        if (worker != null) {
            worker.interrupt();
            worker = null;
        }
    }

    boolean isRunning() {
        return running;
    }

    boolean isPlaying() {
        return running && playing;
    }

    float getRms() {
        return playing ? rms : 0f;
    }

    float getPeak() {
        return playing ? peak : 0f;
    }

    float getVolume() {
        return volume;
    }

    void setVolume(float level) {
        float clamped = Math.max(0f, Math.min(1f, level));
        volume = clamped;
        AudioTrack track = activeTrack;
        if (track != null) {
            applyVolume(track, clamped * duckMultiplier);
        }
    }

    private void pumpLoop(String urlString, int myGen) {
        try {
            Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO);
        } catch (Exception ignored) {
        }

        AudioTrack track = null;
        byte[] readBuf = new byte[READ_CHUNK_BYTES];
        byte[] writeBuf = new byte[READ_CHUNK_BYTES + FRAME_BYTES];
        byte[] carry = new byte[FRAME_BYTES];
        int carryLen = 0;
        long backoffMs = 250;
        long lastMeterAt = 0;

        try {
            while (running && generation == myGen) {
                HttpURLConnection conn = null;
                carryLen = 0;
                try {
                    URL url = new URL(urlString);
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setConnectTimeout(CONNECT_TIMEOUT_MS);
                    conn.setReadTimeout(READ_TIMEOUT_MS);
                    conn.setUseCaches(false);
                    conn.setRequestProperty("Connection", "close");
                    String pin = authPin;
                    if (!pin.isEmpty()) conn.setRequestProperty("X-Tether-Pin", pin);
                    if (generation != myGen) break;
                    activeConn = conn;

                    if (conn.getResponseCode() != 200) {
                        throw new IOException("HTTP " + conn.getResponseCode());
                    }

                    if (track == null || track.getState() != AudioTrack.STATE_INITIALIZED) {
                        releaseTrack(track);
                        track = createTrack();
                        if (generation == myGen) activeTrack = track;
                    }
                    applyVolume(track, volume * duckMultiplier);
                    if (track.getPlayState() != AudioTrack.PLAYSTATE_PLAYING) {
                        track.play();
                    }

                    backoffMs = 250;
                    InputStream in = conn.getInputStream();

                    while (running && generation == myGen) {
                        int n = in.read(readBuf, 0, readBuf.length);
                        if (n < 0) break;
                        if (n == 0) continue;
                        if (generation != myGen) break;

                        // Keep strict 4-byte stereo frame alignment across arbitrary TCP reads.
                        int total = carryLen + n;
                        int usable = total - (total % FRAME_BYTES);
                        if (usable <= 0) {
                            System.arraycopy(readBuf, 0, carry, carryLen, n);
                            carryLen = total;
                            continue;
                        }

                        if (carryLen > 0) {
                            System.arraycopy(carry, 0, writeBuf, 0, carryLen);
                        }
                        int fromRead = usable - carryLen;
                        System.arraycopy(readBuf, 0, writeBuf, carryLen, fromRead);

                        int leftover = n - fromRead;
                        if (leftover > 0) {
                            System.arraycopy(readBuf, fromRead, carry, 0, leftover);
                        }
                        carryLen = leftover;

                        playing = true;
                        long now = SystemClock.elapsedRealtime();
                        lastDataAtMs = now;
                        if (now - lastMeterAt >= 32) {
                            measureLevel(writeBuf, usable);
                            lastMeterAt = now;
                        }

                        int written = writeAudio(track, writeBuf, usable);
                        if (written < 0) {
                            // Audio output device changed (e.g. headphones plugged/unplugged):
                            // recreate AudioTrack immediately and continue streaming.
                            releaseTrack(track);
                            track = createTrack();
                            activeTrack = track;
                            applyVolume(track, volume * duckMultiplier);
                            track.play();
                            writeAudio(track, writeBuf, usable);
                        }
                    }
                } catch (Exception ignored) {
                    if (!running || generation != myGen) break;
                } finally {
                    if (generation == myGen) {
                        playing = false;
                        rms = 0f;
                        peak = 0f;
                    }
                    if (activeConn == conn) activeConn = null;
                    if (conn != null) {
                        try {
                            conn.disconnect();
                        } catch (Exception ignored) {
                        }
                    }
                }

                if (!running || generation != myGen) break;
                try {
                    Thread.sleep(backoffMs);
                } catch (InterruptedException stop) {
                    break;
                }
                backoffMs = Math.min(2000, backoffMs * 2);
            }
        } finally {
            if (generation == myGen) {
                playing = false;
                rms = 0f;
                peak = 0f;
            }
            if (activeTrack == track) activeTrack = null;
            releaseTrack(track);
        }
    }

    private void measureLevel(byte[] pcm, int bytes) {
        int frames = bytes / FRAME_BYTES;
        if (frames <= 0) return;
        int stride = Math.max(1, frames / 64);
        double sumSq = 0;
        double maxAbs = 0;
        int samples = 0;
        for (int f = 0; f < frames; f += stride) {
            int off = f * FRAME_BYTES;
            short l = (short) ((pcm[off] & 0xFF) | (pcm[off + 1] << 8));
            short r = (short) ((pcm[off + 2] & 0xFF) | (pcm[off + 3] << 8));
            double v = Math.max(Math.abs(l), Math.abs(r)) / 32768.0;
            sumSq += v * v;
            if (v > maxAbs) maxAbs = v;
            samples++;
        }
        float curRms = (float) Math.min(1.0, Math.sqrt(sumSq / Math.max(1, samples)) * 2.8);
        float curPeak = (float) Math.min(1.0, maxAbs * 1.5);
        rms = curRms > rms ? curRms : (rms * 0.65f + curRms * 0.35f);
        peak = curPeak > peak ? curPeak : (peak * 0.65f + curPeak * 0.35f);
    }

    @SuppressWarnings("deprecation")
    private static AudioTrack createTrack() throws IOException {
        int minBuf = AudioTrack.getMinBufferSize(
                SAMPLE_RATE, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT);
        if (minBuf <= 0) minBuf = 16384;
        // ~100 ms jitter cushion (4800 stereo frames * 4 bytes = 19200 bytes)
        int bufSize = Math.max(minBuf * 2, 19200);
        bufSize -= bufSize % FRAME_BYTES;

        AudioTrack track;
        if (Build.VERSION.SDK_INT >= 21) {
            AudioAttributes attrs = new AudioAttributes.Builder()
                    .setUsage(AudioAttributes.USAGE_MEDIA)
                    .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                    .build();
            AudioFormat format = new AudioFormat.Builder()
                    .setSampleRate(SAMPLE_RATE)
                    .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                    .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO)
                    .build();
            track = new AudioTrack(attrs, format, bufSize, AudioTrack.MODE_STREAM,
                    AudioManager.AUDIO_SESSION_ID_GENERATE);
        } else {
            track = new AudioTrack(AudioManager.STREAM_MUSIC, SAMPLE_RATE,
                    AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT,
                    bufSize, AudioTrack.MODE_STREAM);
        }

        if (track.getState() != AudioTrack.STATE_INITIALIZED) {
            try {
                track.release();
            } catch (Exception ignored) {
            }
            throw new IOException("AudioTrack failed to initialize");
        }
        return track;
    }

    private static int writeAudio(AudioTrack track, byte[] data, int length) {
        if (Build.VERSION.SDK_INT >= 23) {
            return track.write(data, 0, length, AudioTrack.WRITE_BLOCKING);
        }
        return track.write(data, 0, length);
    }

    @SuppressWarnings("deprecation")
    private static void applyVolume(AudioTrack track, float level) {
        try {
            if (Build.VERSION.SDK_INT >= 21) {
                track.setVolume(level);
            } else {
                track.setStereoVolume(level, level);
            }
        } catch (Exception ignored) {
        }
    }

    @SuppressWarnings("deprecation")
    private void requestAudioFocus() {
        Context ctx = appContext;
        if (ctx == null || focusHeld) return;
        try {
            AudioManager am = (AudioManager) ctx.getSystemService(Context.AUDIO_SERVICE);
            if (am == null) return;
            duckMultiplier = 1.0f;
            if (Build.VERSION.SDK_INT >= 26) {
                AudioAttributes attrs = new AudioAttributes.Builder()
                        .setUsage(AudioAttributes.USAGE_MEDIA)
                        .setContentType(AudioAttributes.CONTENT_TYPE_MUSIC)
                        .build();
                AudioFocusRequest req = new AudioFocusRequest.Builder(AudioManager.AUDIOFOCUS_GAIN)
                        .setAudioAttributes(attrs)
                        .setAcceptsDelayedFocusGain(true)
                        .setWillPauseWhenDucked(false)
                        .setOnAudioFocusChangeListener(focusListener)
                        .build();
                audioFocusRequest = req;
                am.requestAudioFocus(req);
            } else {
                am.requestAudioFocus(focusListener, AudioManager.STREAM_MUSIC, AudioManager.AUDIOFOCUS_GAIN);
            }
            focusHeld = true;
        } catch (Exception ignored) {
            // Best-effort focus; playback still proceeds if restricted.
        }
    }

    @SuppressWarnings("deprecation")
    private void abandonAudioFocus() {
        Context ctx = appContext;
        if (ctx == null || !focusHeld) return;
        focusHeld = false;
        duckMultiplier = 1.0f;
        try {
            AudioManager am = (AudioManager) ctx.getSystemService(Context.AUDIO_SERVICE);
            if (am == null) return;
            if (Build.VERSION.SDK_INT >= 26 && audioFocusRequest instanceof AudioFocusRequest) {
                am.abandonAudioFocusRequest((AudioFocusRequest) audioFocusRequest);
                audioFocusRequest = null;
            } else {
                am.abandonAudioFocus(focusListener);
            }
        } catch (Exception ignored) {
        }
    }

    private static void releaseTrack(AudioTrack track) {
        if (track == null) return;
        try {
            track.pause();
            track.flush();
        } catch (Exception ignored) {
        }
        try {
            track.stop();
        } catch (Exception ignored) {
        }
        try {
            track.release();
        } catch (Exception ignored) {
        }
    }
}
