package tether.companion;

import android.graphics.Canvas;
import android.graphics.ColorFilter;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.graphics.RectF;
import android.graphics.drawable.Drawable;

/**
 * Crisp 24x24 line-geometry icons matching Desktop's Lucide set in Icons.xaml:
 * 2px stroke, round caps and joins, inheriting any theme colour cleanly.
 */
final class TetherIcons {
    static final int SUN = 1;
    static final int MOON = 2;
    static final int MONITOR = 3;
    static final int EYE = 4;
    static final int WIFI = 5;
    static final int ACTIVITY = 6;
    static final int MIC = 7;
    static final int SCAN = 8;
    static final int COPY = 9;
    static final int REFRESH = 10;
    static final int ARROW_UP = 11;
    static final int FULLSCREEN = 12;
    static final int TABLET = 13;
    static final int PLAY = 14;
    static final int PREV = 15;
    static final int NEXT = 16;
    static final int VOL_UP = 17;
    static final int VOL_DOWN = 18;
    static final int VOL_MUTE = 19;
    static final int CLIP_PULL = 20;
    static final int CLIP_PUSH = 21;
    static final int CAMERA = 22;
    static final int UPLOAD = 23;
    static final int FILES = 24;
    static final int WINDOW = 25;
    static final int LOCK = 26;
    static final int SLEEP = 27;
    static final int LINK_OPEN = 28;
    static final int ZAP = 29;
    static final int SPARKLES = 30;
    static final int DESKTOP = 31;
    static final int PIN = 32;
    static final int CPU = 33;

    private TetherIcons() {
    }

    static Drawable icon(int kind, int color, int sizePx) {
        return new IconDrawable(kind, color, sizePx);
    }

    private static final class IconDrawable extends Drawable {
        private final int kind;
        private final int sizePx;
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);

        IconDrawable(int kind, int color, int sizePx) {
            this.kind = kind;
            this.sizePx = sizePx;
            paint.setColor(color);
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeCap(Paint.Cap.ROUND);
            paint.setStrokeJoin(Paint.Join.ROUND);
        }

        @Override
        public int getIntrinsicWidth() {
            return sizePx;
        }

        @Override
        public int getIntrinsicHeight() {
            return sizePx;
        }

        @Override
        public void draw(Canvas c) {
            Rect b = getBounds();
            float w = b.width() > 0 ? b.width() : sizePx;
            float h = b.height() > 0 ? b.height() : sizePx;
            float s = Math.min(w, h) / 24f;
            float ox = b.left + (w - 24f * s) * 0.5f;
            float oy = b.top + (h - 24f * s) * 0.5f;

            c.save();
            c.translate(ox, oy);
            c.scale(s, s);
            paint.setStrokeWidth(2.0f);

            switch (kind) {
                case SUN:
                    c.drawCircle(12, 12, 4, paint);
                    c.drawLine(12, 2.5f, 12, 4.5f, paint);
                    c.drawLine(12, 19.5f, 12, 21.5f, paint);
                    c.drawLine(2.5f, 12, 4.5f, 12, paint);
                    c.drawLine(19.5f, 12, 21.5f, 12, paint);
                    c.drawLine(5.2f, 5.2f, 6.7f, 6.7f, paint);
                    c.drawLine(17.3f, 17.3f, 18.8f, 18.8f, paint);
                    c.drawLine(18.8f, 5.2f, 17.3f, 6.7f, paint);
                    c.drawLine(6.7f, 17.3f, 5.2f, 18.8f, paint);
                    break;

                case MOON: {
                    Path p = new Path();
                    p.moveTo(20.5f, 13.0f);
                    p.cubicTo(19.2f, 17.6f, 14.9f, 21f, 10f, 21f);
                    p.cubicTo(4.9f, 21f, 2f, 16.5f, 3.2f, 11.4f);
                    p.cubicTo(4.1f, 7.2f, 7.6f, 3.8f, 12f, 3.1f);
                    p.cubicTo(10.4f, 6.2f, 10.9f, 10.1f, 13.4f, 12.6f);
                    p.cubicTo(15.4f, 14.5f, 18.1f, 14.6f, 20.5f, 13.0f);
                    p.close();
                    c.drawPath(p, paint);
                    break;
                }

                case MONITOR:
                    c.drawRoundRect(new RectF(2.5f, 3.5f, 21.5f, 16.5f), 2, 2, paint);
                    c.drawLine(8, 20.5f, 16, 20.5f, paint);
                    c.drawLine(12, 16.5f, 12, 20.5f, paint);
                    break;

                case EYE: {
                    Path p = new Path();
                    p.moveTo(2.2f, 12f);
                    p.cubicTo(5.2f, 6.2f, 18.8f, 6.2f, 21.8f, 12f);
                    p.cubicTo(18.8f, 17.8f, 5.2f, 17.8f, 2.2f, 12f);
                    p.close();
                    c.drawPath(p, paint);
                    c.drawCircle(12, 12, 3, paint);
                    break;
                }

                case WIFI:
                    c.drawArc(new RectF(2.5f, 6.5f, 21.5f, 25.5f), 225, 90, false, paint);
                    c.drawArc(new RectF(6f, 10.5f, 18f, 22.5f), 225, 90, false, paint);
                    c.drawArc(new RectF(9.5f, 14.5f, 14.5f, 19.5f), 225, 90, false, paint);
                    c.drawPoint(12, 19.5f, paint);
                    break;

                case ACTIVITY: {
                    Path p = new Path();
                    p.moveTo(2.5f, 12f);
                    p.lineTo(6.5f, 12f);
                    p.lineTo(9.2f, 4f);
                    p.lineTo(14.8f, 20f);
                    p.lineTo(17.5f, 12f);
                    p.lineTo(21.5f, 12f);
                    c.drawPath(p, paint);
                    break;
                }

                case MIC:
                    c.drawRoundRect(new RectF(9f, 2.5f, 15f, 13.5f), 3, 3, paint);
                    c.drawArc(new RectF(5.5f, 6.5f, 18.5f, 17.5f), 0, 180, false, paint);
                    c.drawLine(12, 17.5f, 12, 21.5f, paint);
                    c.drawLine(8.5f, 21.5f, 15.5f, 21.5f, paint);
                    break;

                case SCAN:
                    // Four corner brackets + centre bar
                    c.drawLine(3.5f, 8, 3.5f, 4.5f, paint);
                    c.drawLine(3.5f, 4.5f, 8, 4.5f, paint);
                    c.drawLine(16, 4.5f, 20.5f, 4.5f, paint);
                    c.drawLine(20.5f, 4.5f, 20.5f, 8, paint);
                    c.drawLine(3.5f, 16, 3.5f, 19.5f, paint);
                    c.drawLine(3.5f, 19.5f, 8, 19.5f, paint);
                    c.drawLine(16, 19.5f, 20.5f, 19.5f, paint);
                    c.drawLine(20.5f, 19.5f, 20.5f, 16, paint);
                    c.drawLine(6.5f, 12, 17.5f, 12, paint);
                    break;

                case COPY:
                    c.drawRoundRect(new RectF(9, 9, 20, 20), 2, 2, paint);
                    c.drawLine(6, 15, 5, 15, paint);
                    c.drawRoundRect(new RectF(4, 4, 15, 15), 2, 2, paint);
                    break;

                case REFRESH: {
                    c.drawArc(new RectF(4, 4, 20, 20), -45, 270, false, paint);
                    c.drawLine(19.5f, 4.5f, 19.5f, 9.5f, paint);
                    c.drawLine(19.5f, 9.5f, 14.5f, 9.5f, paint);
                    break;
                }

                case ARROW_UP:
                    c.drawLine(12, 19, 12, 5, paint);
                    c.drawLine(6, 11, 12, 5, paint);
                    c.drawLine(18, 11, 12, 5, paint);
                    break;

                case FULLSCREEN:
                    c.drawRoundRect(new RectF(4, 4, 20, 20), 2.5f, 2.5f, paint);
                    break;

                case TABLET:
                    c.drawRoundRect(new RectF(4.5f, 2.5f, 19.5f, 21.5f), 2.5f, 2.5f, paint);
                    c.drawLine(11, 18.5f, 13, 18.5f, paint);
                    break;

                case PLAY: {
                    Path p = new Path();
                    p.moveTo(6.5f, 4.5f);
                    p.lineTo(19.5f, 12f);
                    p.lineTo(6.5f, 19.5f);
                    p.close();
                    c.drawPath(p, paint);
                    break;
                }

                case PREV: {
                    Path p = new Path();
                    p.moveTo(19f, 5f);
                    p.lineTo(10f, 12f);
                    p.lineTo(19f, 19f);
                    p.close();
                    c.drawPath(p, paint);
                    c.drawLine(5.5f, 5f, 5.5f, 19f, paint);
                    break;
                }

                case NEXT: {
                    Path p = new Path();
                    p.moveTo(5f, 5f);
                    p.lineTo(14f, 12f);
                    p.lineTo(5f, 19f);
                    p.close();
                    c.drawPath(p, paint);
                    c.drawLine(18.5f, 5f, 18.5f, 19f, paint);
                    break;
                }

                case VOL_UP:
                case VOL_DOWN:
                case VOL_MUTE: {
                    Path p = new Path();
                    p.moveTo(11f, 5f);
                    p.lineTo(6f, 9f);
                    p.lineTo(2.5f, 9f);
                    p.lineTo(2.5f, 15f);
                    p.lineTo(6f, 15f);
                    p.lineTo(11f, 19f);
                    p.close();
                    c.drawPath(p, paint);
                    if (kind == VOL_UP) {
                        c.drawLine(18f, 9f, 18f, 15f, paint);
                        c.drawLine(15f, 12f, 21f, 12f, paint);
                    } else if (kind == VOL_DOWN) {
                        c.drawLine(15f, 12f, 21f, 12f, paint);
                    } else {
                        c.drawLine(16f, 9f, 21.5f, 15f, paint);
                        c.drawLine(21.5f, 9f, 16f, 15f, paint);
                    }
                    break;
                }

                case CLIP_PULL:
                    c.drawRoundRect(new RectF(5f, 4f, 19f, 21f), 2f, 2f, paint);
                    c.drawRoundRect(new RectF(8.5f, 2f, 15.5f, 6f), 1f, 1f, paint);
                    c.drawLine(12f, 10f, 12f, 17f, paint);
                    c.drawLine(9f, 14f, 12f, 17f, paint);
                    c.drawLine(15f, 14f, 12f, 17f, paint);
                    break;

                case CLIP_PUSH: {
                    Path p = new Path();
                    p.moveTo(21f, 3f);
                    p.lineTo(14.5f, 21f);
                    p.lineTo(11f, 13f);
                    p.lineTo(3f, 9.5f);
                    p.close();
                    c.drawPath(p, paint);
                    c.drawLine(21f, 3f, 11f, 13f, paint);
                    break;
                }

                case CAMERA:
                    c.drawRoundRect(new RectF(2.5f, 6.5f, 21.5f, 19.5f), 2.5f, 2.5f, paint);
                    c.drawLine(8f, 6.5f, 9.5f, 3.8f, paint);
                    c.drawLine(9.5f, 3.8f, 14.5f, 3.8f, paint);
                    c.drawLine(14.5f, 3.8f, 16f, 6.5f, paint);
                    c.drawCircle(12f, 13f, 3.5f, paint);
                    break;

                case UPLOAD:
                    c.drawLine(12f, 15f, 12f, 4f, paint);
                    c.drawLine(7.5f, 8.5f, 12f, 4f, paint);
                    c.drawLine(16.5f, 8.5f, 12f, 4f, paint);
                    c.drawLine(4f, 16f, 4f, 20f, paint);
                    c.drawLine(4f, 20f, 20f, 20f, paint);
                    c.drawLine(20f, 20f, 20f, 16f, paint);
                    break;

                case FILES: {
                    Path p = new Path();
                    p.moveTo(3f, 6.5f);
                    p.lineTo(9f, 6.5f);
                    p.lineTo(11f, 9f);
                    p.lineTo(21f, 9f);
                    p.lineTo(21f, 19.5f);
                    p.lineTo(3f, 19.5f);
                    p.close();
                    c.drawPath(p, paint);
                    break;
                }

                case WINDOW:
                    c.drawRoundRect(new RectF(3f, 3.5f, 11f, 11f), 1.5f, 1.5f, paint);
                    c.drawRoundRect(new RectF(13f, 3.5f, 21f, 11f), 1.5f, 1.5f, paint);
                    c.drawRoundRect(new RectF(3f, 13f, 11f, 20.5f), 1.5f, 1.5f, paint);
                    c.drawRoundRect(new RectF(13f, 13f, 21f, 20.5f), 1.5f, 1.5f, paint);
                    break;

                case LOCK:
                    c.drawRoundRect(new RectF(4.5f, 11f, 19.5f, 21f), 2f, 2f, paint);
                    c.drawArc(new RectF(7.5f, 3.5f, 16.5f, 12.5f), 180, 180, false, paint);
                    c.drawLine(7.5f, 8f, 7.5f, 11f, paint);
                    c.drawLine(16.5f, 8f, 16.5f, 11f, paint);
                    break;

                case SLEEP:
                    c.drawArc(new RectF(4f, 4.5f, 20f, 20.5f), -50, 280, false, paint);
                    c.drawLine(12f, 2.5f, 12f, 12f, paint);
                    break;

                case LINK_OPEN:
                    c.drawLine(14f, 4f, 20f, 4f, paint);
                    c.drawLine(20f, 4f, 20f, 10f, paint);
                    c.drawLine(10.5f, 13.5f, 20f, 4f, paint);
                    c.drawLine(10.5f, 6f, 5f, 6f, paint);
                    c.drawLine(5f, 6f, 5f, 19f, paint);
                    c.drawLine(5f, 19f, 18f, 19f, paint);
                    c.drawLine(18f, 19f, 18f, 13.5f, paint);
                    break;

                case ZAP: {
                    Path p = new Path();
                    p.moveTo(13f, 2.5f);
                    p.lineTo(4.5f, 13.5f);
                    p.lineTo(12f, 13.5f);
                    p.lineTo(11f, 21.5f);
                    p.lineTo(19.5f, 10.5f);
                    p.lineTo(12f, 10.5f);
                    p.close();
                    c.drawPath(p, paint);
                    break;
                }

                case SPARKLES: {
                    Path p = new Path();
                    p.moveTo(12f, 3f);
                    p.lineTo(14.2f, 9.8f);
                    p.lineTo(21f, 12f);
                    p.lineTo(14.2f, 14.2f);
                    p.lineTo(12f, 21f);
                    p.lineTo(9.8f, 14.2f);
                    p.lineTo(3f, 12f);
                    p.lineTo(9.8f, 9.8f);
                    p.close();
                    c.drawPath(p, paint);
                    break;
                }

                case DESKTOP:
                    c.drawRoundRect(new RectF(2.5f, 4f, 21.5f, 17f), 2f, 2f, paint);
                    c.drawLine(8f, 20.5f, 16f, 20.5f, paint);
                    c.drawLine(6f, 13f, 18f, 13f, paint);
                    break;

                case PIN:
                    c.drawCircle(9f, 12f, 4.5f, paint);
                    c.drawLine(13.5f, 12f, 21f, 12f, paint);
                    c.drawLine(18f, 12f, 18f, 15.5f, paint);
                    c.drawLine(20.5f, 12f, 20.5f, 15.5f, paint);
                    break;

                case CPU:
                    c.drawRoundRect(new RectF(6.5f, 6.5f, 17.5f, 17.5f), 2f, 2f, paint);
                    c.drawLine(9.5f, 3f, 9.5f, 6.5f, paint);
                    c.drawLine(14.5f, 3f, 14.5f, 6.5f, paint);
                    c.drawLine(9.5f, 17.5f, 9.5f, 21f, paint);
                    c.drawLine(14.5f, 17.5f, 14.5f, 21f, paint);
                    c.drawLine(3f, 9.5f, 6.5f, 9.5f, paint);
                    c.drawLine(3f, 14.5f, 6.5f, 14.5f, paint);
                    c.drawLine(17.5f, 9.5f, 21f, 9.5f, paint);
                    c.drawLine(17.5f, 14.5f, 21f, 14.5f, paint);
                    break;
            }

            c.restore();
        }

        @Override
        public void setAlpha(int alpha) {
            paint.setAlpha(alpha);
        }

        @Override
        public void setColorFilter(ColorFilter colorFilter) {
            paint.setColorFilter(colorFilter);
        }

        @Override
        public int getOpacity() {
            return PixelFormat.TRANSLUCENT;
        }
    }
}
