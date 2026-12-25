package tether.companion;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.RadialGradient;
import android.graphics.Shader;
import android.view.View;

/**
 * Restrained "Projection Booth at Dusk" ambient ground matching MainWindow.xaml:
 * diagonal ink/porcelain fill with subtle rose (top-left), mint (far bottom-right)
 * and violet (upper-right) light leaks that stay quiet behind the glass cards.
 */
final class TetherBackdropView extends View {
    private final Paint basePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint rosePaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint mintPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint violetPaint = new Paint(Paint.ANTI_ALIAS_FLAG);

    private TetherPalette palette = TetherPalette.DARK;

    TetherBackdropView(Context context) {
        super(context);
    }

    void setPalette(TetherPalette palette) {
        this.palette = palette;
        rebuildShaders(getWidth(), getHeight());
        invalidate();
    }

    @Override
    protected void onSizeChanged(int w, int h, int oldw, int oldh) {
        super.onSizeChanged(w, h, oldw, oldh);
        rebuildShaders(w, h);
    }

    private void rebuildShaders(int w, int h) {
        if (w <= 0 || h <= 0) return;
        TetherPalette p = palette;

        basePaint.setShader(new LinearGradient(
                0, 0, w * 0.75f, h,
                new int[]{p.windowStart, p.windowMid, p.windowEnd},
                new float[]{0f, 0.55f, 1f},
                Shader.TileMode.CLAMP));

        float maxSide = Math.max(w, h);
        float roseRadius = maxSide * 0.36f;
        rosePaint.setShader(new RadialGradient(
                w * 0.12f, h * 0.04f, roseRadius,
                new int[]{p.glowRoseCenter, p.glowRoseMid, 0x00A83C64},
                new float[]{0f, 0.48f, 1f},
                Shader.TileMode.CLAMP));

        float mintRadius = maxSide * 0.34f;
        mintPaint.setShader(new RadialGradient(
                w * 0.96f, h * 0.98f, mintRadius,
                new int[]{p.glowMintCenter, p.glowMintMid, 0x002E9E86},
                new float[]{0f, 0.50f, 1f},
                Shader.TileMode.CLAMP));

        float violetRadius = maxSide * 0.28f;
        violetPaint.setShader(new RadialGradient(
                w * 0.92f, h * 0.16f, violetRadius,
                new int[]{p.glowVioletCenter, 0x006A5FB8},
                new float[]{0f, 1f},
                Shader.TileMode.CLAMP));
    }

    @Override
    protected void onDraw(Canvas canvas) {
        int w = getWidth();
        int h = getHeight();
        if (w <= 0 || h <= 0) return;

        canvas.drawRect(0, 0, w, h, basePaint);
        canvas.drawRect(0, 0, w, h, rosePaint);
        canvas.drawRect(0, 0, w, h, mintPaint);
        canvas.drawRect(0, 0, w, h, violetPaint);
    }
}
