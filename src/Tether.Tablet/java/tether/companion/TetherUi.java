package tether.companion;

import android.content.Context;
import android.graphics.Outline;
import android.graphics.drawable.Drawable;
import android.graphics.drawable.GradientDrawable;
import android.graphics.drawable.StateListDrawable;
import android.os.Build;
import android.view.MotionEvent;
import android.view.View;
import android.view.ViewOutlineProvider;
import android.view.animation.DecelerateInterpolator;
import android.view.animation.OvershootInterpolator;

/**
 * Shared shape, gradient, and clipping factories matching DESIGN.md:
 * 22dp glass cards, 18dp smoked sheets, 12dp rose diagonal primary buttons,
 * 10dp glass fields, 14dp segmented tracks — zero decorative outlines.
 */
final class TetherUi {
    private TetherUi() {
    }

    static int dp(Context context, float value) {
        return Math.round(value * context.getResources().getDisplayMetrics().density);
    }

    static Drawable cardBg(Context context, TetherPalette p) {
        GradientDrawable d = new GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                new int[]{p.glassStart, p.glassMid, p.glassEnd});
        d.setCornerRadius(dp(context, 22));
        return d;
    }

    static Drawable stageBg(Context context, TetherPalette p) {
        GradientDrawable d = new GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                new int[]{p.stageStart, p.stageEnd});
        d.setCornerRadius(dp(context, 22));
        return d;
    }

    static Drawable sheetBg(Context context, TetherPalette p, float radiusDp) {
        GradientDrawable d = new GradientDrawable(
                GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{p.sheetStart, p.sheetEnd});
        d.setCornerRadius(dp(context, radiusDp));
        return d;
    }

    static Drawable sheetOverImageBg(Context context, TetherPalette p, float radiusDp) {
        GradientDrawable d = new GradientDrawable(
                GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{p.sheetOverImageStart, p.sheetOverImageEnd});
        d.setCornerRadius(dp(context, radiusDp));
        return d;
    }

    static Drawable imageBottomScrim() {
        return new GradientDrawable(
                GradientDrawable.Orientation.TOP_BOTTOM,
                new int[]{0x00080A10, 0x99080A10, 0xEB080A10});
    }

    static Drawable solidRound(Context context, int color, float radiusDp) {
        GradientDrawable d = new GradientDrawable();
        d.setColor(color);
        d.setCornerRadius(dp(context, radiusDp));
        return d;
    }

    static Drawable primaryButtonBg(Context context, TetherPalette p) {
        GradientDrawable normal = new GradientDrawable(
                GradientDrawable.Orientation.TL_BR,
                new int[]{p.primaryTop, p.primaryMid, p.primaryBottom});
        normal.setCornerRadius(dp(context, 12));

        GradientDrawable pressed = new GradientDrawable();
        pressed.setColor(p.primaryPressed);
        pressed.setCornerRadius(dp(context, 12));

        StateListDrawable states = new StateListDrawable();
        states.addState(new int[]{android.R.attr.state_pressed}, pressed);
        states.addState(new int[]{}, normal);
        return states;
    }

    static Drawable glassButtonBg(Context context, TetherPalette p, float radiusDp) {
        GradientDrawable normal = new GradientDrawable();
        normal.setColor(p.buttonFill);
        normal.setCornerRadius(dp(context, radiusDp));

        GradientDrawable pressed = new GradientDrawable();
        pressed.setColor(p.buttonPressed);
        pressed.setCornerRadius(dp(context, radiusDp));

        StateListDrawable states = new StateListDrawable();
        states.addState(new int[]{android.R.attr.state_pressed}, pressed);
        states.addState(new int[]{}, normal);
        return states;
    }

    static Drawable fieldBg(Context context, TetherPalette p) {
        GradientDrawable normal = new GradientDrawable();
        normal.setColor(p.inputBg);
        normal.setCornerRadius(dp(context, 10));

        GradientDrawable focused = new GradientDrawable();
        focused.setColor(p.inputFocused);
        focused.setCornerRadius(dp(context, 10));

        StateListDrawable states = new StateListDrawable();
        states.addState(new int[]{android.R.attr.state_focused}, focused);
        states.addState(new int[]{}, normal);
        return states;
    }

    static void clipRounded(final View view, final Context context, final float radiusDp) {
        if (Build.VERSION.SDK_INT >= 21) {
            final float r = dp(context, radiusDp);
            view.setOutlineProvider(new ViewOutlineProvider() {
                @Override
                public void getOutline(View v, Outline outline) {
                    outline.setRoundRect(0, 0, v.getWidth(), v.getHeight(), r);
                }
            });
            view.setClipToOutline(true);
        }
    }

    static void setElevation(View view, Context context, float dpVal) {
        if (Build.VERSION.SDK_INT >= 21) {
            view.setElevation(dp(context, dpVal));
        }
    }

    /**
     * Tactile spring press micro-motion + haptic + studio sound cue for any
     * interactive button or tab without interfering with click listeners.
     */
    static void attachSpringPress(final View target, final TetherSounds sounds, final int cue) {
        if (target == null) return;
        target.setOnTouchListener(new View.OnTouchListener() {
            @Override
            public boolean onTouch(View v, MotionEvent ev) {
                int act = ev.getActionMasked();
                if (act == MotionEvent.ACTION_DOWN) {
                    v.animate().cancel();
                    v.animate()
                            .scaleX(0.94f)
                            .scaleY(0.94f)
                            .setDuration(75)
                            .setInterpolator(new DecelerateInterpolator())
                            .start();
                    if (sounds != null) {
                        sounds.haptic(v, false);
                        sounds.play(cue);
                    }
                } else if (act == MotionEvent.ACTION_UP || act == MotionEvent.ACTION_CANCEL) {
                    v.animate().cancel();
                    v.animate()
                            .scaleX(1.0f)
                            .scaleY(1.0f)
                            .setDuration(190)
                            .setInterpolator(new OvershootInterpolator(1.7f))
                            .start();
                }
                return false;
            }
        });
    }
}
