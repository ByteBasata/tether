package tether.companion;

import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioManager;
import android.media.AudioTrack;
import android.os.Build;
import android.view.HapticFeedbackConstants;
import android.view.View;

import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Pure procedural 48 kHz studio UI sound synthesizer and haptic helper for
 * Tether Tablet: zero external audio assets, instant response, safe fallback.
 */
final class TetherSounds {
    static final int CLICK = 0;
    static final int TOGGLE_ON = 1;
    static final int TOGGLE_OFF = 2;
    static final int TAB = 3;
    static final int SUCCESS = 4;
    static final int SHUTTER = 5;
    static final int WARN = 6;
    private static final int CUE_COUNT = 7;
    private static final int SAMPLE_RATE = 48000;

    private final ExecutorService audioExec = Executors.newSingleThreadExecutor();
    private final short[][] cuePcm = new short[CUE_COUNT][];
    private final AudioTrack[] tracks = new AudioTrack[CUE_COUNT];
    private volatile boolean enabled = true;
    private volatile boolean released;

    void setEnabled(boolean value) {
        enabled = value;
    }

    boolean isEnabled() {
        return enabled;
    }

    void haptic(View view, boolean strong) {
        if (!enabled || view == null) return;
        try {
            int flag = strong ? HapticFeedbackConstants.LONG_PRESS : HapticFeedbackConstants.VIRTUAL_KEY;
            view.performHapticFeedback(flag, HapticFeedbackConstants.FLAG_IGNORE_GLOBAL_SETTING);
        } catch (Throwable ignored) {
        }
    }

    void play(final int cue) {
        if (!enabled || released || cue < 0 || cue >= CUE_COUNT) return;
        audioExec.execute(new Runnable() {
            @Override
            public void run() {
                if (!enabled || released) return;
                playCueSync(cue);
            }
        });
    }

    void release() {
        released = true;
        audioExec.execute(new Runnable() {
            @Override
            public void run() {
                for (int i = 0; i < CUE_COUNT; i++) {
                    AudioTrack t = tracks[i];
                    tracks[i] = null;
                    if (t != null) {
                        try { t.stop(); } catch (Throwable ignored) {}
                        try { t.release(); } catch (Throwable ignored) {}
                    }
                }
            }
        });
        audioExec.shutdown();
    }

    private void playCueSync(int cue) {
        try {
            AudioTrack track = tracks[cue];
            if (track == null) {
                short[] pcm = cuePcm[cue];
                if (pcm == null) {
                    pcm = synthesize(cue);
                    cuePcm[cue] = pcm;
                }
                int bytes = pcm.length * 2;
                if (Build.VERSION.SDK_INT >= 21) {
                    AudioAttributes attrs = new AudioAttributes.Builder()
                            .setUsage(AudioAttributes.USAGE_ASSISTANCE_SONIFICATION)
                            .setContentType(AudioAttributes.CONTENT_TYPE_SONIFICATION)
                            .build();
                    AudioFormat fmt = new AudioFormat.Builder()
                            .setSampleRate(SAMPLE_RATE)
                            .setChannelMask(AudioFormat.CHANNEL_OUT_MONO)
                            .setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                            .build();
                    track = new AudioTrack(attrs, fmt, bytes, AudioTrack.MODE_STATIC, AudioManager.AUDIO_SESSION_ID_GENERATE);
                } else {
                    track = new AudioTrack(AudioManager.STREAM_SYSTEM, SAMPLE_RATE,
                            AudioFormat.CHANNEL_OUT_MONO, AudioFormat.ENCODING_PCM_16BIT,
                            bytes, AudioTrack.MODE_STATIC);
                }
                if (track.getState() != AudioTrack.STATE_INITIALIZED) {
                    try { track.release(); } catch (Throwable ignored) {}
                    return;
                }
                track.write(pcm, 0, pcm.length);
                tracks[cue] = track;
            } else {
                try { track.pause(); } catch (Throwable ignored) {}
                try { track.stop(); } catch (Throwable ignored) {}
                track.reloadStaticData();
            }
            track.play();
        } catch (Throwable ignored) {
        }
    }

    private static short[] synthesize(int cue) {
        switch (cue) {
            case TOGGLE_ON:
                return mixTwo(tone(520, 680, 48, 0.24), tone(780, 960, 56, 0.20), 34);
            case TOGGLE_OFF:
                return tone(620, 390, 52, 0.22);
            case TAB:
                return tone(470, 710, 38, 0.20);
            case SUCCESS: {
                short[] a = mixTwo(tone(587, 587, 55, 0.22), tone(880, 880, 62, 0.22), 46);
                return mixTwo(a, tone(1175, 1175, 92, 0.20), 92);
            }
            case SHUTTER:
                return mixTwo(clickBurst(26, 0.34, 1500), clickBurst(36, 0.30, 1050), 46);
            case WARN:
                return mixTwo(tone(360, 260, 72, 0.26), tone(300, 220, 82, 0.22), 78);
            case CLICK:
            default:
                return tone(610, 370, 26, 0.20);
        }
    }

    private static short[] tone(double f0, double f1, int ms, double amp) {
        int len = Math.max(128, (SAMPLE_RATE * ms) / 1000);
        short[] out = new short[len];
        double phase = 0;
        double attack = Math.max(1.0, len * 0.14);
        for (int i = 0; i < len; i++) {
            double t = (double) i / len;
            double freq = f0 + (f1 - f0) * t;
            phase += (2.0 * Math.PI * freq) / SAMPLE_RATE;
            double env = i < attack ? (i / attack) : Math.pow(1.0 - t, 1.8);
            double s = (Math.sin(phase) + 0.18 * Math.sin(phase * 2.0)) * env * amp;
            int v = (int) Math.round(s * 32767.0);
            if (v > 32767) v = 32767;
            if (v < -32768) v = -32768;
            out[i] = (short) v;
        }
        return out;
    }

    private static short[] clickBurst(int ms, double amp, double baseFreq) {
        int len = Math.max(128, (SAMPLE_RATE * ms) / 1000);
        short[] out = new short[len];
        long seed = 0x5DEECE66DL ^ (long) baseFreq;
        double phase = 0;
        for (int i = 0; i < len; i++) {
            double t = (double) i / len;
            double env = Math.pow(1.0 - t, 2.8);
            seed = (seed * 25214903917L + 11L) & 0xFFFFFFFFFFFFL;
            double noise = ((seed >> 32) / 32768.0) - 1.0;
            phase += (2.0 * Math.PI * baseFreq * (1.0 - 0.65 * t)) / SAMPLE_RATE;
            double s = (0.45 * noise + 0.55 * Math.sin(phase)) * env * amp;
            int v = (int) Math.round(s * 32767.0);
            if (v > 32767) v = 32767;
            if (v < -32768) v = -32768;
            out[i] = (short) v;
        }
        return out;
    }

    private static short[] mixTwo(short[] a, short[] b, int offsetMs) {
        int off = (SAMPLE_RATE * offsetMs) / 1000;
        int len = Math.max(a.length, off + b.length);
        short[] out = new short[len];
        for (int i = 0; i < len; i++) {
            int sum = 0;
            if (i < a.length) sum += a[i];
            int bi = i - off;
            if (bi >= 0 && bi < b.length) sum += b[bi];
            if (sum > 32767) sum = 32767;
            if (sum < -32768) sum = -32768;
            out[i] = (short) sum;
        }
        return out;
    }
}
