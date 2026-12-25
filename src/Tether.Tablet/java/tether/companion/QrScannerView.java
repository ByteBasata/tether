package tether.companion;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Rect;
import android.hardware.Camera;
import android.os.Handler;
import android.os.Looper;
import android.util.Log;
import android.view.Gravity;
import android.view.Surface;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.ViewGroup;
import android.view.WindowManager;
import android.widget.FrameLayout;
import android.widget.TextView;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.BinaryBitmap;
import com.google.zxing.DecodeHintType;
import com.google.zxing.MultiFormatReader;
import com.google.zxing.PlanarYUVLuminanceSource;
import com.google.zxing.Result;
import com.google.zxing.common.HybridBinarizer;

import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.concurrent.ConcurrentHashMap;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.atomic.AtomicBoolean;

/**
 * The camera view that reads the code the PC shows.
 *
 * <p>One preview surface, one frame box and one decoder thread. Only the
 * square in the middle of the screen is decoded, so a code has to sit inside
 * the frame and the rest of the room is ignored. The camera is released as
 * soon as the view goes away, so the tablet never keeps a lens open behind the
 * screen.</p>
 */
final class QrScannerView extends FrameLayout implements SurfaceHolder.Callback, Camera.PreviewCallback {
    private static final String TAG = "TetherScan";

    /** Called once with the text of the first code that was read. */
    interface Callback {
        void onCode(String text);
        void onCancel();
    }

    /** Decode every second frame: enough for a steady hand, light on the CPU. */
    private static final int DECODE_EVERY = 2;

    /** The share of the short side of the screen the frame takes. */
    private static final float FRAME_SHARE = 0.62f;

    private final SurfaceView preview;
    private final FrameOverlay overlay;
    private final TextView hint;
    private final Callback callback;
    private final MultiFormatReader reader = new MultiFormatReader();
    private final ExecutorService decoder = Executors.newSingleThreadExecutor();
    private final AtomicBoolean decoding = new AtomicBoolean(false);
    private final AtomicBoolean finished = new AtomicBoolean(false);
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Rect scanBox = new Rect();

    private Camera camera;
    private int frames;
    private boolean paused;
    private int previewRotation = 90;
    private int previewWidth;
    private int previewHeight;
    private byte[] upright;

    QrScannerView(Context context, Callback callback) {
        super(context);
        this.callback = callback;
        setBackgroundColor(Color.BLACK);

        preview = new SurfaceView(context);
        addView(preview, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        // The frame sits above the preview and below the two texts, so the
        // dimmed room never covers the hint or the cancel action.
        overlay = new FrameOverlay(context);
        overlay.setClickable(false);
        addView(overlay, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.MATCH_PARENT));

        hint = new TextView(context);
        hint.setText(R.string.scan_hint);
        hint.setTextColor(Color.WHITE);
        hint.setTextSize(13);
        hint.setGravity(Gravity.CENTER);
        hint.setShadowLayer(4, 0, 1, Color.BLACK);
        addView(hint, new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.MATCH_PARENT, ViewGroup.LayoutParams.WRAP_CONTENT));

        TextView cancel = new TextView(context);
        cancel.setText(R.string.scan_cancel);
        cancel.setTextColor(Color.WHITE);
        cancel.setTextSize(13);
        cancel.setGravity(Gravity.CENTER);
        cancel.setBackgroundResource(R.drawable.top_button);
        cancel.setOnClickListener(new OnClickListener() {
            @Override
            public void onClick(View v) {
                stop();
                callback.onCancel();
            }
        });
        FrameLayout.LayoutParams cancelParams = new FrameLayout.LayoutParams(
                ViewGroup.LayoutParams.WRAP_CONTENT, ViewGroup.LayoutParams.WRAP_CONTENT);
        cancelParams.gravity = Gravity.TOP | Gravity.END;
        cancelParams.topMargin = dp(24);
        cancelParams.rightMargin = dp(24);
        cancel.setPadding(dp(20), dp(12), dp(20), dp(12));
        addView(cancel, cancelParams);

        Map<DecodeHintType, Object> hints = new ConcurrentHashMap<DecodeHintType, Object>();
        hints.put(DecodeHintType.POSSIBLE_FORMATS,
                new ArrayList<BarcodeFormat>(Collections.singletonList(BarcodeFormat.QR_CODE)));
        hints.put(DecodeHintType.TRY_HARDER, Boolean.TRUE);
        hints.put(DecodeHintType.CHARACTER_SET, "UTF-8");
        reader.setHints(hints);

        preview.getHolder().addCallback(this);
    }

    @Override
    protected void onSizeChanged(int width, int height, int oldWidth, int oldHeight) {
        super.onSizeChanged(width, height, oldWidth, oldHeight);

        int side = Math.round(Math.min(width, height) * FRAME_SHARE);
        int left = (width - side) / 2;
        int top = (height - side) / 2 - Math.round(height * 0.04f);
        if (top < dp(40)) top = dp(40);
        if (top + side > height - dp(72)) top = height - dp(72) - side;
        scanBox.set(left, top, left + side, top + side);

        FrameLayout.LayoutParams hintParams = (FrameLayout.LayoutParams) hint.getLayoutParams();
        hintParams.gravity = Gravity.TOP | Gravity.CENTER_HORIZONTAL;
        hintParams.topMargin = scanBox.bottom + dp(18);
        hint.setLayoutParams(hintParams);

        overlay.invalidate();
        updateOrientation();
    }

    /** Matches the camera preview and QR rotation to the current screen angle. */
    void updateOrientation() {
        Camera active = camera;
        if (active == null) return;
        applyDisplayOrientation(active);
    }

    /** Keeps the camera out of the way while the view is hidden. */
    void pause() {
        paused = true;
        stopPreview();
    }

    /** Starts the preview again when the view comes back. */
    void resume() {
        paused = false;
        startPreview();
    }

    // ----- Camera -------------------------------------------------------------

    @Override
    public void surfaceCreated(SurfaceHolder holder) {
        openCamera(holder);
    }

    @Override
    public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        if (camera == null) {
            openCamera(holder);
            return;
        }
        startPreview();
    }

    @Override
    public void surfaceDestroyed(SurfaceHolder holder) {
        stop();
    }

    private void openCamera(SurfaceHolder holder) {
        if (camera != null) return;
        try {
            camera = Camera.open();
        } catch (Exception ex) {
            Log.w(TAG, "The camera could not be opened: " + ex.getMessage());
            main.post(new Runnable() {
                @Override
                public void run() {
                    hint.setText(R.string.scan_unavailable);
                }
            });
            return;
        }

        applyDisplayOrientation(camera);

        try {
            Camera.Parameters parameters = camera.getParameters();
            Camera.Size size = choosePreviewSize(parameters);
            if (size != null) {
                parameters.setPreviewSize(size.width, size.height);
                previewWidth = size.width;
                previewHeight = size.height;
            } else {
                Camera.Size current = parameters.getPreviewSize();
                if (current != null) {
                    previewWidth = current.width;
                    previewHeight = current.height;
                }
            }
            List<String> focus = parameters.getSupportedFocusModes();
            if (focus != null && focus.contains(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE)) {
                parameters.setFocusMode(Camera.Parameters.FOCUS_MODE_CONTINUOUS_PICTURE);
            } else if (focus != null && focus.contains(Camera.Parameters.FOCUS_MODE_AUTO)) {
                parameters.setFocusMode(Camera.Parameters.FOCUS_MODE_AUTO);
            }
            camera.setParameters(parameters);
        } catch (Exception ignored) {
            // The default preview size and focus mode still show the code.
        }

        try {
            camera.setPreviewDisplay(holder);
        } catch (Exception ex) {
            Log.w(TAG, "The preview could not be attached: " + ex.getMessage());
        }

        startPreview();
    }

    private void applyDisplayOrientation(Camera active) {
        try {
            Camera.CameraInfo info = new Camera.CameraInfo();
            Camera.getCameraInfo(0, info);
            WindowManager wm = (WindowManager) getContext().getSystemService(Context.WINDOW_SERVICE);
            int rotation = wm != null && wm.getDefaultDisplay() != null
                    ? wm.getDefaultDisplay().getRotation()
                    : Surface.ROTATION_0;
            int degrees = 0;
            if (rotation == Surface.ROTATION_90) degrees = 90;
            else if (rotation == Surface.ROTATION_180) degrees = 180;
            else if (rotation == Surface.ROTATION_270) degrees = 270;

            int result;
            if (info.facing == Camera.CameraInfo.CAMERA_FACING_FRONT) {
                result = (info.orientation + degrees) % 360;
                result = (360 - result) % 360;
            } else {
                result = (info.orientation - degrees + 360) % 360;
            }
            previewRotation = result;
            active.setDisplayOrientation(result);
        } catch (Exception ignored) {
            // Fall back to the last known orientation.
        }
    }

    /** The sharpest common size, capped so an old tablet keeps its speed. */
    private static Camera.Size choosePreviewSize(Camera.Parameters parameters) {
        List<Camera.Size> sizes = parameters.getSupportedPreviewSizes();
        if (sizes == null) return null;

        Camera.Size best = null;
        long bestScore = Long.MAX_VALUE;
        for (Camera.Size size : sizes) {
            if (size.width < 640 || size.height < 480) continue;
            long pixels = (long) size.width * size.height;
            if (pixels > 1280L * 720L) continue;
            long score = Math.abs(pixels - 1024L * 768L);
            if (score < bestScore) {
                bestScore = score;
                best = size;
            }
        }
        return best;
    }

    private void startPreview() {
        Camera active = camera;
        if (active == null || paused) return;
        try {
            active.setPreviewCallback(this);
            active.startPreview();
        } catch (Exception ex) {
            Log.w(TAG, "The preview did not start: " + ex.getMessage());
        }
    }

    private void stopPreview() {
        Camera active = camera;
        if (active == null) return;
        try {
            active.setPreviewCallback(null);
            active.stopPreview();
        } catch (Exception ignored) {
            // The camera is going away; the release below is enough.
        }
    }

    /** Releases the lens and ends the decoder thread. */
    void stop() {
        stopPreview();
        Camera active = camera;
        camera = null;
        if (active != null) {
            try {
                active.release();
            } catch (Exception ignored) {
                // The system already took the camera back.
            }
        }
        decoder.shutdownNow();
    }

    // ----- Decoding -----------------------------------------------------------

    @Override
    public void onPreviewFrame(byte[] data, Camera source) {
        if (data == null || source == null) return;
        if (finished.get() || paused) return;
        frames++;
        if (frames % DECODE_EVERY != 0) return;
        if (!decoding.compareAndSet(false, true)) return;

        if (previewWidth <= 0 || previewHeight <= 0) {
            try {
                Camera.Size size = source.getParameters().getPreviewSize();
                if (size != null) {
                    previewWidth = size.width;
                    previewHeight = size.height;
                }
            } catch (Exception ignored) {
                decoding.set(false);
                return;
            }
        }
        final int width = previewWidth;
        final int height = previewHeight;
        if (width <= 0 || height <= 0) {
            decoding.set(false);
            return;
        }

        // The camera may reuse the buffer of the next frame while the decoder
        // still reads this one, so the decoder gets its own copy.
        final byte[] frame = new byte[data.length];
        System.arraycopy(data, 0, frame, 0, data.length);

        // Only the square the person sees is decoded. The preview behind it is
        // stretched to the view, so the frame is mapped by the same share of
        // each side instead of by pixels.
        final int viewWidth = getWidth();
        final int viewHeight = getHeight();
        final float leftShare = viewWidth > 0 ? scanBox.left / (float) viewWidth : 0.19f;
        final float topShare = viewHeight > 0 ? scanBox.top / (float) viewHeight : 0.19f;
        final float rightShare = viewWidth > 0 ? scanBox.right / (float) viewWidth : 0.81f;
        final float bottomShare = viewHeight > 0 ? scanBox.bottom / (float) viewHeight : 0.81f;

        try {
            decoder.execute(new Runnable() {
                @Override
                public void run() {
                    try {
                        String text = decode(frame, width, height,
                                leftShare, topShare, rightShare, bottomShare);
                        if (text == null) return;
                        if (!finished.compareAndSet(false, true)) return;
                        main.post(new Runnable() {
                            @Override
                            public void run() {
                                stop();
                            }
                        });
                        final String code = text;
                        main.post(new Runnable() {
                            @Override
                            public void run() {
                                callback.onCode(code);
                            }
                        });
                    } finally {
                        decoding.set(false);
                    }
                }
            });
        } catch (Exception ignored) {
            decoding.set(false);
        }
    }

    /**
     * Turns the camera frame upright, crops the frame box and reads one code.
     * Both quarter turns are tried, because the sensor of a tablet can be
     * mounted either way and the person should never see which one it was.
     */
    private String decode(byte[] frame, int width, int height,
                          float leftShare, float topShare, float rightShare, float bottomShare) {
        String text = decodeTurn(frame, width, height, previewRotation,
                leftShare, topShare, rightShare, bottomShare);
        if (text != null) return text;
        int other = (previewRotation + 180) % 360;
        if (other == previewRotation) return null;
        return decodeTurn(frame, width, height, other,
                leftShare, topShare, rightShare, bottomShare);
    }

    private String decodeTurn(byte[] frame, int width, int height, int rotation,
                              float leftShare, float topShare, float rightShare, float bottomShare) {
        int turned = ((rotation % 360) + 360) % 360;
        int turnedWidth = turned == 90 || turned == 270 ? height : width;
        int turnedHeight = turned == 90 || turned == 270 ? width : height;
        if (upright == null || upright.length != frame.length) upright = new byte[frame.length];
        rotate(frame, width, height, turned, upright);

        int left = Math.round(leftShare * turnedWidth);
        int top = Math.round(topShare * turnedHeight);
        int right = Math.round(rightShare * turnedWidth);
        int bottom = Math.round(bottomShare * turnedHeight);
        left = Math.max(0, Math.min(turnedWidth - 16, left));
        top = Math.max(0, Math.min(turnedHeight - 16, top));
        right = Math.max(left + 16, Math.min(turnedWidth, right));
        bottom = Math.max(top + 16, Math.min(turnedHeight, bottom));

        try {
            PlanarYUVLuminanceSource image = new PlanarYUVLuminanceSource(
                    upright, turnedWidth, turnedHeight,
                    left, top, right - left, bottom - top, false);
            BinaryBitmap bitmap = new BinaryBitmap(new HybridBinarizer(image));
            Result result = reader.decode(bitmap);
            if (result == null) return null;
            String text = result.getText();
            if (text == null) return null;
            text = text.trim();
            return looksLikeTether(text) ? text : null;
        } catch (Exception ignored) {
            // No code in this frame: the next one is decoded.
            return null;
        }
    }

    /** Rotates the Y plane of a camera frame by a quarter, half or no turn. */
    private static void rotate(byte[] source, int width, int height, int rotation, byte[] target) {
        if (rotation == 90) {
            for (int y = 0; y < height; y++) {
                int row = y * width;
                int targetColumn = height - 1 - y;
                for (int x = 0; x < width; x++) {
                    target[x * height + targetColumn] = source[row + x];
                }
            }
        } else if (rotation == 270) {
            for (int y = 0; y < height; y++) {
                int row = y * width;
                for (int x = 0; x < width; x++) {
                    target[(width - 1 - x) * height + y] = source[row + x];
                }
            }
        } else if (rotation == 180) {
            int last = width * height - 1;
            for (int i = 0; i <= last; i++) target[i] = source[last - i];
        } else {
            System.arraycopy(source, 0, target, 0, width * height);
        }
    }

    /** A code is accepted only when it can open a Tether page. */
    private static boolean looksLikeTether(String text) {
        if (text.startsWith("http://") || text.startsWith("https://") || text.startsWith("tether://")) {
            return text.length() > 8;
        }
        return text.matches("^[0-9]{1,3}(\\.[0-9]{1,3}){3}(:[0-9]{1,5})?$");
    }

    private int dp(float value) {
        return Math.round(value * getResources().getDisplayMetrics().density);
    }

    /** Dims the room around the frame and marks its four corners. */
    private final class FrameOverlay extends View {
        private final Paint shade = new Paint();
        private final Paint corner = new Paint();

        @SuppressWarnings("deprecation")
        FrameOverlay(Context context) {
            super(context);
            shade.setColor(0xB3000000);
            corner.setColor(context.getResources().getColor(R.color.accent_text));
            corner.setStyle(Paint.Style.STROKE);
            corner.setStrokeWidth(dp(3));
            corner.setStrokeCap(Paint.Cap.ROUND);
            setWillNotDraw(false);
        }

        @Override
        protected void onDraw(Canvas canvas) {
            if (scanBox.width() <= 0) return;

            canvas.drawRect(0, 0, getWidth(), scanBox.top, shade);
            canvas.drawRect(0, scanBox.bottom, getWidth(), getHeight(), shade);
            canvas.drawRect(0, scanBox.top, scanBox.left, scanBox.bottom, shade);
            canvas.drawRect(scanBox.right, scanBox.top, getWidth(), scanBox.bottom, shade);

            float length = scanBox.width() * 0.18f;
            float inset = dp(2);
            float left = scanBox.left + inset;
            float top = scanBox.top + inset;
            float right = scanBox.right - inset;
            float bottom = scanBox.bottom - inset;

            canvas.drawLine(left, top, left + length, top, corner);
            canvas.drawLine(left, top, left, top + length, corner);
            canvas.drawLine(right - length, top, right, top, corner);
            canvas.drawLine(right, top, right, top + length, corner);
            canvas.drawLine(left, bottom - length, left, bottom, corner);
            canvas.drawLine(left, bottom, left + length, bottom, corner);
            canvas.drawLine(right - length, bottom, right, bottom, corner);
            canvas.drawLine(right, bottom - length, right, bottom, corner);
        }
    }
}
