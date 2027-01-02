package io.pathdial.android;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.os.Bundle;
import android.view.*;
import android.view.accessibility.AccessibilityNodeInfo;
import android.widget.*;
import org.json.JSONObject;
import java.util.List;
import static io.pathdial.android.Design.*;

/** Keep the editor draft separate from the saved group until Save is pressed. */
final class MemberList extends LinearLayout {
    private final Design ui;
    private final Dial dial;
    private final ScrollView scroll;
    private final List<JSONObject> members;
    private final int slop;
    private final int[] origin = new int[2];
    private final java.util.ArrayList<Runnable> bindings = new java.util.ArrayList<>();
    private boolean fallback, dragging;
    private int from = -1, target, startScroll;
    private float down, finger;

    MemberList(Design ui, Dial dial, ScrollView scroll, List<JSONObject> members) {
        super(ui);
        this.ui = ui;
        this.dial = dial;
        this.scroll = scroll;
        this.members = members;
        slop = ViewConfiguration.get(ui).getScaledTouchSlop();
        setOrientation(VERTICAL);
    }

    void showMode(boolean fallback) {
        this.fallback = fallback;
        render();
    }

    void render() {
        finish(false);
        bindings.clear();
        removeAllViews();
        if (members.isEmpty()) {
            ui.add(this, ui.label("还没有节点", 13, SUB, false), 8);
            return;
        }
        String first = members.get(0).optString("subId");
        boolean mixed = members.stream().anyMatch(m -> !first.equals(m.optString("subId")));
        for (int i = 0; i < members.size(); i++) {
            int index = i;
            boolean primary = fallback && i == 0;
            LinearLayout row = ui.card(true, primary);
            ui.pad(row, 0, 4);
            row.setMinimumHeight(ui.dp(56));
            View grip = members.size() > 1 ? handle(index) : null;
            if (grip != null) row.addView(grip, ui.dp(48), ui.dp(48));
            else ui.gap(row, 14);
            LinearLayout info = ui.box(false);
            TextView title = ui.line("", 14, primary ? MINT : TEXT, primary);
            TextView source = mixed ? ui.line("", 12, SUB, false) : null;
            ui.add(info, title, 0);
            if (source != null) ui.add(info, source, 2);
            ui.flex(row, info);
            if (primary) {
                TextView tag = ui.label("主用", 12, MINT, true);
                ui.pad(tag, 6, 0);
                row.addView(tag);
            }
            ImageView remove = new ImageView(ui);
            remove.setImageDrawable(ui.iconDrawable(11, 16, SUB));
            remove.setScaleType(ImageView.ScaleType.CENTER);
            Runnable bind = () -> {
                JSONObject member = members.get(index);
                String name = member.optString("name");
                title.setText(dial.displayNodeName(name));
                if (source != null) source.setText(dial.profileName(member.optString("subId")));
                if (grip != null) grip.setContentDescription("拖动排序 " + name);
                remove.setContentDescription("移除 " + name);
            };
            bindings.add(bind);
            bind.run();
            ui.click(remove, () -> {
                if (from != -1) return;
                members.remove(index);
                render();
            });
            row.addView(remove, ui.dp(48), ui.dp(48));
            ui.add(this, row, 6);
        }
    }

    private View handle(int index) {
        View grip = new View(ui) {
            final Paint paint = new Paint(Paint.ANTI_ALIAS_FLAG);
            @Override protected void onDraw(Canvas canvas) {
                paint.setColor(isPressed() ? MINT : SUB);
                for (int x : new int[]{-3, 3}) for (int y : new int[]{-6, 0, 6})
                    canvas.drawCircle(getWidth()/2f + ui.dp(x), getHeight()/2f + ui.dp(y), ui.dp(1.5f), paint);
            }
        };
        grip.setFocusable(true);
        grip.setAccessibilityDelegate(new AccessibilityDelegate() {
            @Override public void onInitializeAccessibilityNodeInfo(View v, AccessibilityNodeInfo node) {
                super.onInitializeAccessibilityNodeInfo(v, node);
                if (index > 0) node.addAction(new AccessibilityNodeInfo.AccessibilityAction(R.id.move_up, "上移"));
                if (index + 1 < members.size()) node.addAction(new AccessibilityNodeInfo.AccessibilityAction(R.id.move_down, "下移"));
            }
            @Override public boolean performAccessibilityAction(View v, int action, Bundle args) {
                if (action != R.id.move_up && action != R.id.move_down)
                    return super.performAccessibilityAction(v, action, args);
                int next = index + (action == R.id.move_up ? -1 : 1);
                if (from != -1 || next < 0 || next >= members.size()) return false;
                String name = members.get(index).optString("name");
                move(index, next);
                getChildAt(next).announceForAccessibility(name + " 已移至第 " + (next + 1) + " 位");
                return true;
            }
        });
        grip.setOnTouchListener((v, e) -> {
            switch (e.getActionMasked()) {
                case MotionEvent.ACTION_DOWN:
                    if (from != -1) return false;
                    View focus = getRootView().findFocus();
                    if (focus instanceof EditText) focus.clearFocus();
                    from = target = index;
                    down = finger = e.getRawY();
                    startScroll = scroll.getScrollY();
                    requestDisallowInterceptTouchEvent(true);
                    break;
                case MotionEvent.ACTION_MOVE:
                    if (from != index) return false;
                    finger = e.getRawY();
                    if (!dragging && Math.abs(finger - down) > slop) {
                        dragging = true;
                        v.setPressed(true);
                        getChildAt(from).setTranslationZ(ui.dp(8));
                        v.performHapticFeedback(HapticFeedbackConstants.LONG_PRESS);
                        postOnAnimation(edgeScroll);
                    }
                    if (dragging) position();
                    break;
                case MotionEvent.ACTION_UP:
                    if (dragging) { finger = e.getRawY(); position(); }
                    finish(true);
                    break;
                case MotionEvent.ACTION_POINTER_DOWN:
                case MotionEvent.ACTION_CANCEL:
                    finish(false);
                    break;
            }
            return true;
        });
        return grip;
    }

    private final Runnable edgeScroll = new Runnable() {
        @Override public void run() {
            if (!dragging) return;
            scroll.getLocationOnScreen(origin);
            float y = finger - origin[1];
            int edge = Math.min(ui.dp(52), scroll.getHeight()/4);
            float distance = y < edge ? y - edge : Math.max(0, y - scroll.getHeight() + edge);
            if (distance != 0) {
                int speed = ui.dp(8);
                scroll.scrollBy(0, Math.max(-speed, Math.min(speed, Math.round(distance / 6))));
                position();
            }
            postOnAnimation(this);
        }
    };

    // The pressed row stays attached so the handle keeps receiving touch events.
    private void position() {
        View row = getChildAt(from);
        float top = row.getTop() + finger - down + scroll.getScrollY() - startScroll;
        top = Math.max(getChildAt(0).getTop(), Math.min(top, getChildAt(getChildCount()-1).getTop()));
        row.setTranslationY(top - row.getTop());
        int next = target;
        while (next > 0 && top < (getChildAt(next-1).getTop() + getChildAt(next).getTop()) / 2f) next--;
        while (next + 1 < getChildCount() && top > (getChildAt(next).getTop() + getChildAt(next+1).getTop()) / 2f) next++;
        if (next == target) return;
        target = next;
        for (int i = 0; i < getChildCount(); i++) {
            if (i == from) continue;
            int slot = i >= target && i < from ? i+1 : i > from && i <= target ? i-1 : i;
            View other = getChildAt(i);
            other.animate().translationY(getChildAt(slot).getTop() - other.getTop()).setDuration(110).start();
        }
    }

    private void finish(boolean commit) {
        if (from == -1) return;
        int start = from;
        from = -1;
        dragging = false;
        removeCallbacks(edgeScroll);
        requestDisallowInterceptTouchEvent(false);
        for (int i = 0; i < getChildCount(); i++) {
            View row = getChildAt(i);
            row.animate().cancel();
            row.setTranslationY(0);
            row.setTranslationZ(0);
            row.setPressed(false);
            if (row instanceof LinearLayout) ((LinearLayout)row).getChildAt(0).setPressed(false);
        }
        if (commit && start != target) move(start, target);
    }

    private void move(int start, int end) {
        // Keep every slot attached. Rebuilding the form can scroll back to the focused name field.
        members.add(end, members.remove(start));
        for (int i = Math.min(start, end); i <= Math.max(start, end); i++) bindings.get(i).run();
    }

    @Override protected void onDetachedFromWindow() {
        finish(false);
        super.onDetachedFromWindow();
    }
}
