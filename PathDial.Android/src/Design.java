package io.pathdial.android;

import android.app.Activity;
import android.graphics.*;
import android.graphics.drawable.*;
import android.util.TypedValue;
import android.view.*;
import android.widget.*;
import static android.view.ViewGroup.LayoutParams.*;

abstract class Design extends Activity {
    static final int BG = 0xff0b1019, PANEL = 0xff151e2c, INSET = 0xff1d293a,
            TEXT = 0xfff1f6ff, SUB = 0xff9daec3, MINT = 0xff5ee3bf, LINE = 0xff273344,
            ACTIVE = 0xff13302f, WARN = 0xffffaf89, FAINT = 0xff69829d;
    int dp(float n) { return Math.round(n * getResources().getDisplayMetrics().density); }
    void pad(View v, int h, int y) { v.setPadding(dp(h), dp(y), dp(h), dp(y)); }
    GradientDrawable shape(int fill, int radius, int stroke) {
        GradientDrawable bg = new GradientDrawable();
        bg.setColor(fill);
        bg.setCornerRadius(dp(radius));
        if (stroke != 0) bg.setStroke(dp(1), stroke);
        return bg;
    }
    void click(View v, Runnable action) {
        v.setOnClickListener(t -> {
            if (action == null) return;
            if (t instanceof TextView) {
                t.animate().cancel();
                t.setScaleX(.94f);
                t.setScaleY(.94f);
                t.animate().scaleX(1f).scaleY(1f).setDuration(155).start();
            }
            action.run();
        });
        v.setForeground(new RippleDrawable(android.content.res.ColorStateList.valueOf(0x2affffff),
                null, shape(Color.WHITE, 14, 0)));
    }
    LinearLayout box(boolean row) {
        LinearLayout view = new LinearLayout(this);
        view.setOrientation(row ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        view.setGravity(Gravity.CENTER_VERTICAL);
        return view;
    }
    LinearLayout card(boolean row, boolean active) {
        LinearLayout view = box(row);
        view.setBackground(shape(active ? ACTIVE : PANEL, 17, active ? 0xff2c7768 : LINE));
        pad(view, 16, 15);
        return view;
    }
    void add(LinearLayout parent, View v, int top) {
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT);
        lp.topMargin = dp(top);
        parent.addView(v, lp);
    }
    void flex(LinearLayout row, View v) {
        row.addView(v, new LinearLayout.LayoutParams(0, WRAP_CONTENT, 1));
    }
    void gap(LinearLayout row, int width) { row.addView(new Space(this), dp(width), 1); }
    TextView label(String s, int sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(TypedValue.COMPLEX_UNIT_SP, sp);
        t.setTextColor(color);
        if (bold) t.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        t.setGravity(Gravity.CENTER_VERTICAL);
        return t;
    }
    TextView line(String s, int sp, int color, boolean bold) {
        TextView t = label(s, sp, color, bold);
        t.setSingleLine();
        t.setEllipsize(android.text.TextUtils.TruncateAt.END);
        return t;
    }
    // Keep the text for measurement and accessibility, even while drawing the spinner.
    private final class ActionLabel extends TextView {
        private boolean loading;
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);

        ActionLabel() {
            super(Design.this);
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeCap(Paint.Cap.ROUND);
            paint.setStrokeWidth(dp(2));
        }

        @Override protected void onDraw(Canvas canvas) {
            if (!loading) { super.onDraw(canvas); return; }
            float x = getWidth()/2f, y = getHeight()/2f;
            float radius = Math.min(dp(9), Math.min(x, y) - dp(3));
            paint.setColor(getCurrentTextColor());
            float angle = (android.os.SystemClock.uptimeMillis() % 900L) * .4f;
            canvas.drawArc(x-radius, y-radius, x+radius, y+radius, angle, 265, false, paint);
            if (isShown()) postInvalidateOnAnimation();
        }
    }

    TextView loading(TextView button, boolean active) {
        ActionLabel label = (ActionLabel)button;
        if (label.loading != active) {
            label.loading = active;
            label.setEnabled(!active);
            if (android.os.Build.VERSION.SDK_INT >= 30)
                label.setStateDescription(active ? "处理中" : null);
            label.invalidate();
        }
        return button;
    }

    TextView action(String s, boolean primary, Runnable callback) {
        TextView v = new ActionLabel();
        v.setText(s);
        v.setTextSize(14);
        v.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        v.setTextColor(primary ? BG : MINT);
        v.setGravity(Gravity.CENTER);
        v.setMinHeight(dp(44));
        pad(v, 13, 9);
        v.setBackground(shape(primary ? MINT : INSET, 13, 0));
        click(v, callback);
        return v;
    }
    EditText input(String hint) {
        EditText t = new EditText(this);
        t.setHint(hint);
        t.setTextColor(TEXT);
        t.setHintTextColor(SUB);
        t.setTextSize(15);
        t.setSingleLine();
        t.setBackground(shape(INSET, 13, LINE));
        t.setMinHeight(dp(48));
        pad(t, 14, 10);
        return t;
    }

    TextView withIcon(TextView button, int icon, boolean end, int color) {
        Drawable d = iconDrawable(icon, 14, color);
        button.setCompoundDrawablesRelative(end ? null : d, null, end ? d : null, null);
        button.setCompoundDrawablePadding(dp(5));
        return button;
    }

    Drawable iconDrawable(int index, int sizeDp, int color) {
        int size = dp(sizeDp);
        Drawable drawable = new Drawable() {
            @Override public void draw(Canvas canvas) {
                Rect b = getBounds();
                if (b.isEmpty()) return;
                canvas.save();
                canvas.translate(b.left, b.top);
                canvas.scale(b.width() / 24f, b.height() / 24f);
                drawVectorIcon(canvas, index, color, true);
                canvas.restore();
            }
            @Override public int getIntrinsicWidth() { return size; }
            @Override public int getIntrinsicHeight() { return size; }
            @Override public void setAlpha(int alpha) {}
            @Override public void setColorFilter(ColorFilter colorFilter) {}
            @Override public int getOpacity() { return PixelFormat.TRANSLUCENT; }
        };
        drawable.setBounds(0, 0, size, size);
        return drawable;
    }

    private static void drawVectorIcon(Canvas c, int index, int color, boolean selected) {
        Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        p.setStyle(Paint.Style.STROKE);
        p.setStrokeCap(Paint.Cap.ROUND);
        p.setStrokeJoin(Paint.Join.ROUND);
        p.setStrokeWidth(1.85f);
        p.setColor(color);
        switch (index) {
            case 0:
                c.drawArc(3,3,21,21,-50,280,false,p);
                c.drawLine(12,2,12,11,p);
                break;
            case 1:
                for (int i = 0; i < 4; i++) c.drawLine(4+5*i,20,4+5*i,16-4*i,p);
                break;
            case 2:
                for (int i : new int[]{3,14}) for (int j : new int[]{3,14})
                    c.drawRoundRect(i,j,i+7,j+7,2,2,p);
                break;
            case 3:
                c.drawRoundRect(3,6,21,21,3,3,p);
                c.drawLine(6,2,18,2,p);
                c.drawLine(8,11,16,11,p);
                c.drawLine(8,16,13,16,p);
                break;
            case 4:
                if (!selected) break;
                c.drawLine(6,12,10,16,p);
                c.drawLine(10,16,18,7,p);
                break;
            case 5:
                c.drawLine(9,6,15,12,p);
                c.drawLine(15,12,9,18,p);
                break;
            case 6:
                c.drawLine(12,4,12,15,p);
                c.drawLine(8,11,12,15,p);
                c.drawLine(16,11,12,15,p);
                c.drawLine(5,19,19,19,p);
                break;
            case 7:
                c.drawLine(12,19,12,5,p);
                c.drawLine(7,10,12,5,p);
                c.drawLine(17,10,12,5,p);
                break;
            case 8:
                c.drawLine(12,5,12,19,p);
                c.drawLine(7,14,12,19,p);
                c.drawLine(17,14,12,19,p);
                break;
            case 9:
                c.drawLine(6,9,12,15,p);
                c.drawLine(12,15,18,9,p);
                break;
            case 10:
                c.drawLine(12,5,12,19,p);
                c.drawLine(5,12,19,12,p);
                break;
            case 11:
                c.drawLine(7,7,17,17,p);
                c.drawLine(17,7,7,17,p);
                break;
            case 12:
            case 13: {
                Path star = new Path();
                float[] pts = {12f,3.2f, 14.7f,8.8f, 20.8f,9.6f, 16.4f,13.9f, 17.5f,20.0f,
                        12f,17.0f, 6.5f,20.0f, 7.6f,13.9f, 3.2f,9.6f, 9.3f,8.8f};
                star.moveTo(pts[0], pts[1]);
                for (int i = 2; i < pts.length; i += 2) star.lineTo(pts[i], pts[i + 1]);
                star.close();
                if (index == 13) {
                    p.setStyle(Paint.Style.FILL_AND_STROKE);
                    p.setStrokeWidth(1.2f);
                }
                c.drawPath(star, p);
                break;
            }
            case 14:
                c.drawCircle(12,12,8.5f,p);
                c.drawLine(12,7.5f,12,12,p);
                c.drawLine(12,12,15.5f,14,p);
                break;
        }
    }

    // Paths use a 24 dp viewport and identical stroke weights across the navigation bar.
    View glyph(int index, int color) {
        return new View(this) {
            @Override protected void onDraw(Canvas c) {
                c.scale(getWidth()/24f, getHeight()/24f);
                drawVectorIcon(c, index, color, isSelected());
            }
        };
    }

    View power(boolean online, String text, boolean busy, Runnable tap) {
        LinearLayout ring = new LinearLayout(this) {
            @Override protected void dispatchDraw(Canvas c) {
                float cx = getWidth()/2f, cy = getHeight()/2f;
                Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
                p.setShader(new RadialGradient(cx, cy, dp(100), online ? 0x8858edc9 : 0x4434c8ba,
                        0x00142837, Shader.TileMode.CLAMP));
                c.drawCircle(cx, cy, dp(100), p);
                p.setShader(null);
                p.setStyle(Paint.Style.STROKE);
                p.setStrokeWidth(dp(1));
                p.setColor(online ? 0x554be5bd : 0x334be5bd);
                c.drawCircle(cx, cy, dp(74), p);
                p.setColor(online ? 0x334be5bd : 0x194be5bd);
                c.drawCircle(cx, cy, dp(85), p);
                p.setStyle(Paint.Style.FILL);
                p.setColor(online ? MINT : 0xff163635);
                c.drawCircle(cx, cy, dp(61), p);
                p.setStyle(Paint.Style.STROKE);
                p.setColor(MINT);
                p.setStrokeWidth(dp(2));
                c.drawCircle(cx, cy, dp(61), p);
                super.dispatchDraw(c);
            }
        };
        ring.setOrientation(LinearLayout.VERTICAL);
        ring.setGravity(Gravity.CENTER);
        ring.setMinimumHeight(dp(188));
        int color = online ? BG : MINT;
        if (busy) {
            ProgressBar progress = new ProgressBar(this);
            progress.setIndeterminateTintList(android.content.res.ColorStateList.valueOf(color));
            ring.addView(progress, dp(40), dp(40));
        } else ring.addView(glyph(0, color), dp(40), dp(40));
        TextView title = label(text, 15, color, true);
        title.setGravity(Gravity.CENTER);
        add(ring, title, 7);
        ring.setOnClickListener(v -> tap.run());
        return ring;
    }
}
