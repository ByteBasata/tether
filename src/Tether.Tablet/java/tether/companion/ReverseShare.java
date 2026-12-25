package tether.companion;

import android.content.Context;
import android.content.Intent;
import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.PixelFormat;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.AudioFormat;
import android.media.AudioRecord;
import android.media.Image;
import android.media.ImageReader;
import android.media.MediaRecorder;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.os.Handler;
import android.os.HandlerThread;
import android.os.Process;
import android.os.SystemClock;
import android.util.DisplayMetrics;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.ByteBuffer;
import java.nio.charset.Charset;

/**
 * The tablet side of the reverse link: the tablet screen and the tablet
 * microphone, sent to the PC over the same port the picture and the sound
 * already arrive on.
 *
 * <p>Both streams are one long <c>POST</c> with a chunked body. Every chunk is
 * one complete JPEG picture or one block of 48 kHz mono sound, so the PC needs
 * no length prefix, no second port and no new connection per frame. The same
 * receiver already runs inside the Tether server, which treats a chunk as one
 * whole frame.</p>
 *
 * <p>The picture is capped at 1280 pixels wide and encoded at quality 72. The
 * newest frame replaces an older one that has not been sent yet, so a slow
 * network moment costs resolution in time, never a growing delay. A stream
 * that breaks - the PC restarted, the Wi-Fi blinked - reconnects on its own
 * while the person keeps the switch on.</p>
 */
final class ReverseShare {
    /** The one port of Tether; the reverse routes live under it. */
    static final int PORT = 8099;

    /**
     * The largest side of the picture that is sent. The PC panel shows it at
     * about 700 pixels and the full-screen view at 1080, so 1440 keeps it
     * sharp while cutting the encode time enough to stay above 20 fps.
     */
    private static final int MAX_LONG_SIDE = 1280;

    /** The quality of the reverse picture. Text stays readable at 80. */
    private static final int JPEG_QUALITY = 80;

    /** At most one picture every 40 ms, about 25 per second. */
    private static final long FRAME_GAP_MS = 40;

    /** The rate of the tablet microphone and the shape of one sample. */
    private static final int MIC_RATE = 48000;
    private static final int MIC_BLOCK_BYTES = MIC_RATE / 50 * 2;

    /** Maximum time a blocking socket write may stall before the watchdog aborts it. */
    private static final long WRITE_STALL_TIMEOUT_MS = 4000;

    private static final Charset ASCII = Charset.forName("US-ASCII");
    private static final byte[] CRLF = {'\r', '\n'};

    /** Tells the page which switches are on; always called on the main thread. */
    interface Listener {
        void onReverseState(boolean screen, boolean mic);
    }

    private final Context context;
    private final Listener listener;
    private final Handler main;

    private volatile String host = "";
    private volatile int port = PORT;

    private volatile ScreenSession screen;
    private volatile MicSession mic;
    private volatile boolean disposed;
    private final Object watchdogLock = new Object();
    private Thread watchdogThread;

    ReverseShare(Context context, Listener listener) {
        this.context = context.getApplicationContext();
        this.listener = listener;
        this.main = new Handler(context.getMainLooper());
    }

    /** The PC the tablet sends to. Active streams reconnect immediately when it changes. */
    void setEndpoint(String address, int number) {
        String clean = address == null ? "" : address.trim();
        int safe = number > 0 && number <= 65535 ? number : PORT;
        if (clean.equals(host) && safe == port) return;
        host = clean;
        port = safe;
        reconnectNow();
    }

    /**
     * Drops any half-open upload sockets immediately so active screen/mic
     * reverse streams reopen right away after tablet wake or Wi-Fi recovery.
     */
    void reconnectNow() {
        final ScreenSession s = screen;
        final MicSession m = mic;
        if (s == null && m == null) return;
        Thread kicker = new Thread(new Runnable() {
            @Override
            public void run() {
                if (s != null) s.kickSocket();
                if (m != null) m.kickSocket();
            }
        }, "tether-reverse-kick");
        kicker.setDaemon(true);
        kicker.start();
    }

    private void ensureWatchdogRunning() {
        synchronized (watchdogLock) {
            if (disposed || watchdogThread != null) return;
            Thread t = new Thread(new Runnable() {
                @Override
                public void run() {
                    watchdogLoop();
                }
            }, "tether-write-watchdog");
            t.setDaemon(true);
            watchdogThread = t;
            t.start();
        }
    }

    private void watchdogLoop() {
        try {
            while (!disposed) {
                ScreenSession s = screen;
                MicSession m = mic;
                if (s == null && m == null) break;

                long now = SystemClock.elapsedRealtime();
                if (s != null) s.checkWriteStall(now);
                if (m != null) m.checkWriteStall(now);
                sleep(1000);
            }
        } finally {
            synchronized (watchdogLock) {
                if (watchdogThread == Thread.currentThread()) {
                    watchdogThread = null;
                }
            }
        }
    }

    /** True while the tablet screen is being sent. */
    boolean isScreenOn() {
        return screen != null;
    }

    /** True while the tablet microphone is being sent. */
    boolean isMicOn() {
        return mic != null;
    }

    /** Live normalized level (0..1) of the tablet microphone while active. */
    float getMicLevel() {
        MicSession session = mic;
        return session != null ? session.getLevel() : 0f;
    }

    /**
     * Starts sending the screen with the permission the system dialog just
     * granted. A second call replaces the first stream.
     */
    void startScreen(int resultCode, Intent data) {
        if (disposed) return;
        stopScreen();

        MediaProjectionManager manager =
                (MediaProjectionManager) context.getSystemService(Context.MEDIA_PROJECTION_SERVICE);
        if (manager == null || data == null) {
            report();
            return;
        }

        MediaProjection projection;
        try {
            projection = manager.getMediaProjection(resultCode, data);
        } catch (Exception denied) {
            // An old Android refuses a projection that has no foreground
            // service; the page simply keeps the switch off.
            projection = null;
        }

        if (projection == null) {
            report();
            return;
        }

        ScreenSession session = new ScreenSession(projection);
        try {
            session.start();
        } catch (Exception failed) {
            session.stop();
            report();
            return;
        }

        screen = session;
        ensureWatchdogRunning();
        report();
    }

    /** Stops the screen stream and releases the projection. */
    void stopScreen() {
        ScreenSession session = screen;
        screen = null;
        if (session != null) session.stop();
        report();
    }

    /** Starts sending the tablet microphone. The caller has the permission. */
    void startMic() {
        if (disposed || mic != null) {
            report();
            return;
        }

        MicSession session = new MicSession();
        try {
            session.start();
        } catch (Exception failed) {
            session.stop();
            report();
            return;
        }

        mic = session;
        ensureWatchdogRunning();
        report();
    }

    /** Stops the microphone stream and frees the recorder. */
    void stopMic() {
        MicSession session = mic;
        mic = null;
        if (session != null) session.stop();
        report();
    }

    /** Resizes an active screen stream after the tablet rotates. */
    void onDisplayChanged() {
        ScreenSession session = screen;
        if (session != null) session.onDisplayChanged();
    }

    /** Stops both streams but keeps the object ready for the next start. */
    void stopSharing() {
        stopScreen();
        stopMic();
    }

    /** Stops everything for good; the activity calls this when it closes. */
    void stopAll() {
        disposed = true;
        stopSharing();
    }

    private void report() {
        final boolean screenOn = screen != null;
        final boolean micOn = mic != null;
        main.post(new Runnable() {
            @Override
            public void run() {
                if (disposed) return;
                listener.onReverseState(screenOn, micOn);
            }
        });
    }

    // ----- Screen -------------------------------------------------------------

    /**
     * One screen stream: a virtual display mirrored into an image reader, a
     * JPEG encoder on the reader thread and one sender that keeps the newest
     * frame and posts it to the PC.
     */
    private final class ScreenSession implements ImageReader.OnImageAvailableListener {
        private final MediaProjection projection;
        private final MediaProjection.Callback callback;
        private final HandlerThread thread;
        private final Handler readerHandler;
        private ImageReader reader;
        private int width;
        private int height;
        private int density;

        private final Object mailbox = new Object();
        private final ByteArrayOutputStream jpeg = new ByteArrayOutputStream(192 * 1024);

        private volatile boolean running = true;
        private byte[] pending;

        private VirtualDisplay display;
        private volatile Socket socket;
        private volatile OutputStream out;
        private volatile long writeStartedAt;
        private byte[] lastFrame;
        private long lastSentAt;

        private Bitmap padded;
        private Bitmap cropped;
        private Canvas canvas;
        private long lastEncode;

        ScreenSession(MediaProjection projection) {
            this.projection = projection;

            int[] dims = computeDimensions();
            width = dims[0];
            height = dims[1];
            density = dims[2];

            thread = new HandlerThread("tether-screen");
            thread.start();
            readerHandler = new Handler(thread.getLooper());

            reader = ImageReader.newInstance(width, height, PixelFormat.RGBA_8888, 2);
            reader.setOnImageAvailableListener(this, readerHandler);

            callback = new MediaProjection.Callback() {
                @Override
                public void onStop() {
                    // The system took the projection back, or the person did.
                    // The same cleanup runs, and the page learns the switch is off.
                    shutDown();
                }
            };
            projection.registerCallback(callback, readerHandler);
        }

        private int[] computeDimensions() {
            DisplayMetrics metrics = context.getResources().getDisplayMetrics();
            int fullWidth = Math.max(1, metrics.widthPixels);
            int fullHeight = Math.max(1, metrics.heightPixels);
            int longSide = Math.max(fullWidth, fullHeight);
            float scale = longSide > MAX_LONG_SIDE ? (float) MAX_LONG_SIDE / longSide : 1f;
            int w = Math.max(2, Math.round(fullWidth * scale) & ~1);
            int h = Math.max(2, Math.round(fullHeight * scale) & ~1);
            int d = Math.max(120, Math.round(metrics.densityDpi * (float) w / fullWidth));
            return new int[]{w, h, d};
        }

        void onDisplayChanged() {
            if (!running) return;
            readerHandler.post(new Runnable() {
                @Override
                public void run() {
                    if (!running || display == null) return;
                    int[] dims = computeDimensions();
                    if (dims[0] == width && dims[1] == height) return;
                    ImageReader oldReader = reader;
                    try {
                        ImageReader nextReader = ImageReader.newInstance(
                                dims[0], dims[1], PixelFormat.RGBA_8888, 2);
                        nextReader.setOnImageAvailableListener(ScreenSession.this, readerHandler);
                        display.resize(dims[0], dims[1], dims[2]);
                        display.setSurface(nextReader.getSurface());
                        width = dims[0];
                        height = dims[1];
                        density = dims[2];
                        reader = nextReader;
                        recycleBitmaps();
                        if (oldReader != null) {
                            try {
                                oldReader.close();
                            } catch (Exception ignored) {}
                        }
                    } catch (Exception ignored) {
                        // Keep the previous virtual display size if resize fails.
                    }
                }
            });
        }

        private void recycleBitmaps() {
            if (padded != null) {
                padded.recycle();
                padded = null;
            }
            if (cropped != null) {
                cropped.recycle();
                cropped = null;
            }
            canvas = null;
        }

        void start() throws Exception {
            display = projection.createVirtualDisplay(
                    "TetherTablet", width, height, density,
                    DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR,
                    reader.getSurface(), null, readerHandler);

            Thread sender = new Thread(new Runnable() {
                @Override
                public void run() {
                    sendLoop();
                }
            }, "tether-screen-send");
            sender.start();
        }

        @Override
        public void onImageAvailable(ImageReader source) {
            if (!running) return;

            Image image = null;
            try {
                image = source.acquireLatestImage();
                if (image == null) return;

                long now = SystemClock.elapsedRealtime();
                if (now - lastEncode < FRAME_GAP_MS) return;
                lastEncode = now;

                byte[] frame = encode(image);
                if (frame != null) {
                    synchronized (mailbox) {
                        pending = frame;
                        mailbox.notifyAll();
                    }
                }
            } catch (Exception ignored) {
                // A frame that cannot be read is dropped; the next one comes.
            } finally {
                if (image != null) {
                    try {
                        image.close();
                    } catch (Exception ignored) {
                        // Already closed by the reader.
                    }
                }
            }
        }

        /** Turns one RGBA image into a JPEG, reusing every buffer. */
        private byte[] encode(Image image) {
            Image.Plane plane = image.getPlanes()[0];
            ByteBuffer buffer = plane.getBuffer();
            int pixelStride = plane.getPixelStride();
            int rowStride = plane.getRowStride();
            int imageWidth = image.getWidth();
            int imageHeight = image.getHeight();
            if (pixelStride <= 0 || imageWidth <= 0 || imageHeight <= 0) return null;

            // The reader pads every row to its own alignment. The bitmap takes
            // the padded width and the frame is cropped to the real one.
            int padding = rowStride - pixelStride * imageWidth;
            int paddedWidth = imageWidth + (padding > 0 ? padding / pixelStride : 0);

            if (padded == null || padded.getWidth() != paddedWidth || padded.getHeight() != imageHeight) {
                recycleBitmaps();
                padded = Bitmap.createBitmap(paddedWidth, imageHeight, Bitmap.Config.ARGB_8888);
            }

            buffer.position(0);
            padded.copyPixelsFromBuffer(buffer);

            Bitmap frame = padded;
            if (paddedWidth != imageWidth) {
                if (cropped == null) {
                    cropped = Bitmap.createBitmap(imageWidth, imageHeight, Bitmap.Config.ARGB_8888);
                    canvas = new Canvas(cropped);
                }
                canvas.drawBitmap(padded, 0, 0, null);
                frame = cropped;
            }

            jpeg.reset();
            if (!frame.compress(Bitmap.CompressFormat.JPEG, JPEG_QUALITY, jpeg)) return null;
            return jpeg.toByteArray();
        }

        private void sendLoop() {
            long backoffMs = 250;
            while (running) {
                byte[] frame;
                synchronized (mailbox) {
                    if (pending == null) {
                        try {
                            mailbox.wait(250);
                        } catch (InterruptedException stop) {
                            break;
                        }
                    }
                    frame = pending;
                    pending = null;
                }

                if (!running) break;
                if (frame == null) {
                    // A still screen produces no new picture. Repeating the
                    // last one once a second keeps the PC from reporting the
                    // stream as stopped while the person is still sharing.
                    byte[] held = lastFrame;
                    if (held == null || SystemClock.elapsedRealtime() - lastSentAt < 1000) continue;
                    frame = held;
                }

                try {
                    if (out == null) open();
                    writeStartedAt = SystemClock.elapsedRealtime();
                    try {
                        writeChunk(out, frame, frame.length);
                    } finally {
                        writeStartedAt = 0;
                    }
                    lastFrame = frame;
                    lastSentAt = SystemClock.elapsedRealtime();
                    backoffMs = 250;
                } catch (IOException gone) {
                    // The PC restarted or the Wi-Fi blinked: open a new
                    // request. The next picture is the newest one.
                    closeSocket();
                    if (!running) break;
                    sleep(backoffMs);
                    backoffMs = Math.min(2000, backoffMs * 2);
                }
            }

            closeSocket();
        }

        void checkWriteStall(long nowMs) {
            long started = writeStartedAt;
            if (started > 0 && nowMs - started > WRITE_STALL_TIMEOUT_MS) {
                closeSocket();
            }
        }

        void kickSocket() {
            closeSocket();
            synchronized (mailbox) {
                mailbox.notifyAll();
            }
        }

        private void open() throws IOException {
            String address = host;
            if (address.isEmpty()) throw new IOException("No PC address yet.");

            Socket fresh = new Socket();
            fresh.setTcpNoDelay(true);
            try {
                fresh.setKeepAlive(true);
            } catch (Exception ignored) {
            }
            try {
                fresh.setSendBufferSize(64 * 1024);
            } catch (Exception ignored) {
                // The system owns the size.
            }

            fresh.connect(new InetSocketAddress(address, port), 4000);
            fresh.setSoTimeout(4000);
            socket = fresh;
            OutputStream stream = fresh.getOutputStream();
            writeStartedAt = SystemClock.elapsedRealtime();
            try {
                writeHead(stream, address, port, "/tablet/screen");
            } finally {
                writeStartedAt = 0;
            }
            out = stream;
        }

        private void closeSocket() {
            writeStartedAt = 0;
            out = null;
            Socket old = socket;
            socket = null;
            if (old != null) {
                try {
                    old.close();
                } catch (Exception ignored) {
                    // Already closed.
                }
            }
        }

        /** Releases the display, the reader and the network; safe to call twice. */
        void stop() {
            shutDown();
        }

        private void shutDown() {
            if (!running) return;
            running = false;

            synchronized (mailbox) {
                pending = null;
                mailbox.notifyAll();
            }

            if (display != null) {
                try {
                    display.release();
                } catch (Exception ignored) {
                    // The projection may have taken the display away already.
                }
                display = null;
            }

            try {
                projection.unregisterCallback(callback);
            } catch (Exception ignored) {
                // Already unregistered or already stopped.
            }

            try {
                reader.close();
            } catch (Exception ignored) {
                // Already closed.
            }

            try {
                projection.stop();
            } catch (Exception ignored) {
                // Already stopped.
            }

            readerHandler.post(new Runnable() {
                @Override
                public void run() {
                    recycleBitmaps();
                }
            });
            thread.quitSafely();
            closeSocket();

            main.post(new Runnable() {
                @Override
                public void run() {
                    if (screen == ScreenSession.this) {
                        screen = null;
                        report();
                    }
                }
            });
        }
    }

    // ----- Microphone ---------------------------------------------------------

    /**
     * One microphone stream: the recorder reads 20 ms blocks and the same
     * thread posts them, so the sound keeps the pace of the call and never
     * piles up in a queue.
     */
    private final class MicSession {
        private volatile boolean running = true;
        private volatile float level;

        private volatile AudioRecord record;
        private Thread thread;
        private volatile Socket socket;
        private volatile OutputStream out;
        private volatile long writeStartedAt;

        float getLevel() {
            return running ? level : 0f;
        }

        private AudioRecord createAndStartRecorder() throws IOException {
            int minimum = AudioRecord.getMinBufferSize(
                    MIC_RATE, AudioFormat.CHANNEL_IN_MONO, AudioFormat.ENCODING_PCM_16BIT);
            if (minimum <= 0) minimum = MIC_RATE;

            // Quarter of a second of room: a stalled read costs a little
            // sound, never a growing delay.
            int buffer = Math.max(minimum, MIC_RATE / 2);

            AudioRecord fresh = new AudioRecord(
                    MediaRecorder.AudioSource.MIC,
                    MIC_RATE,
                    AudioFormat.CHANNEL_IN_MONO,
                    AudioFormat.ENCODING_PCM_16BIT,
                    buffer);

            if (fresh.getState() != AudioRecord.STATE_INITIALIZED) {
                try {
                    fresh.release();
                } catch (Exception ignored) {
                    // Nothing was opened.
                }
                throw new IOException("The tablet microphone did not open.");
            }

            try {
                fresh.startRecording();
            } catch (Exception failed) {
                try {
                    fresh.release();
                } catch (Exception ignored) {
                    // Nothing was opened.
                }
                throw new IOException("The tablet microphone did not start.");
            }
            return fresh;
        }

        private void releaseRecorder() {
            AudioRecord old = record;
            record = null;
            if (old != null) {
                try {
                    old.stop();
                } catch (Exception ignored) {
                }
                try {
                    old.release();
                } catch (Exception ignored) {
                }
            }
        }

        private boolean reopenRecorder() {
            releaseRecorder();
            for (int tries = 0; tries < 5 && running; tries++) {
                sleep(400);
                if (!running) return false;
                try {
                    record = createAndStartRecorder();
                    return true;
                } catch (Exception ignored) {
                    // Brief vendor audio lock during wake/call; retry before giving up.
                }
            }
            return false;
        }

        void start() throws IOException {
            record = createAndStartRecorder();

            thread = new Thread(new Runnable() {
                @Override
                public void run() {
                    readLoop();
                }
            }, "tether-mic");
            thread.start();
        }

        private void readLoop() {
            // The microphone keeps its own pace: audio priority keeps a busy
            // page from turning the sound into gaps.
            try {
                Process.setThreadPriority(Process.THREAD_PRIORITY_AUDIO);
            } catch (Exception ignored) {
                // The default priority is still usable.
            }

            byte[] block = new byte[MIC_BLOCK_BYTES];
            long backoffMs = 250;

            try {
                while (running) {
                    AudioRecord current = record;
                    if (current == null) {
                        if (!reopenRecorder()) break;
                        current = record;
                        if (current == null) break;
                    }

                    int read;
                    try {
                        read = current.read(block, 0, block.length);
                    } catch (Exception failed) {
                        if (!running) break;
                        if (!reopenRecorder()) break;
                        continue;
                    }

                    if (!running) break;
                    if (read <= 0) {
                        if (current.getRecordingState() != AudioRecord.RECORDSTATE_RECORDING) {
                            if (!reopenRecorder()) break;
                        }
                        continue;
                    }

                    // Measure live peak level for the dashboard VU bar (16-bit LE PCM).
                    int peak = 0;
                    for (int i = 0; i + 1 < read; i += 4) {
                        int s = (short) ((block[i] & 0xFF) | (block[i + 1] << 8));
                        int abs = s < 0 ? -s : s;
                        if (abs > peak) peak = abs;
                    }
                    float norm = Math.min(1f, (peak / 32768f) * 2.2f);
                    level = norm > level ? norm : (level * 0.72f + norm * 0.28f);

                    try {
                        if (out == null) open();
                        writeStartedAt = SystemClock.elapsedRealtime();
                        try {
                            writeChunk(out, block, read);
                        } finally {
                            writeStartedAt = 0;
                        }
                        backoffMs = 250;
                    } catch (IOException gone) {
                        closeSocket();
                        if (!running) break;
                        sleep(backoffMs);
                        backoffMs = Math.min(1600, backoffMs * 2);

                        // The read buffer filled while the socket was away: drop
                        // the old sound and continue from what is heard now.
                        try {
                            AudioRecord rec = record;
                            if (rec != null && rec.getRecordingState() == AudioRecord.RECORDSTATE_RECORDING) {
                                rec.stop();
                                rec.startRecording();
                            }
                        } catch (Exception ignored) {
                            // Next read iteration reopens if needed.
                        }
                    }
                }
            } finally {
                running = false;
                level = 0f;
                closeSocket();
                releaseRecorder();
                main.post(new Runnable() {
                    @Override
                    public void run() {
                        if (mic == MicSession.this) {
                            mic = null;
                            report();
                        }
                    }
                });
            }
        }

        void checkWriteStall(long nowMs) {
            long started = writeStartedAt;
            if (started > 0 && nowMs - started > WRITE_STALL_TIMEOUT_MS) {
                closeSocket();
            }
        }

        void kickSocket() {
            closeSocket();
        }

        private void open() throws IOException {
            String address = host;
            if (address.isEmpty()) throw new IOException("No PC address yet.");

            Socket fresh = new Socket();
            fresh.setTcpNoDelay(true);
            try {
                fresh.setKeepAlive(true);
            } catch (Exception ignored) {
            }
            try {
                fresh.setSendBufferSize(32 * 1024);
            } catch (Exception ignored) {
                // The system owns the size.
            }

            fresh.connect(new InetSocketAddress(address, port), 4000);
            fresh.setSoTimeout(4000);
            socket = fresh;
            OutputStream stream = fresh.getOutputStream();
            writeStartedAt = SystemClock.elapsedRealtime();
            try {
                writeHead(stream, address, port, "/tablet/mic");
            } finally {
                writeStartedAt = 0;
            }
            out = stream;
        }

        private void closeSocket() {
            writeStartedAt = 0;
            out = null;
            Socket old = socket;
            socket = null;
            if (old != null) {
                try {
                    old.close();
                } catch (Exception ignored) {
                    // Already closed.
                }
            }
        }

        void stop() {
            running = false;
            level = 0f;
            closeSocket();

            AudioRecord rec = record;
            if (rec != null) {
                try {
                    rec.stop();
                } catch (Exception ignored) {
                    // Already stopped.
                }
            }

            Thread worker = thread;
            thread = null;
            if (worker != null && worker != Thread.currentThread()) {
                try {
                    worker.join(600);
                } catch (InterruptedException ignored) {
                    Thread.currentThread().interrupt();
                }
            }

            releaseRecorder();

            main.post(new Runnable() {
                @Override
                public void run() {
                    if (mic == MicSession.this) {
                        mic = null;
                        report();
                    }
                }
            });
        }
    }

    // ----- The one request shape ---------------------------------------------

    /** Writes the head of the long POST that carries one stream. */
    private static void writeHead(OutputStream out, String host, int port, String path) throws IOException {
        String hostHeader = host != null && host.indexOf(':') >= 0 && !host.startsWith("[")
                ? "[" + host + "]"
                : host;
        String head = "POST " + path + " HTTP/1.1\r\n"
                + "Host: " + hostHeader + ":" + port + "\r\n"
                + "Content-Type: application/octet-stream\r\n"
                + "Transfer-Encoding: chunked\r\n"
                + "Connection: close\r\n"
                + "\r\n";
        out.write(head.getBytes(ASCII));
        out.flush();
    }

    /** Writes one complete chunk: the size, the bytes and the line end. */
    private static void writeChunk(OutputStream out, byte[] data, int length) throws IOException {
        out.write(Integer.toHexString(length).getBytes(ASCII));
        out.write(CRLF);
        out.write(data, 0, length);
        out.write(CRLF);
        out.flush();
    }

    private static void sleep(long milliseconds) {
        try {
            Thread.sleep(milliseconds);
        } catch (InterruptedException stop) {
            Thread.currentThread().interrupt();
        }
    }
}
