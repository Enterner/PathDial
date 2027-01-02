package io.pathdial.android;

import android.app.Activity;
import android.graphics.*;
import android.graphics.drawable.*;
import android.util.TypedValue;
import android.view.*;
import android.widget.*;
import static android.view.ViewGroup.LayoutParams.*;

abstract class Design extends Activity {
    static int BG = 0xff111215, PANEL = 0xff191b1f, INSET = 0xff22252b,
            TEXT = 0xfff5f7fa, SUB = 0xff8e94a0, MINT = 0xff2ec492, ON_MINT = 0xff091310,
            PRIMARY_BG = 0xff2ec492, PRIMARY_TEXT = 0xff091310,
            LINE = 0xff272b33, ACTIVE = 0xff161f1d, ACTIVE_LINE = 0xff223c34,
            WARN = 0xfff59e0b, FAINT = 0xff323741, UP_COLOR = 0xffa78bfa,
            NAV_BG = 0xff16181d, RIPPLE = 0x26ffffff, GOLD = 0xfffbbf24,
            LINK_INK = 0xff84baff, LINK_BG = 0xff172c46, LINK_LINE = 0xff365b84;
    static boolean LIGHT_THEME = false;

    static void applyPalette(int theme) {
        if (theme == 1) { // Pure Black Sapphire Dark
            BG = 0xff050608; PANEL = 0xff191a1f; INSET = 0xff24262d;
            TEXT = 0xfff3f4f8; SUB = 0xff8e93a0; MINT = 0xff0a84ff; ON_MINT = 0xffffffff;
            PRIMARY_BG = 0xff0a84ff; PRIMARY_TEXT = 0xffffffff;
            LINE = 0xff2c2e36; ACTIVE = 0xff152538; ACTIVE_LINE = 0xff294a70;
            WARN = 0xffff9f0a; FAINT = 0xff32353f; UP_COLOR = 0xff7b8cff;
            NAV_BG = 0xff141519; RIPPLE = 0x26ffffff; GOLD = 0xffffd60a;
            LINK_INK = 0xff7b8cff; LINK_BG = 0xff152336; LINK_LINE = 0xff294366;
            LIGHT_THEME = false;
        } else if (theme == 2) { // Crisp Light (Apple / Swiss)
            BG = 0xfff4f6f9; PANEL = 0xffffffff; INSET = 0xffeef2f6;
            TEXT = 0xff0f172a; SUB = 0xff64748b; MINT = 0xff2563eb; ON_MINT = 0xffffffff;
            PRIMARY_BG = 0xff2563eb; PRIMARY_TEXT = 0xffffffff;
            LINE = 0xffe2e8f0; ACTIVE = 0xffeff6ff; ACTIVE_LINE = 0xffbfdbfe;
            WARN = 0xffea580c; FAINT = 0xffcbd5e1; UP_COLOR = 0xff10b981;
            NAV_BG = 0xffffffff; RIPPLE = 0x180f172a; GOLD = 0xfff59e0b;
            LINK_INK = 0xff1d4ed8; LINK_BG = 0xffeff6ff; LINK_LINE = 0xffbfdbfe;
            LIGHT_THEME = true;
        } else { // Graphite Mint (Bento default)
            BG = 0xff111215; PANEL = 0xff191b1f; INSET = 0xff22252b;
            TEXT = 0xfff5f7fa; SUB = 0xff8e94a0; MINT = 0xff2ec492; ON_MINT = 0xff091310;
            PRIMARY_BG = 0xff2ec492; PRIMARY_TEXT = 0xff091310;
            LINE = 0xff272b33; ACTIVE = 0xff161f1d; ACTIVE_LINE = 0xff223c34;
            WARN = 0xfff59e0b; FAINT = 0xff323741; UP_COLOR = 0xffa78bfa;
            NAV_BG = 0xff16181d; RIPPLE = 0x26ffffff; GOLD = 0xfffbbf24;
            LINK_INK = 0xff84baff; LINK_BG = 0xff172c46; LINK_LINE = 0xff365b84;
            LIGHT_THEME = false;
        }
    }

    void syncSystemBars() {
        Window w = getWindow();
        if (w == null) return;
        w.setStatusBarColor(BG);
        w.setNavigationBarColor(BG);
        View decor = w.getDecorView();
        int flags = decor.getSystemUiVisibility();
        int lightFlags = View.SYSTEM_UI_FLAG_LIGHT_STATUS_BAR | View.SYSTEM_UI_FLAG_LIGHT_NAVIGATION_BAR;
        decor.setSystemUiVisibility(LIGHT_THEME ? (flags | lightFlags) : (flags & ~lightFlags));
    }

    android.app.AlertDialog.Builder dialogBuilder() {
        return new android.app.AlertDialog.Builder(this,
                LIGHT_THEME ? android.R.style.Theme_Material_Light_Dialog_Alert : R.style.DialogTheme);
    }

    android.app.AlertDialog themed(android.app.AlertDialog dialog) {
        dialog.setOnShowListener(d -> {
            Window w = dialog.getWindow();
            if (w != null) {
                GradientDrawable bg = shape(PANEL, 22, LINE);
                w.setBackgroundDrawable(new InsetDrawable(bg, dp(14)));
            }
            for (int id : new int[]{android.content.DialogInterface.BUTTON_POSITIVE,
                    android.content.DialogInterface.BUTTON_NEUTRAL}) {
                Button b = dialog.getButton(id);
                if (b != null) b.setTextColor(MINT);
            }
            Button neg = dialog.getButton(android.content.DialogInterface.BUTTON_NEGATIVE);
            if (neg != null) neg.setTextColor(SUB);
        });
        return dialog;
    }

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
        v.setForeground(new RippleDrawable(android.content.res.ColorStateList.valueOf(RIPPLE),
                null, shape(Color.WHITE, 16, 0)));
    }
    LinearLayout box(boolean row) {
        LinearLayout view = new LinearLayout(this);
        view.setOrientation(row ? LinearLayout.HORIZONTAL : LinearLayout.VERTICAL);
        view.setGravity(Gravity.CENTER_VERTICAL);
        return view;
    }
    LinearLayout card(boolean row, boolean active) {
        LinearLayout view = box(row);
        view.setBackground(shape(active ? ACTIVE : PANEL, 20, active ? ACTIVE_LINE : LINE));
        if (LIGHT_THEME) view.setElevation(dp(1.5f));
        pad(view, 16, 15);
        return view;
    }

    LinearLayout heroCard(boolean active) {
        LinearLayout view = box(false);
        boolean macDark = !LIGHT_THEME && MINT == 0xff0a84ff;
        GradientDrawable bg = new GradientDrawable(GradientDrawable.Orientation.TL_BR,
                LIGHT_THEME
                        ? new int[]{0xffffffff, 0xfff6faff, 0xffedf4ff}
                        : macDark
                                ? new int[]{0xff1c1e24, 0xff171d28, 0xff132238}
                                : new int[]{0xff1c2128, 0xff162120, 0xff142823});
        bg.setCornerRadius(dp(22));
        bg.setStroke(dp(1), active ? ACTIVE_LINE : (LIGHT_THEME ? 0xffdbe7fb : macDark ? 0xff29405e : 0xff243530));
        view.setBackground(bg);
        if (LIGHT_THEME) view.setElevation(dp(2f));
        pad(view, 18, 16);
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
    // Keep the text for measurement and accessibility, even while drawing the spinner or progress ring.
    private final class ActionLabel extends TextView {
        private boolean loading;
        private int progress = -1;
        private final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint trackPaint = new Paint(Paint.ANTI_ALIAS_FLAG);

        ActionLabel() {
            super(Design.this);
            paint.setStyle(Paint.Style.STROKE);
            paint.setStrokeCap(Paint.Cap.ROUND);
            paint.setStrokeWidth(dp(2.6f));
            trackPaint.setStyle(Paint.Style.STROKE);
            trackPaint.setStrokeWidth(dp(2.6f));
        }

        @Override protected void onDraw(Canvas canvas) {
            if (!loading) { super.onDraw(canvas); return; }
            float x = getWidth()/2f, y = getHeight()/2f;
            int color = getCurrentTextColor();
            paint.setColor(color);
            if (progress >= 0) {
                float radius = Math.min(dp(11), Math.min(x, y) - dp(4));
                trackPaint.setColor((color & 0x00ffffff) | 0x35000000);
                canvas.drawCircle(x, y, radius, trackPaint);
                float sweep = 360f * Math.min(100, progress) / 100f;
                if (sweep > 0f)
                    canvas.drawArc(x - radius, y - radius, x + radius, y + radius, -90f, sweep, false, paint);
                return;
            }
            float radius = Math.min(dp(9), Math.min(x, y) - dp(3));
            float angle = (android.os.SystemClock.uptimeMillis() % 900L) * .4f;
            canvas.drawArc(x-radius, y-radius, x+radius, y+radius, angle, 265, false, paint);
            if (isShown()) postInvalidateOnAnimation();
        }
    }

    TextView loading(TextView button, boolean active) {
        return loading(button, active, -1);
    }

    TextView loading(TextView button, boolean active, int progress) {
        ActionLabel label = (ActionLabel)button;
        int clamped = active && progress >= 0 ? Math.min(100, progress) : -1;
        if (label.loading != active || label.progress != clamped) {
            label.loading = active;
            label.progress = clamped;
            label.setEnabled(!active);
            if (android.os.Build.VERSION.SDK_INT >= 30)
                label.setStateDescription(active ? (clamped >= 0 ? clamped + "%" : "处理中") : null);
            label.invalidate();
        }
        return button;
    }

    TextView action(String s, boolean primary, Runnable callback) {
        TextView v = new ActionLabel();
        v.setText(s);
        v.setTextSize(14);
        v.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        v.setTextColor(primary ? PRIMARY_TEXT : TEXT);
        v.setGravity(Gravity.CENTER);
        v.setMinHeight(dp(40));
        pad(v, 14, 8);
        v.setBackground(shape(primary ? PRIMARY_BG : INSET, 12, primary ? 0 : LINE));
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
        p.setStrokeWidth(1.9f);
        p.setColor(color);
        switch (index) {
            case 0: // Power
                c.drawArc(4.5f, 4.5f, 19.5f, 19.5f, -52, 284, false, p);
                c.drawLine(12, 3, 12, 11.2f, p);
                break;
            case 1: // Globe (Nodes)
                c.drawCircle(12, 12, 8.5f, p);
                c.drawOval(8.3f, 3.5f, 15.7f, 20.5f, p);
                c.drawLine(3.8f, 12, 20.2f, 12, p);
                break;
            case 2: // Modern Bento App Grid
                c.drawRoundRect(3.5f, 3.5f, 10.5f, 10.5f, 2.3f, 2.3f, p);
                c.drawRoundRect(13.5f, 3.5f, 20.5f, 10.5f, 2.3f, 2.3f, p);
                c.drawRoundRect(3.5f, 13.5f, 10.5f, 20.5f, 2.3f, 2.3f, p);
                c.drawCircle(17f, 17f, 3.5f, p);
                break;
            case 3: { // Layers (Subscriptions)
                Path top = new Path();
                top.moveTo(12, 3.5f);
                top.lineTo(20.5f, 8f);
                top.lineTo(12, 12.5f);
                top.lineTo(3.5f, 8f);
                top.close();
                c.drawPath(top, p);
                Path mid = new Path();
                mid.moveTo(3.5f, 12.5f);
                mid.lineTo(12, 17f);
                mid.lineTo(20.5f, 12.5f);
                c.drawPath(mid, p);
                Path bot = new Path();
                bot.moveTo(3.5f, 16.5f);
                bot.lineTo(12, 21f);
                bot.lineTo(20.5f, 16.5f);
                c.drawPath(bot, p);
                break;
            }
            case 4: // Check
                if (!selected) break;
                c.drawLine(5.5f, 12.5f, 10f, 17f, p);
                c.drawLine(10f, 17f, 18.5f, 7.5f, p);
                break;
            case 5: // Chevron Right
                c.drawLine(9.5f, 6.5f, 15f, 12f, p);
                c.drawLine(15f, 12f, 9.5f, 17.5f, p);
                break;
            case 6: { // Download Tray (Update)
                c.drawLine(12, 3.8f, 12, 14.5f, p);
                c.drawLine(8.2f, 10.7f, 12, 14.5f, p);
                c.drawLine(15.8f, 10.7f, 12, 14.5f, p);
                Path tray = new Path();
                tray.moveTo(4.5f, 15.5f);
                tray.lineTo(4.5f, 17.8f);
                tray.quadTo(4.5f, 20f, 6.7f, 20f);
                tray.lineTo(17.3f, 20f);
                tray.quadTo(19.5f, 20f, 19.5f, 17.8f);
                tray.lineTo(19.5f, 15.5f);
                c.drawPath(tray, p);
                break;
            }
            case 7: // Arrow Up
                c.drawLine(12, 18.5f, 12, 5.5f, p);
                c.drawLine(7.5f, 10f, 12, 5.5f, p);
                c.drawLine(16.5f, 10f, 12, 5.5f, p);
                break;
            case 8: // Arrow Down
                c.drawLine(12, 5.5f, 12, 18.5f, p);
                c.drawLine(7.5f, 14f, 12, 18.5f, p);
                c.drawLine(16.5f, 14f, 12, 18.5f, p);
                break;
            case 9: // Chevron Down
                c.drawLine(6.5f, 9.5f, 12, 15f, p);
                c.drawLine(12, 15f, 17.5f, 9.5f, p);
                break;
            case 10: // Plus
                c.drawLine(12, 5.5f, 12, 18.5f, p);
                c.drawLine(5.5f, 12, 18.5f, 12, p);
                break;
            case 11: // Close
                c.drawLine(7, 7, 17, 17, p);
                c.drawLine(17, 7, 7, 17, p);
                break;
            case 12:
            case 13: { // Star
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
            case 14: // Clock
                c.drawCircle(12, 12, 8.5f, p);
                c.drawLine(12, 7.5f, 12, 12, p);
                c.drawLine(12, 12, 15.5f, 14, p);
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

    FrameLayout iconBadge(int index, int color) {
        FrameLayout badge = new FrameLayout(this);
        int tint = (color & 0x00ffffff) | (LIGHT_THEME ? 0x16000000 : 0x1e000000);
        badge.setBackground(shape(tint, 12, 0));
        View g = glyph(index, color);
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(19), dp(19));
        lp.gravity = Gravity.CENTER;
        badge.addView(g, lp);
        badge.setLayoutParams(new LinearLayout.LayoutParams(dp(38), dp(38)));
        return badge;
    }

    FrameLayout miniBadge(int index, int color) {
        FrameLayout badge = new FrameLayout(this);
        int tint = (color & 0x00ffffff) | (LIGHT_THEME ? 0x18000000 : 0x22000000);
        badge.setBackground(shape(tint, 11, 0));
        View g = glyph(index, color);
        FrameLayout.LayoutParams lp = new FrameLayout.LayoutParams(dp(12), dp(12));
        lp.gravity = Gravity.CENTER;
        badge.addView(g, lp);
        badge.setLayoutParams(new LinearLayout.LayoutParams(dp(22), dp(22)));
        return badge;
    }

    final class FrostedBackdropView extends View {
        private final View source;
        private final RenderNode backdrop = new RenderNode("nav_liquid_glass");
        private final Paint tint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint rim = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint bevel = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Path center = new Path();
        private final int[] srcLoc = new int[2], selfLoc = new int[2];
        private final int bleed = dp(16);
        private boolean light;

        FrostedBackdropView(View blurSource) {
            super(Design.this);
            source = blurSource;
            rim.setStyle(Paint.Style.STROKE);
            rim.setStrokeWidth(Math.max(1f, getResources().getDisplayMetrics().density * 0.72f));
            bevel.setStyle(Paint.Style.STROKE);
            bevel.setStrokeWidth(dp(3));
            if (android.os.Build.VERSION.SDK_INT >= 31) {
                float radius = dp(9);
                backdrop.setRenderEffect(RenderEffect.createBlurEffect(radius, radius, Shader.TileMode.CLAMP));
            }
        }

        @Override protected void onSizeChanged(int w, int h, int oldW, int oldH) {
            backdrop.setPosition(-bleed, -bleed, w + bleed, h + bleed);
            float edge = dp(4);
            center.rewind();
            center.addRoundRect(edge, edge, w - edge, h - edge, h/2f - edge, h/2f - edge, Path.Direction.CW);
            if (w > 0 && h > 0) updateMaterial(w, h);
        }

        private void updateMaterial(int w, int h) {
            light = LIGHT_THEME;
            tint.setShader(new LinearGradient(0, 0, 0, h, light
                    ? new int[]{0x99ffffff, 0x88f7faff, 0x84edf2fb}
                    : new int[]{0x843a414b, 0x7820262e, 0x802c323d},
                    new float[]{0f, 0.22f, 1f}, Shader.TileMode.CLAMP));
            // Opposing highlights fade out along the straight sections of the capsule.
            rim.setShader(new LinearGradient(0, 0, w * 0.5f, w * 0.5f, light
                    ? new int[]{0xffffffff, 0x70ffffff, 0x22253e58, 0xfaffffff}
                    : new int[]{0xcaffffff, 0x42ffffff, 0x0dffffff, 0x88ecf7ff},
                    new float[]{0f, 0.29f, 0.74f, 1f}, Shader.TileMode.CLAMP));
            bevel.setShader(new LinearGradient(0, 0, 0, h, light ? 0x0e233d59 : 0x0cffffff,
                    light ? 0x18233d59 : 0x18000000, Shader.TileMode.CLAMP));
        }

        private void drawBackdrop(Canvas canvas, int w, int h) {
            source.getLocationInWindow(srcLoc);
            getLocationInWindow(selfLoc);
            // Include neighboring pixels so content outside the lens contributes to the blur.
            RecordingCanvas rc = backdrop.beginRecording();
            try {
                rc.drawColor(BG);
                rc.translate(bleed + srcLoc[0] - selfLoc[0], bleed + srcLoc[1] - selfLoc[1]);
                source.draw(rc);
            } finally {
                backdrop.endRecording();
            }
            canvas.drawRenderNode(backdrop);
            // Reuse the same blurred image, bending only the narrow perimeter inward.
            int saved = canvas.save();
            canvas.clipOutPath(center);
            canvas.scale(1f + dp(12)/(float)w, 1f + dp(12)/(float)h, w/2f, h/2f);
            canvas.drawRenderNode(backdrop);
            canvas.restoreToCount(saved);
        }

        @Override protected void onDraw(Canvas canvas) {
            int w = getWidth(), h = getHeight();
            if (w <= 0 || h <= 0) return;
            if (light != LIGHT_THEME) updateMaterial(w, h);
            if (android.os.Build.VERSION.SDK_INT >= 31 && canvas.isHardwareAccelerated()) {
                drawBackdrop(canvas, w, h);
            } else {
                canvas.drawColor((NAV_BG & 0x00ffffff) | 0xe6000000);
            }
            canvas.drawPaint(tint);
            float inset = bevel.getStrokeWidth()/2f;
            float radius = h/2f - inset;
            canvas.drawRoundRect(inset, inset, w-inset, h-inset, radius, radius, bevel);
            inset = rim.getStrokeWidth()/2f;
            radius = h/2f - inset;
            canvas.drawRoundRect(inset, inset, w-inset, h-inset, radius, radius, rim);
        }
    }

    final class SparklineView extends View {
        private final Paint line = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Paint fillPaint = new Paint(Paint.ANTI_ALIAS_FLAG);
        private final Path curvePath = new Path();
        private final Path areaPath = new Path();
        private final int accent;
        private long[] samples = new long[24];
        private int cursor;

        SparklineView(int color) {
            super(Design.this);
            accent = color;
            line.setStyle(Paint.Style.STROKE);
            line.setStrokeWidth(dp(1.8f));
            line.setStrokeCap(Paint.Cap.ROUND);
            line.setStrokeJoin(Paint.Join.ROUND);
            fillPaint.setStyle(Paint.Style.FILL);
        }

        void setSamples(long[] buf, int pos) {
            this.samples = buf;
            this.cursor = pos;
            invalidate();
        }

        @Override protected void onDraw(Canvas canvas) {
            int w = getWidth(), h = getHeight();
            if (w <= 0 || h <= 0) return;
            int n = samples.length;
            long max = 32768L;
            for (int i = 0; i < n; i++) {
                if (samples[i] > max) max = samples[i];
            }
            float padTop = dp(3), padBottom = dp(2), usableH = Math.max(1f, h - padTop - padBottom);
            curvePath.reset();
            areaPath.reset();
            float step = (float) w / Math.max(1, n - 1);
            float prevX = 0, prevY = h - padBottom;
            for (int i = 0; i < n; i++) {
                int idx = (cursor + i) % n;
                float x = i * step;
                float y = padTop + usableH * (1f - Math.min(1f, (float) samples[idx] / (float) max));
                if (i == 0) {
                    curvePath.moveTo(x, y);
                    areaPath.moveTo(x, h);
                    areaPath.lineTo(x, y);
                } else {
                    float cx = (prevX + x) / 2f;
                    curvePath.cubicTo(cx, prevY, cx, y, x, y);
                    areaPath.cubicTo(cx, prevY, cx, y, x, y);
                }
                prevX = x; prevY = y;
            }
            areaPath.lineTo(w, h);
            areaPath.close();
            int base = accent & 0x00ffffff;
            fillPaint.setShader(new LinearGradient(0, padTop, 0, h, base | 0x2e000000, base, Shader.TileMode.CLAMP));
            canvas.drawPath(areaPath, fillPaint);
            line.setColor(accent);
            canvas.drawPath(curvePath, line);
        }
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
