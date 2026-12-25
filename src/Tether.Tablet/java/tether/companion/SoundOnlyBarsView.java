package tether.companion;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.RectF;
import android.os.Build;
import android.view.View;
import android.view.animation.LinearInterpolator;

/**
 * Tether's iconic 7-bar Projection Rose sound visualizer from Desktop's
 * BuildSoundOnlyView() and PlayerPage's #quiet equalizer. Animates smoothly
 * while visible and falls back to the iconic static silhouette when system
 * animations are disabled.
 */
final class SoundOnlyBarsView extends View {
    private static final float[] BASE_FRACTIONS = {0.32f, 0.59f, 0.91f, 0.70f, 1.00f, 0.50f, 0.77f};
    private static final float[] PHASES = {0.0f, 0.9f, 2.1f, 1.4f, 0.5f, 2.6f, 1.8f};

    private final Paint barPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF rect = new RectF();
    private ValueAnimator animator;
    private float phase;
    private int barColor = 0xFFD2688C;

    SoundOnlyBarsView(Context context) {
        super(context);
        barPaint.setColor(barColor);
    }

    void setBarColor(int color) {
        this.barColor = color;
        barPaint.setColor(color);
        invalidate();
    }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        float d = getResources().getDisplayMetrics().density;
        int w = Math.round((7 * 6 + 6 * 8) * d);
        int h = Math.round(46 * d);
        setMeasuredDimension(w, h);
    }

    @Override
    protected void onVisibilityChanged(View changedView, int visibility) {
        super.onVisibilityChanged(changedView, visibility);
        syncAnimation(visibility == VISIBLE && isAttachedToWindow());
    }

    @Override
    protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        syncAnimation(getVisibility() == VISIBLE);
    }

    @Override
    protected void onDetachedFromWindow() {
        syncAnimation(false);
        super.onDetachedFromWindow();
    }

    private void syncAnimation(boolean active) {
        boolean animEnabled = Build.VERSION.SDK_INT < 26 || ValueAnimator.areAnimatorsEnabled();
        if (!active || !animEnabled) {
            if (animator != null) {
                animator.cancel();
                animator = null;
            }
            return;
        }
        if (animator != null && animator.isRunning()) return;
        animator = ValueAnimator.ofFloat(0f, (float) (Math.PI * 2.0));
        animator.setDuration(1900);
        animator.setRepeatCount(ValueAnimator.INFINITE);
        animator.setInterpolator(new LinearInterpolator());
        animator.addUpdateListener(new ValueAnimator.AnimatorUpdateListener() {
            @Override
            public void onAnimationUpdate(ValueAnimator animation) {
                phase = (Float) animation.getAnimatedValue();
                invalidate();
            }
        });
        animator.start();
    }

    @Override
    protected void onDraw(Canvas canvas) {
        int w = getWidth();
        int h = getHeight();
        if (w <= 0 || h <= 0) return;

        float d = getResources().getDisplayMetrics().density;
        float barW = 6f * d;
        float gap = 8f * d;
        float radius = 3f * d;
        float totalW = BASE_FRACTIONS.length * barW + (BASE_FRACTIONS.length - 1) * gap;
        float startX = (w - totalW) * 0.5f;
        boolean moving = animator != null && animator.isRunning();

        for (int i = 0; i < BASE_FRACTIONS.length; i++) {
            float frac = BASE_FRACTIONS[i];
            if (moving) {
                float wave = (float) Math.sin(phase + PHASES[i]);
                frac = Math.max(0.22f, Math.min(1f, frac * (0.72f + 0.28f * wave)));
            }
            float barH = Math.max(barW, h * frac);
            float left = startX + i * (barW + gap);
            rect.set(left, h - barH, left + barW, h);
            canvas.drawRoundRect(rect, radius, radius, barPaint);
        }
    }
}
