package tether.companion;

import android.animation.ValueAnimator;
import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.RectF;
import android.view.View;
import android.view.animation.DecelerateInterpolator;

/**
 * Custom pill toggle switch matching TetherSwitch in TetherTokens.xaml:
 * 44dp x 26dp pill track (rose when on, neutral track when off) and 20dp smooth thumb.
 */
final class TetherSwitchView extends View {
    interface OnCheckedChangeListener {
        void onCheckedChanged(TetherSwitchView view, boolean checked);
    }

    private final Paint trackPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint thumbPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint shadowPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF trackRect = new RectF();

    private TetherPalette palette = TetherPalette.DARK;
    private boolean checked;
    private float thumbPos;
    private ValueAnimator animator;
    private OnCheckedChangeListener listener;

    TetherSwitchView(Context context) {
        super(context);
        setClickable(true);
        setFocusable(false);
        shadowPaint.setColor(0x36000000);
        setOnClickListener(new OnClickListener() {
            @Override
            public void onClick(View v) {
                if (!isEnabled()) return;
                setChecked(!checked, true);
            }
        });
    }

    void setPalette(TetherPalette palette) {
        this.palette = palette;
        invalidate();
    }

    void setOnCheckedChangeListener(OnCheckedChangeListener listener) {
        this.listener = listener;
    }

    boolean isChecked() {
        return checked;
    }

    void setChecked(boolean value, boolean notify) {
        if (this.checked == value) return;
        this.checked = value;
        animateThumb(value ? 1f : 0f, notify);
        if (notify && listener != null) listener.onCheckedChanged(this, checked);
    }

    private void animateThumb(float target, boolean smooth) {
        if (animator != null) {
            animator.cancel();
            animator = null;
        }
        if (!smooth) {
            thumbPos = target;
            invalidate();
            return;
        }
        animator = ValueAnimator.ofFloat(thumbPos, target);
        animator.setDuration(140);
        animator.setInterpolator(new DecelerateInterpolator());
        animator.addUpdateListener(new ValueAnimator.AnimatorUpdateListener() {
            @Override
            public void onAnimationUpdate(ValueAnimator animation) {
                thumbPos = (Float) animation.getAnimatedValue();
                invalidate();
            }
        });
        animator.start();
    }

    @Override
    protected void onMeasure(int widthMeasureSpec, int heightMeasureSpec) {
        float d = getResources().getDisplayMetrics().density;
        setMeasuredDimension(Math.round(44 * d), Math.round(26 * d));
    }

    @Override
    protected void onDraw(Canvas canvas) {
        float w = getWidth();
        float h = getHeight();
        if (w <= 0 || h <= 0) return;

        float alpha = isEnabled() ? 1f : 0.40f;
        float radius = h * 0.5f;
        trackRect.set(0, 0, w, h);

        trackPaint.setColor(blendColor(palette.trackBg, palette.accent, thumbPos));
        trackPaint.setAlpha(Math.round(trackPaint.getAlpha() * alpha));
        canvas.drawRoundRect(trackRect, radius, radius, trackPaint);

        float margin = h * (3f / 26f);
        float thumbRadius = (h - margin * 2f) * 0.5f;
        float leftCx = margin + thumbRadius;
        float rightCx = w - margin - thumbRadius;
        float cx = leftCx + (rightCx - leftCx) * thumbPos;
        float cy = h * 0.5f;

        canvas.drawCircle(cx, cy + margin * 0.45f, thumbRadius, shadowPaint);
        thumbPaint.setColor(palette.switchThumb);
        thumbPaint.setAlpha(Math.round(255 * alpha));
        canvas.drawCircle(cx, cy, thumbRadius, thumbPaint);
    }

    private static int blendColor(int from, int to, float t) {
        if (t <= 0f) return from;
        if (t >= 1f) return to;
        int a1 = (from >>> 24) & 0xFF, r1 = (from >>> 16) & 0xFF, g1 = (from >>> 8) & 0xFF, b1 = from & 0xFF;
        int a2 = (to >>> 24) & 0xFF, r2 = (to >>> 16) & 0xFF, g2 = (to >>> 8) & 0xFF, b2 = to & 0xFF;
        int a = Math.round(a1 + (a2 - a1) * t);
        int r = Math.round(r1 + (r2 - r1) * t);
        int g = Math.round(g1 + (g2 - g1) * t);
        int b = Math.round(b1 + (b2 - b1) * t);
        return (a << 24) | (r << 16) | (g << 8) | b;
    }
}
