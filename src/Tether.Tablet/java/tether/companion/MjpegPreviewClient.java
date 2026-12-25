package tether.companion;

import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.os.Handler;
import android.os.Looper;

import java.io.BufferedInputStream;
import java.io.ByteArrayOutputStream;
import java.io.EOFException;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;

/**
 * Lightweight LAN-only MJPEG preview reader for the Stream Hero card.
 * Streams live JPEG frames from /stream off the UI thread at ~12-15 fps so
 * the tablet dashboard mirrors the Desktop app's live projection stage.
 */
final class MjpegPreviewClient {
    interface Listener {
        void onFrame(Bitmap bitmap);
    }

    private static final int MAX_FRAME_BYTES = 4 * 1024 * 1024;
    private static final long MIN_FRAME_INTERVAL_MS = 68L;

    private final Handler main = new Handler(Looper.getMainLooper());
    private final Listener listener;

    private volatile int generation;
    private volatile boolean running;
    private volatile HttpURLConnection activeConn;
    private volatile String authPin = "";
    private Thread worker;
    private String activeUrl = "";

    // Reuse decoded bitmaps instead of allocating a ~1.8 MB native bitmap on
    // every frame: the worker draws into one spare bitmap while the other is
    // on screen, and the UI hands the previous frame back after switching.
    private final Object poolLock = new Object();
    private Bitmap reusable;
    private Bitmap displayed;

    MjpegPreviewClient(Listener listener) {
        this.listener = listener;
    }

    void setPin(String pin) {
        authPin = pin == null ? "" : pin.trim();
    }

    synchronized void start(final String host, final int port) {
        startInternal(host, port, false);
    }

    /** Forces a fresh TCP connection immediately (used after tablet wake or Wi-Fi recovery). */
    synchronized void restart(final String host, final int port) {
        startInternal(host, port, true);
    }

    private void startInternal(final String host, final int port, boolean force) {
        if (host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            stop();
            return;
        }
        String address = host.indexOf(':') >= 0 && !host.startsWith("[") ? "[" + host + "]" : host;
        final String url = "http://" + address + ":" + port + "/stream";
        if (!force && running && url.equals(activeUrl)) return;

        stop();
        final int myGen = ++generation;
        activeUrl = url;
        running = true;
        worker = new Thread(new Runnable() {
            @Override
            public void run() {
                pumpLoop(url, myGen);
            }
        }, "tether-hero-preview");
        worker.setDaemon(true);
        worker.start();
    }

    synchronized void stop() {
        generation++;
        running = false;
        activeUrl = "";
        synchronized (poolLock) {
            reusable = null;
        }
        final HttpURLConnection conn = activeConn;
        activeConn = null;
        if (conn != null) {
            // Disconnect off-caller if on main thread to avoid NetworkOnMainThreadException.
            if (Looper.myLooper() == Looper.getMainLooper()) {
                new Thread(new Runnable() {
                    @Override
                    public void run() {
                        try {
                            conn.disconnect();
                        } catch (Exception ignored) {
                        }
                    }
                }).start();
            } else {
                try {
                    conn.disconnect();
                } catch (Exception ignored) {
                }
            }
        }
        if (worker != null) {
            worker.interrupt();
            worker = null;
        }
    }

    private void pumpLoop(String urlString, final int myGen) {
        long backoffMs = 500;
        long lastDecodedAt = 0;
        byte[] frameBuf = new byte[128 * 1024];
        byte[] skipBuf = new byte[8192];
        StringBuilder lineBuf = new StringBuilder(96);

        while (running && generation == myGen) {
            HttpURLConnection conn = null;
            try {
                URL url = new URL(urlString);
                conn = (HttpURLConnection) url.openConnection();
                conn.setConnectTimeout(2000);
                conn.setReadTimeout(4000);
                conn.setUseCaches(false);
                conn.setRequestProperty("Accept", "multipart/x-mixed-replace, image/jpeg");
                String pin = authPin;
                if (!pin.isEmpty()) conn.setRequestProperty("X-Tether-Pin", pin);
                if (generation != myGen) break;
                activeConn = conn;

                if (conn.getResponseCode() != 200) {
                    throw new IOException("HTTP " + conn.getResponseCode());
                }

                backoffMs = 500;
                BufferedInputStream in = new BufferedInputStream(conn.getInputStream(), 32768);
                BitmapFactory.Options opts = new BitmapFactory.Options();
                opts.inPreferredConfig = Bitmap.Config.RGB_565;
                opts.inMutable = true;

                while (running && generation == myGen) {
                    int contentLength = readPartLength(in, lineBuf);
                    if (contentLength <= 0 || contentLength > MAX_FRAME_BYTES) {
                        if (contentLength < 0) break;
                        skipFully(in, contentLength, skipBuf);
                        continue;
                    }

                    long now = System.currentTimeMillis();
                    if (now - lastDecodedAt < MIN_FRAME_INTERVAL_MS) {
                        skipFully(in, contentLength, skipBuf);
                        continue;
                    }

                    if (frameBuf.length < contentLength) {
                        frameBuf = new byte[Math.min(MAX_FRAME_BYTES, Math.max(contentLength, frameBuf.length * 2))];
                    }
                    readExactInto(in, frameBuf, contentLength);
                    if (!running || generation != myGen) break;

                    Bitmap reuse = acquireReusable();
                    opts.inBitmap = reuse;
                    Bitmap bmp = null;
                    try {
                        bmp = BitmapFactory.decodeByteArray(frameBuf, 0, contentLength, opts);
                    } catch (IllegalArgumentException mismatch) {
                        // The spare bitmap has a different size (for example a
                        // placeholder frame): decode fresh and drop the spare.
                        bmp = null;
                    }
                    opts.inBitmap = null;
                    if (bmp == null && reuse != null) {
                        bmp = BitmapFactory.decodeByteArray(frameBuf, 0, contentLength, opts);
                        if (bmp != null) releaseReusable(reuse);
                    }

                    if (bmp != null) {
                        lastDecodedAt = now;
                        final Bitmap out = bmp;
                        final int gen = myGen;
                        if (running && generation == gen && listener != null) {
                            main.post(new Runnable() {
                                @Override
                                public void run() {
                                    if (running && generation == gen) {
                                        listener.onFrame(out);
                                        Bitmap old = displayed;
                                        displayed = out;
                                        if (old != null && old != out) releaseReusable(old);
                                    } else {
                                        releaseReusable(out);
                                    }
                                }
                            });
                        } else {
                            releaseReusable(out);
                        }
                    } else if (reuse != null) {
                        releaseReusable(reuse);
                    }
                }
            } catch (Exception ignored) {
                if (!running || generation != myGen) break;
            } finally {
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
            } catch (InterruptedException ignored) {
                break;
            }
            backoffMs = Math.min(2500, backoffMs + 400);
        }
    }

    private Bitmap acquireReusable() {
        synchronized (poolLock) {
            Bitmap bitmap = reusable;
            reusable = null;
            if (bitmap != null && !bitmap.isRecycled() && bitmap.isMutable()) return bitmap;
            return null;
        }
    }

    private void releaseReusable(Bitmap bitmap) {
        if (bitmap == null || bitmap.isRecycled() || !bitmap.isMutable()) return;
        synchronized (poolLock) {
            if (reusable == null || reusable.isRecycled()) reusable = bitmap;
        }
    }

    /** Reads multipart part headers until the blank line and returns Content-Length (or -1 on EOF). */
    private static int readPartLength(InputStream in, StringBuilder lineBuf) throws IOException {
        int contentLength = 0;
        boolean sawHeader = false;
        while (true) {
            String line = readLine(in, lineBuf);
            if (line == null) return -1;
            if (line.isEmpty()) {
                if (sawHeader) return contentLength;
                continue;
            }
            if (line.startsWith("--")) {
                sawHeader = true;
                contentLength = 0;
                continue;
            }
            sawHeader = true;
            int colon = line.indexOf(':');
            if (colon > 0 && line.substring(0, colon).trim().equalsIgnoreCase("Content-Length")) {
                try {
                    contentLength = Integer.parseInt(line.substring(colon + 1).trim());
                } catch (NumberFormatException ignored) {
                    contentLength = 0;
                }
            }
        }
    }

    private static String readLine(InputStream in, StringBuilder buf) throws IOException {
        buf.setLength(0);
        int b;
        while ((b = in.read()) != -1) {
            if (b == '\n') break;
            if (b != '\r') buf.append((char) b);
            if (buf.length() > 4096) throw new IOException("Header line too long");
        }
        if (b == -1 && buf.length() == 0) return null;
        return buf.toString();
    }

    private static void readExactInto(InputStream in, byte[] out, int length) throws IOException {
        int offset = 0;
        while (offset < length) {
            int n = in.read(out, offset, length - offset);
            if (n < 0) throw new EOFException();
            offset += n;
        }
    }

    private static void skipFully(InputStream in, int length, byte[] scratch) throws IOException {
        int remaining = length;
        while (remaining > 0) {
            int n = in.read(scratch, 0, Math.min(scratch.length, remaining));
            if (n < 0) throw new EOFException();
            remaining -= n;
        }
    }
}
