package tether.companion;

import android.content.ContentResolver;
import android.net.Uri;
import android.os.Handler;
import android.os.Looper;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLEncoder;
import java.nio.charset.Charset;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;

/**
 * Lightweight LAN-only client for the PC's /status and /control routes,
 * keeping the tablet dashboard and Desktop workspace in live sync without
 * treating HTTP 404 (older PC server) as an offline disconnect.
 */
final class PcClient {
    private static final Charset UTF8 = Charset.forName("UTF-8");

    static final class Status {
        final boolean reachable;
        final int httpCode;
        final boolean screen;
        final boolean sound;
        final int clients;
        final double fps;
        final double kbPerSecond;
        final boolean tabletScreen;
        final boolean tabletMic;
        final double tabletFps;
        final double micLevel;
        final String hostName;
        final int screenHeight;
        final String micRoute;
        final String micDevice;
        final boolean micHasCable;
        final String sourceId;
        final String sourceLabel;
        final String quality;
        final int effectiveQuality;
        final boolean adaptiveQuality;
        final double latencyMs;
        final boolean inputEnabled;
        final boolean pinRequired;
        final int fileCount;
        final int cpuPct;
        final int ramPct;
        final double ramUsedGb;
        final double ramTotalGb;
        final int batteryPct;
        final boolean onAc;
        final int pcVol;
        final boolean pcMuted;

        Status(boolean reachable, int httpCode, boolean screen, boolean sound, int clients,
               double fps, double kbPerSecond, boolean tabletScreen, boolean tabletMic,
               double tabletFps, double micLevel, String hostName, int screenHeight,
               String micRoute, String micDevice, boolean micHasCable,
               String sourceId, String sourceLabel, String quality,
               int effectiveQuality, boolean adaptiveQuality, double latencyMs,
               boolean inputEnabled, boolean pinRequired, int fileCount,
               int cpuPct, int ramPct, double ramUsedGb, double ramTotalGb,
               int batteryPct, boolean onAc, int pcVol, boolean pcMuted) {
            this.reachable = reachable;
            this.httpCode = httpCode;
            this.screen = screen;
            this.sound = sound;
            this.clients = clients;
            this.fps = fps;
            this.kbPerSecond = kbPerSecond;
            this.tabletScreen = tabletScreen;
            this.tabletMic = tabletMic;
            this.tabletFps = tabletFps;
            this.micLevel = micLevel;
            this.hostName = hostName;
            this.screenHeight = screenHeight;
            this.micRoute = micRoute;
            this.micDevice = micDevice;
            this.micHasCable = micHasCable;
            this.sourceId = sourceId;
            this.sourceLabel = sourceLabel;
            this.quality = quality;
            this.effectiveQuality = effectiveQuality;
            this.adaptiveQuality = adaptiveQuality;
            this.latencyMs = latencyMs;
            this.inputEnabled = inputEnabled;
            this.pinRequired = pinRequired;
            this.fileCount = fileCount;
            this.cpuPct = cpuPct;
            this.ramPct = ramPct;
            this.ramUsedGb = ramUsedGb;
            this.ramTotalGb = ramTotalGb;
            this.batteryPct = batteryPct;
            this.onAc = onAc;
            this.pcVol = pcVol;
            this.pcMuted = pcMuted;
        }

        static Status offline() {
            return error(0);
        }

        static Status error(int httpCode) {
            return new Status(false, httpCode, false, false, 0, 0, 0, false, false, 0, 0,
                    "", 0, "off", "", false, "monitor:0", "Primary screen", "balanced",
                    86, true, 0, true, httpCode == 401, 0,
                    0, 0, 0, 0, -1, true, -1, false);
        }
    }

    static final class SharedFile {
        final String name;
        final long size;

        SharedFile(String name, long size) {
            this.name = name;
            this.size = size;
        }
    }

    interface ActionCallback {
        void onDone(boolean ok, int code, String message);
    }

    interface TextCallback {
        void onText(boolean ok, String text);
    }

    interface FilesCallback {
        void onFiles(List<SharedFile> files);
    }

    static final class CaptureSource {
        final String id;
        final String kind;
        final String label;
        final String detail;

        CaptureSource(String id, String kind, String label, String detail) {
            this.id = id;
            this.kind = kind;
            this.label = label;
            this.detail = detail;
        }
    }

    static final class PcWindow {
        final String id;
        final String title;

        PcWindow(String id, String title) {
            this.id = id;
            this.title = title;
        }
    }

    interface WindowsCallback {
        void onWindows(List<PcWindow> windows);
    }

    interface Callback {
        void onStatus(Status status);
    }

    interface SourcesCallback {
        void onSources(String activeId, List<CaptureSource> sources);
    }

    private final ExecutorService executor = Executors.newSingleThreadExecutor();
    private final ExecutorService transferExecutor = Executors.newCachedThreadPool();
    private final Handler main = new Handler(Looper.getMainLooper());
    private volatile boolean closed;
    private volatile String authPin = "";

    void setPin(String pin) {
        authPin = pin == null ? "" : pin.trim();
    }

    private void attachAuth(HttpURLConnection conn) {
        String pin = authPin;
        if (!pin.isEmpty()) conn.setRequestProperty("X-Tether-Pin", pin);
    }

    void fetchStatus(final String host, final int port, final Callback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            post(callback, Status.offline());
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                Status result = request("GET", endpoint(host, port, "/status"), null);
                post(callback, result);
            }
        });
    }

    void postControl(final String host, final int port, final String jsonBody, final Callback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            post(callback, Status.offline());
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                Status result = request("POST", endpoint(host, port, "/control"), jsonBody);
                post(callback, result);
            }
        });
    }

    void fetchSources(final String host, final int port, final SourcesCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postSources(callback, "", Collections.<CaptureSource>emptyList());
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                String activeId = "";
                List<CaptureSource> list = new ArrayList<CaptureSource>();
                HttpURLConnection conn = null;
                try {
                    URL url = new URL(endpoint(host, port, "/sources"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("GET");
                    conn.setConnectTimeout(1800);
                    conn.setReadTimeout(2500);
                    conn.setUseCaches(false);
                    attachAuth(conn);

                    if (conn.getResponseCode() == 200) {
                        InputStream in = conn.getInputStream();
                        ByteArrayOutputStream buf = new ByteArrayOutputStream();
                        byte[] chunk = new byte[1024];
                        int n;
                        while ((n = in.read(chunk)) > 0) buf.write(chunk, 0, n);
                        in.close();

                        JSONObject root = new JSONObject(new String(buf.toByteArray(), UTF8));
                        activeId = root.optString("activeId", "");
                        JSONArray arr = root.optJSONArray("sources");
                        if (arr != null) {
                            for (int i = 0; i < arr.length(); i++) {
                                JSONObject item = arr.optJSONObject(i);
                                if (item == null) continue;
                                String id = item.optString("id", "");
                                if (id.isEmpty()) continue;
                                list.add(new CaptureSource(
                                        id,
                                        item.optString("kind", "monitor"),
                                        item.optString("label", id),
                                        item.optString("detail", "")));
                            }
                        }
                    }
                } catch (Exception ignored) {
                } finally {
                    if (conn != null) conn.disconnect();
                }
                postSources(callback, activeId, list);
            }
        });
    }

    private void postSources(final SourcesCallback callback, final String activeId, final List<CaptureSource> list) {
        if (callback == null || closed) return;
        main.post(new Runnable() {
            @Override
            public void run() {
                if (!closed) callback.onSources(activeId, list);
            }
        });
    }

    void postInput(final String host, final int port, final String jsonBody, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    URL url = new URL(endpoint(host, port, "/input"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(1500);
                    conn.setReadTimeout(2000);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    attachAuth(conn);
                    conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    byte[] bytes = jsonBody.getBytes(UTF8);
                    conn.setFixedLengthStreamingMode(bytes.length);
                    OutputStream out = conn.getOutputStream();
                    out.write(bytes);
                    out.flush();
                    out.close();
                    int code = conn.getResponseCode();
                    postAction(callback, code == 200, code, code == 403 ? "View-only mode on PC" : "");
                } catch (Exception ex) {
                    postAction(callback, false, 0, ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void getClipboard(final String host, final int port, final TextCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postText(callback, false, "");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    URL url = new URL(endpoint(host, port, "/clipboard"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("GET");
                    conn.setConnectTimeout(1500);
                    conn.setReadTimeout(2500);
                    conn.setUseCaches(false);
                    attachAuth(conn);
                    if (conn.getResponseCode() == 200) {
                        String json = readStreamText(conn.getInputStream());
                        JSONObject obj = new JSONObject(json);
                        postText(callback, true, obj.optString("text", ""));
                    } else {
                        postText(callback, false, "");
                    }
                } catch (Exception ignored) {
                    postText(callback, false, "");
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void postClipboard(final String host, final int port, final String text, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    JSONObject obj = new JSONObject();
                    obj.put("text", text == null ? "" : text);
                    byte[] bytes = obj.toString().getBytes(UTF8);
                    URL url = new URL(endpoint(host, port, "/clipboard"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(1500);
                    conn.setReadTimeout(2500);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    attachAuth(conn);
                    conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    conn.setFixedLengthStreamingMode(bytes.length);
                    OutputStream out = conn.getOutputStream();
                    out.write(bytes);
                    out.flush();
                    out.close();
                    int code = conn.getResponseCode();
                    postAction(callback, code == 200, code, "");
                } catch (Exception ex) {
                    postAction(callback, false, 0, ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void fetchFiles(final String host, final int port, final FilesCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postFiles(callback, Collections.<SharedFile>emptyList());
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                List<SharedFile> list = new ArrayList<SharedFile>();
                HttpURLConnection conn = null;
                try {
                    URL url = new URL(endpoint(host, port, "/files"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("GET");
                    conn.setConnectTimeout(1800);
                    conn.setReadTimeout(3000);
                    conn.setUseCaches(false);
                    attachAuth(conn);
                    if (conn.getResponseCode() == 200) {
                        JSONObject root = new JSONObject(readStreamText(conn.getInputStream()));
                        JSONArray arr = root.optJSONArray("files");
                        if (arr != null) {
                            for (int i = 0; i < arr.length(); i++) {
                                JSONObject item = arr.optJSONObject(i);
                                if (item == null) continue;
                                String name = item.optString("name", "");
                                if (!name.isEmpty()) list.add(new SharedFile(name, item.optLong("size", 0)));
                            }
                        }
                    }
                } catch (Exception ignored) {
                } finally {
                    if (conn != null) conn.disconnect();
                }
                postFiles(callback, list);
            }
        });
    }

    void uploadFile(final String host, final int port, final String fileName,
                    final ContentResolver resolver, final Uri uri, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        transferExecutor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                InputStream in = null;
                try {
                    in = resolver.openInputStream(uri);
                    if (in == null) {
                        postAction(callback, false, 0, "Could not open selected file.");
                        return;
                    }
                    String encoded = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20");
                    URL url = new URL(endpoint(host, port, "/files/upload?name=" + encoded));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(4000);
                    conn.setReadTimeout(30000);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    conn.setChunkedStreamingMode(64 * 1024);
                    conn.setRequestProperty("Connection", "close");
                    attachAuth(conn);
                    conn.setRequestProperty("Content-Type", "application/octet-stream");
                    conn.setRequestProperty("X-File-Name", encoded);

                    OutputStream out = conn.getOutputStream();
                    byte[] buf = new byte[64 * 1024];
                    int n;
                    while ((n = in.read(buf)) > 0) {
                        out.write(buf, 0, n);
                    }
                    out.flush();
                    out.close();

                    int code = conn.getResponseCode();
                    if (code == 200) {
                        String resp = readStreamText(conn.getInputStream());
                        String saved = fileName;
                        try {
                            saved = new JSONObject(resp).optString("name", fileName);
                        } catch (Exception ignored) {
                        }
                        postAction(callback, true, 200, saved);
                    } else if (code == 413) {
                        postAction(callback, false, 413, "File exceeds 256 MB limit.");
                    } else {
                        postAction(callback, false, code, "Upload failed (HTTP " + code + ").");
                    }
                } catch (Exception ex) {
                    postAction(callback, false, 0, "Upload failed: " + ex.getMessage());
                } finally {
                    try { if (in != null) in.close(); } catch (Exception ignored) {}
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void downloadFile(final String host, final int port, final String fileName,
                      final OutputStream out, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            try { out.close(); } catch (Exception ignored) {}
            postAction(callback, false, 0, "offline");
            return;
        }
        transferExecutor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) {
                    try { out.close(); } catch (Exception ignored) {}
                    return;
                }
                HttpURLConnection conn = null;
                InputStream in = null;
                try {
                    String encoded = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20");
                    URL url = new URL(endpoint(host, port, "/files/download?name=" + encoded));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("GET");
                    conn.setConnectTimeout(4000);
                    conn.setReadTimeout(30000);
                    conn.setUseCaches(false);
                    conn.setRequestProperty("Connection", "close");
                    attachAuth(conn);
                    int code = conn.getResponseCode();
                    if (code != 200) {
                        postAction(callback, false, code, "Download failed (HTTP " + code + ").");
                        return;
                    }
                    in = conn.getInputStream();
                    byte[] buf = new byte[64 * 1024];
                    int n;
                    while ((n = in.read(buf)) > 0) {
                        out.write(buf, 0, n);
                    }
                    out.flush();
                    postAction(callback, true, 200, fileName);
                } catch (Exception ex) {
                    postAction(callback, false, 0, "Download failed: " + ex.getMessage());
                } finally {
                    try { if (in != null) in.close(); } catch (Exception ignored) {}
                    try { out.close(); } catch (Exception ignored) {}
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void verifyPin(final String host, final int port, final String pin, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    JSONObject obj = new JSONObject();
                    obj.put("pin", pin == null ? "" : pin.trim());
                    byte[] bytes = obj.toString().getBytes(UTF8);
                    URL url = new URL(endpoint(host, port, "/auth"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(2000);
                    conn.setReadTimeout(2500);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    conn.setFixedLengthStreamingMode(bytes.length);
                    OutputStream out = conn.getOutputStream();
                    out.write(bytes);
                    out.flush();
                    out.close();
                    int code = conn.getResponseCode();
                    postAction(callback, code == 200, code, code == 429 ? "Too many tries. Wait and retry." : (code == 401 ? "Wrong PIN." : ""));
                } catch (Exception ex) {
                    postAction(callback, false, 0, ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void takeScreenshot(final String host, final int port, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    URL url = new URL(endpoint(host, port, "/screenshot"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(2500);
                    conn.setReadTimeout(8000);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    attachAuth(conn);
                    conn.setFixedLengthStreamingMode(0);
                    conn.getOutputStream().close();
                    int code = conn.getResponseCode();
                    if (code == 200) {
                        JSONObject o = new JSONObject(readStreamText(conn.getInputStream()));
                        postAction(callback, true, 200, o.optString("name", ""));
                    } else {
                        postAction(callback, false, code, "Screenshot failed (HTTP " + code + ").");
                    }
                } catch (Exception ex) {
                    postAction(callback, false, 0, "Screenshot failed: " + ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void deleteFile(final String host, final int port, final String fileName, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    String encoded = URLEncoder.encode(fileName, "UTF-8").replace("+", "%20");
                    URL url = new URL(endpoint(host, port, "/files/delete?name=" + encoded));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(2000);
                    conn.setReadTimeout(3000);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    attachAuth(conn);
                    conn.setFixedLengthStreamingMode(0);
                    conn.getOutputStream().close();
                    int code = conn.getResponseCode();
                    postAction(callback, code == 200, code, fileName);
                } catch (Exception ex) {
                    postAction(callback, false, 0, ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void fetchWindows(final String host, final int port, final WindowsCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postWindows(callback, Collections.<PcWindow>emptyList());
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                List<PcWindow> list = new ArrayList<PcWindow>();
                HttpURLConnection conn = null;
                try {
                    URL url = new URL(endpoint(host, port, "/windows"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("GET");
                    conn.setConnectTimeout(1800);
                    conn.setReadTimeout(2500);
                    conn.setUseCaches(false);
                    attachAuth(conn);
                    if (conn.getResponseCode() == 200) {
                        JSONObject root = new JSONObject(readStreamText(conn.getInputStream()));
                        JSONArray arr = root.optJSONArray("windows");
                        if (arr != null) {
                            for (int i = 0; i < arr.length(); i++) {
                                JSONObject item = arr.optJSONObject(i);
                                if (item == null) continue;
                                String id = item.optString("id", "");
                                String title = item.optString("title", "");
                                if (!id.isEmpty()) list.add(new PcWindow(id, title.isEmpty() ? id : title));
                            }
                        }
                    }
                } catch (Exception ignored) {
                } finally {
                    if (conn != null) conn.disconnect();
                }
                postWindows(callback, list);
            }
        });
    }

    void postWindowAction(final String host, final int port, final String id, final String action, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    JSONObject obj = new JSONObject();
                    obj.put("id", id);
                    obj.put("action", action);
                    byte[] bytes = obj.toString().getBytes(UTF8);
                    URL url = new URL(endpoint(host, port, "/window"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(1500);
                    conn.setReadTimeout(2500);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    attachAuth(conn);
                    conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    conn.setFixedLengthStreamingMode(bytes.length);
                    OutputStream out = conn.getOutputStream();
                    out.write(bytes);
                    out.flush();
                    out.close();
                    int code = conn.getResponseCode();
                    postAction(callback, code == 200, code, code == 403 ? "View-only mode on PC" : "");
                } catch (Exception ex) {
                    postAction(callback, false, 0, ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void openUrlOnPc(final String host, final int port, final String targetUrl, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    JSONObject obj = new JSONObject();
                    obj.put("url", targetUrl);
                    byte[] bytes = obj.toString().getBytes(UTF8);
                    URL url = new URL(endpoint(host, port, "/open-url"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(1500);
                    conn.setReadTimeout(2500);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    attachAuth(conn);
                    conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    conn.setFixedLengthStreamingMode(bytes.length);
                    OutputStream out = conn.getOutputStream();
                    out.write(bytes);
                    out.flush();
                    out.close();
                    int code = conn.getResponseCode();
                    postAction(callback, code == 200, code, code == 403 ? "View-only mode on PC" : (code == 400 ? "Only http/https links allowed" : ""));
                } catch (Exception ex) {
                    postAction(callback, false, 0, ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    void postVolume(final String host, final int port, final int volumePercent, final Boolean muted, final ActionCallback callback) {
        if (closed || host == null || host.isEmpty() || !MainActivity.isPrivateHost(host)) {
            postAction(callback, false, 0, "offline");
            return;
        }
        executor.execute(new Runnable() {
            @Override
            public void run() {
                if (closed) return;
                HttpURLConnection conn = null;
                try {
                    JSONObject obj = new JSONObject();
                    if (volumePercent >= 0) obj.put("volume", Math.max(0, Math.min(100, volumePercent)));
                    if (muted != null) obj.put("muted", muted.booleanValue());
                    byte[] bytes = obj.toString().getBytes(UTF8);
                    URL url = new URL(endpoint(host, port, "/volume"));
                    conn = (HttpURLConnection) url.openConnection();
                    conn.setRequestMethod("POST");
                    conn.setConnectTimeout(1500);
                    conn.setReadTimeout(2000);
                    conn.setUseCaches(false);
                    conn.setDoOutput(true);
                    attachAuth(conn);
                    conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                    conn.setFixedLengthStreamingMode(bytes.length);
                    OutputStream out = conn.getOutputStream();
                    out.write(bytes);
                    out.flush();
                    out.close();
                    int code = conn.getResponseCode();
                    postAction(callback, code == 200, code, code == 403 ? "View-only mode on PC" : "");
                } catch (Exception ex) {
                    postAction(callback, false, 0, ex.getMessage());
                } finally {
                    if (conn != null) conn.disconnect();
                }
            }
        });
    }

    private void postWindows(final WindowsCallback callback, final List<PcWindow> windows) {
        if (callback == null || closed) return;
        main.post(new Runnable() {
            @Override
            public void run() {
                if (!closed) callback.onWindows(windows);
            }
        });
    }

    private static String readStreamText(InputStream in) throws Exception {
        ByteArrayOutputStream buf = new ByteArrayOutputStream();
        byte[] chunk = new byte[1024];
        int n;
        while ((n = in.read(chunk)) > 0) buf.write(chunk, 0, n);
        in.close();
        return new String(buf.toByteArray(), UTF8);
    }

    private void postAction(final ActionCallback callback, final boolean ok, final int code, final String msg) {
        if (callback == null || closed) return;
        main.post(new Runnable() {
            @Override
            public void run() {
                if (!closed) callback.onDone(ok, code, msg);
            }
        });
    }

    private void postText(final TextCallback callback, final boolean ok, final String text) {
        if (callback == null || closed) return;
        main.post(new Runnable() {
            @Override
            public void run() {
                if (!closed) callback.onText(ok, text);
            }
        });
    }

    private void postFiles(final FilesCallback callback, final List<SharedFile> files) {
        if (callback == null || closed) return;
        main.post(new Runnable() {
            @Override
            public void run() {
                if (!closed) callback.onFiles(files);
            }
        });
    }

    void shutdown() {
        closed = true;
        executor.shutdownNow();
        transferExecutor.shutdownNow();
    }

    private void post(final Callback callback, final Status status) {
        if (callback == null || closed) return;
        main.post(new Runnable() {
            @Override
            public void run() {
                if (!closed) callback.onStatus(status);
            }
        });
    }

    private static String endpoint(String host, int port, String path) {
        String h = host.indexOf(':') >= 0 && !host.startsWith("[") ? "[" + host + "]" : host;
        return "http://" + h + ":" + port + path;
    }

    private Status request(String method, String urlString, String body) {
        HttpURLConnection conn = null;
        try {
            URL url = new URL(urlString);
            conn = (HttpURLConnection) url.openConnection();
            conn.setRequestMethod(method);
            conn.setConnectTimeout(2500);
            conn.setReadTimeout(3500);
            conn.setUseCaches(false);
            attachAuth(conn);

            if (body != null) {
                byte[] bytes = body.getBytes(UTF8);
                conn.setDoOutput(true);
                conn.setRequestProperty("Content-Type", "application/json; charset=utf-8");
                conn.setFixedLengthStreamingMode(bytes.length);
                OutputStream out = conn.getOutputStream();
                out.write(bytes);
                out.flush();
                out.close();
            }

            int code = conn.getResponseCode();
            if (code != 200) return Status.error(code);
            InputStream in = conn.getInputStream();
            ByteArrayOutputStream buf = new ByteArrayOutputStream();
            byte[] chunk = new byte[1024];
            int n;
            while ((n = in.read(chunk)) > 0) buf.write(chunk, 0, n);
            in.close();

            JSONObject o = new JSONObject(new String(buf.toByteArray(), UTF8));
            return new Status(
                    true,
                    200,
                    o.optBoolean("screen", false),
                    o.optBoolean("sound", false),
                    o.optInt("clients", 0),
                    o.optDouble("fps", 0),
                    o.optDouble("kbPerSecond", 0),
                    o.optBoolean("tabletScreen", false),
                    o.optBoolean("tabletMic", false),
                    o.optDouble("tabletFps", 0),
                    o.optDouble("micLevel", 0),
                    o.optString("hostName", ""),
                    o.optInt("screenHeight", 720),
                    o.optString("micRoute", "off"),
                    o.isNull("micDevice") ? "" : o.optString("micDevice", ""),
                    o.optBoolean("micHasCable", false),
                    o.optString("sourceId", "monitor:0"),
                    o.optString("sourceLabel", "Primary screen"),
                    o.optString("quality", "balanced"),
                    o.optInt("effectiveQuality", 86),
                    o.optBoolean("adaptiveQuality", true),
                    o.optDouble("latencyMs", 0),
                    o.optBoolean("inputEnabled", true),
                    o.optBoolean("pinRequired", false),
                    o.optInt("fileCount", 0),
                    o.optInt("cpuPct", 0),
                    o.optInt("ramPct", 0),
                    o.optDouble("ramUsedGb", 0),
                    o.optDouble("ramTotalGb", 0),
                    o.optInt("batteryPct", -1),
                    o.optBoolean("onAc", true),
                    o.optInt("pcVol", -1),
                    o.optBoolean("pcMuted", false));
        } catch (Exception ignored) {
            return Status.offline();
        } finally {
            if (conn != null) conn.disconnect();
        }
    }
}
