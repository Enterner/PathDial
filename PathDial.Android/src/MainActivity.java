package io.pathdial.android;

import android.Manifest;
import android.app.*;
import android.content.*;
import android.content.ClipboardManager;
import android.content.pm.*;
import android.graphics.drawable.*;
import android.net.*;
import android.os.*;
import android.text.*;
import android.view.*;
import android.view.inputmethod.InputMethodManager;
import android.widget.*;
import java.text.*;
import java.util.*;
import org.json.*;
import hev.htproxy.TProxyService;
import static android.view.ViewGroup.LayoutParams.*;

public final class MainActivity extends Design implements Dial.Listener {
    private static final String[] TABS = {"连接", "节点", "应用", "订阅"};
    private static final int VPN = 1, DOCUMENT = 2, NOTIFY = 3, INSTALL_PERM = 4;
    private Dial dial;
    private FrameLayout shell, navBar, navContent;
    private View navIndicator;
    private FrostedBackdropView navBackdrop;
    private final ImageView[] navIcons = new ImageView[TABS.length];
    private final TextView[] navLabels = new TextView[TABS.length];
    private LinearLayout root, content;
    private TextView clock, up, down, downTotalView, upTotalView, testButton, presetButton, nodeDelay, nodeTitle, headline, updateSummaryView, updateButton;
    private SparklineView downSparkline, upSparkline;
    private LinearLayout updateIdleBox, updateDownloadBox, updateBarTrack;
    private TextView updateDlTitle, updateDlPercent, updateDlSize, updateDlSpeed;
    private View updateBarFill, updateBarRest;
    private ProgressBar updateBarIndeterminate;
    private boolean pendingInstall;
    private Runnable quickNodeRefresh;
    private LinearLayout strategyHeader;
    private ListView list;
    private Rows rows;
    private int tab;
    private String search = "";
    private final String[] queries = {"", "", "", ""};
    private final int[] positions = new int[4], offsets = new int[4];
    private boolean shownConnected;
    private String shownBusy = "";
    private boolean nodeVisited;
    private String scanning = "";
    private ProgressBar activityProgress;
    private ScrollView subscriptionsScroll, dashboardScroll;
    private TextView connectionsButton;
    private TextView totals;
    private String shownPreset = "", shownProfile = "", lastNodeProfile = "";
    private int loadId;
    private List<AppInfo> applications;
    private boolean loading;
    private final Handler handler = new Handler(Looper.getMainLooper());

    @Override protected void onCreate(Bundle saved) {
        super.onCreate(saved);
        dial = (Dial)getApplication();
        Design.applyPalette(dial.themeIndex());
        syncSystemBars();
        if (saved != null) {
            tab = saved.getInt("tab");
            nodeVisited = saved.getBoolean("nodeVisited");
            lastNodeProfile = saved.getString("lastNodeProfile", "");
            for (int i = 1; i <= 2; i++) {
                queries[i] = saved.getString("query" + i, "");
                positions[i] = saved.getInt("pos" + i);
                offsets[i] = saved.getInt("offset" + i);
            }
            search = queries[tab];
        }
        shell = new FrameLayout(this);
        shell.setFitsSystemWindows(true);
        shell.setBackgroundColor(BG);
        root = box(false);
        root.setGravity(Gravity.TOP);
        shell.addView(root, new FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT));

        navBar = new FrameLayout(this);
        navBar.setElevation(dp(9));
        navBar.setOutlineProvider(new ViewOutlineProvider() {
            @Override public void getOutline(View view, android.graphics.Outline outline) {
                outline.setRoundRect(0, 0, view.getWidth(), view.getHeight(), view.getHeight() / 2f);
            }
        });
        navBar.setClipToOutline(true);

        navBackdrop = new FrostedBackdropView(root);
        navBar.addView(navBackdrop, new FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT));

        navContent = new FrameLayout(this);
        pad(navContent, 6, 6);

        navIndicator = new View(this);
        navContent.addView(navIndicator, new FrameLayout.LayoutParams(0, MATCH_PARENT, Gravity.START | Gravity.CENTER_VERTICAL));

        LinearLayout navRow = box(true);
        for (int i = 0; i < TABS.length; i++) {
            final int index = i;
            LinearLayout item = box(false);
            item.setGravity(Gravity.CENTER);
            pad(item, 0, 7);
            ImageView icon = new ImageView(this);
            icon.setScaleType(ImageView.ScaleType.CENTER);
            navIcons[i] = icon;
            item.addView(icon, dp(22), dp(22));
            TextView t = label(TABS[i], 11, SUB, false);
            t.setGravity(Gravity.CENTER);
            navLabels[i] = t;
            add(item, t, 3);
            click(item, () -> go(index));
            flex(navRow, item);
        }
        navContent.addView(navRow, new FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT));
        navBar.addView(navContent, new FrameLayout.LayoutParams(MATCH_PARENT, MATCH_PARENT));
        navContent.addOnLayoutChangeListener((v, l, t, r, b, ol, ot, or, ob) -> {
            int innerW = (r - l) - navContent.getPaddingLeft() - navContent.getPaddingRight();
            int innerH = (b - t) - navContent.getPaddingTop() - navContent.getPaddingBottom();
            if (innerW > 0 && innerH > 0) {
                int slot = innerW / TABS.length;
                FrameLayout.LayoutParams ilp = (FrameLayout.LayoutParams) navIndicator.getLayoutParams();
                if (ilp.width != slot || ilp.height != innerH) {
                    ilp.width = slot;
                    ilp.height = innerH;
                    navIndicator.setLayoutParams(ilp);
                    navIndicator.setTranslationX(tab * (float) slot);
                }
            }
        });
        shell.getViewTreeObserver().addOnScrollChangedListener(() -> {
            if (navBackdrop != null) navBackdrop.invalidate();
        });
        FrameLayout.LayoutParams navLp = new FrameLayout.LayoutParams(MATCH_PARENT, dp(64), Gravity.BOTTOM);
        navLp.setMargins(dp(18), 0, dp(18), dp(14));
        shell.addView(navBar, navLp);
        syncChrome();
        setContentView(shell);
    }
    @Override protected void onSaveInstanceState(Bundle data) {
        remember();
        data.putInt("tab", tab);
        data.putBoolean("nodeVisited", nodeVisited);
        data.putString("lastNodeProfile", lastNodeProfile);
        for (int i = 1; i <= 2; i++) {
            data.putString("query" + i, queries[i]);
            data.putInt("pos" + i, positions[i]);
            data.putInt("offset" + i, offsets[i]);
        }
        super.onSaveInstanceState(data);
    }
    @Override protected void onStart() {
        super.onStart();
        dial.listener = this;
        dial.checkUpdateIfDue();
        render();
        handler.post(tick);
    }
    @Override protected void onStop() {
        remember();
        if (dial.listener == this) dial.listener = null;
        handler.removeCallbacks(tick);
        super.onStop();
    }

    private void refreshDashboardMetrics() {
        if (tab != 0 || clock == null || !dial.connected()) return;
        clock.setText("已连接 · " + android.text.format.DateUtils.formatElapsedTime(
                Math.max(0L, (SystemClock.elapsedRealtime() - dial.connectedAt) / 1000)));
        if (up != null) up.setText(Dial.formatSpeed(dial.upSpeed));
        if (down != null) down.setText(Dial.formatSpeed(dial.downSpeed));
        if (downTotalView != null) downTotalView.setText("累计 " + Dial.formatBytes(dial.rxBytes));
        if (upTotalView != null) upTotalView.setText("累计 " + Dial.formatBytes(dial.txBytes));
        if (downSparkline != null) downSparkline.setSamples(dial.downHistory, dial.historyCursor);
        if (upSparkline != null) upSparkline.setSamples(dial.upHistory, dial.historyCursor);
    }

    private final Runnable tick = new Runnable() {
        @Override public void run() {
            if (tab == 0 && (shownConnected != dial.connected() || !shownBusy.equals(dial.busy))) render();
            if (tab == 0 && clock != null && dial.connected()) {
                refreshDashboardMetrics();
                long now = SystemClock.elapsedRealtime();
                if (now - dial.checkedAt > 90000 && !dial.locked() && dial.remaining == 0)
                    dial.serial.execute(dial::checkHealth);
            }
            if (tab == 0 && hasWindowFocus()) dial.refreshIfDue();
            handler.postDelayed(this, 1000);
        }
    };

    private void remember() {
        if (tab != 1 && tab != 2) return;
        queries[tab] = search;
        if (list == null || list.getChildCount() == 0) return;
        positions[tab] = list.getFirstVisiblePosition();
        offsets[tab] = list.getChildAt(0).getTop();
    }

    private void restore() {
        if (list != null && rows != null && rows.getCount() > 0)
            list.setSelectionFromTop(Math.min(positions[tab], rows.getCount()-1), offsets[tab]);
    }

    private String bytes(long b) {
        if (b < 1024) return b + " B";
        if (b < 1048576) return String.format(Locale.US, "%.1f KB", b/1024f);
        if (b < 1073741824) return String.format(Locale.US, "%.1f MB", b/1048576f);
        return String.format(Locale.US, "%.1f GB", b/1073741824f);
    }

    private void syncChrome() {
        if (shell != null) shell.setBackgroundColor(BG);
        if (navIndicator != null) {
            navIndicator.setBackground(shape(LIGHT_THEME ? 0x182563eb : 0x21ffffff, 26, 0));
        }
        if (navBackdrop != null) navBackdrop.invalidate();
        syncNav(false);
    }

    private void syncNav(boolean animate) {
        if (navContent == null) return;
        for (int i = 0; i < TABS.length; i++) {
            boolean activeTab = tab == i;
            int color = activeTab ? MINT : (LIGHT_THEME ? 0xff475569 : 0xffc3cad4);
            navIcons[i].setImageDrawable(iconDrawable(i, 21, color));
            navLabels[i].setTextColor(color);
            navLabels[i].setTypeface(activeTab
                    ? android.graphics.Typeface.create("sans-serif-medium", android.graphics.Typeface.NORMAL)
                    : android.graphics.Typeface.DEFAULT);
        }
        int innerW = navContent.getWidth() - navContent.getPaddingLeft() - navContent.getPaddingRight();
        if (innerW > 0) {
            float targetX = tab * (innerW / (float) TABS.length);
            navIndicator.animate().cancel();
            navIndicator.setScaleX(1f);
            navIndicator.setScaleY(1f);
            if (animate) {
                navIndicator.animate()
                        .translationX(targetX)
                        .setUpdateListener(animation -> {
                            float progress = animation.getAnimatedFraction();
                            float stretch = 4f * progress * (1f - progress);
                            navIndicator.setScaleX(1f + 0.13f * stretch);
                            navIndicator.setScaleY(1f - 0.06f * stretch);
                        })
                        .setDuration(300)
                        .setInterpolator(new android.view.animation.PathInterpolator(0.22f, 0.82f, 0.26f, 1f))
                        .start();
            } else {
                navIndicator.setTranslationX(targetX);
            }
        }
        if (navBackdrop != null) navBackdrop.postInvalidate();
    }

    private void go(int index) {
        getSystemService(InputMethodManager.class).hideSoftInputFromWindow(root.getWindowToken(), 0);
        if (index == tab) return;
        remember();
        tab = index;
        search = queries[tab];
        syncNav(true);
        render();
        root.animate().cancel();
        root.setAlpha(0.86f);
        root.animate().alpha(1f).setDuration(150).start();
    }

    @Override public void update(boolean partial) {
        if (tab == 1 || tab == 2) {
            if (tab == 1 && (!shownProfile.equals(dial.current()) ||
                    !shownPreset.equals(dial.currentPresetId()) ||
                    (rows == null) != (dial.nodes().length() == 0))) { render(); return; }
            if (presetButton != null) presetButton.setText(presetLabel());
            if (tab == 1 && strategyHeader != null) refreshStrategyHeader();
            if (tab == 2 && !partial && !dial.locked() &&
                    (!shownPreset.equals(dial.currentPresetId()) || hasUnlistedSelected())) {
                shownPreset = dial.currentPresetId();
                positions[tab] = offsets[tab] = 0;
                loadApps();
            }
            if (rows != null) {
                if (partial && (tab == 2 || dial.remaining != 0)) rows.notifyDataSetChanged();
                else rows.filter();
            }
            if (testButton != null) testButton.setText(testText());
        } else if (!partial) render();
        if (tab == 0) {
            if (nodeTitle != null && !dial.node().isEmpty()) nodeTitle.setText(dial.activeDisplayLabel());
            if (nodeDelay != null) showActiveLatency(nodeDelay);
            refreshUpdateRow();
        }
        if (quickNodeRefresh != null) quickNodeRefresh.run();
        updateProgress();
    }

    private void refreshUpdateRow() {
        boolean downloading = dial.downloadingUpdate;
        if (updateIdleBox != null) updateIdleBox.setVisibility(downloading ? View.GONE : View.VISIBLE);
        if (updateDownloadBox != null) updateDownloadBox.setVisibility(downloading ? View.VISIBLE : View.GONE);
        if (!downloading) {
            if (updateSummaryView != null) updateSummaryView.setText(dial.updateSummary());
            if (updateButton != null) {
                AppUpdate.Release release = dial.availableUpdate;
                boolean hasUpdate = release != null;
                updateButton.setText(hasUpdate ? "更新到 " + release.version : "检查更新");
                updateButton.setTextColor(hasUpdate ? PRIMARY_TEXT : TEXT);
                updateButton.setBackground(shape(hasUpdate ? PRIMARY_BG : INSET, 12, hasUpdate ? 0 : LINE));
                loading(updateButton, dial.checkingUpdate);
            }
            return;
        }
        int pct = dial.updatePercent;
        boolean determinate = pct >= 0;
        if (updateDlTitle != null) updateDlTitle.setText(dial.updateSummary());
        if (updateDlPercent != null) {
            updateDlPercent.setVisibility(determinate ? View.VISIBLE : View.GONE);
            if (determinate) updateDlPercent.setText(pct + "%");
        }
        if (updateBarTrack != null) updateBarTrack.setVisibility(determinate ? View.VISIBLE : View.GONE);
        if (updateBarIndeterminate != null) updateBarIndeterminate.setVisibility(determinate ? View.GONE : View.VISIBLE);
        if (determinate) {
            float ratio = Math.min(1f, Math.max(0f, pct / 100f));
            if (updateBarFill != null) {
                LinearLayout.LayoutParams lp = (LinearLayout.LayoutParams) updateBarFill.getLayoutParams();
                lp.weight = ratio;
                updateBarFill.setLayoutParams(lp);
            }
            if (updateBarRest != null) {
                LinearLayout.LayoutParams lp = (LinearLayout.LayoutParams) updateBarRest.getLayoutParams();
                lp.weight = Math.max(0f, 1f - ratio);
                updateBarRest.setLayoutParams(lp);
            }
        }
        if (updateDlSize != null) {
            if (dial.updateTotal > 0) {
                updateDlSize.setText(AppUpdate.formatSize(dial.updateReceived) + " / " + AppUpdate.formatSize(dial.updateTotal));
            } else if (dial.updateReceived > 0) {
                updateDlSize.setText("已下载 " + AppUpdate.formatSize(dial.updateReceived));
            } else {
                updateDlSize.setText("正在准备…");
            }
        }
        if (updateDlSpeed != null) {
            updateDlSpeed.setText(dial.updateSpeed > 0 ? Dial.formatSpeed(dial.updateSpeed) : "");
        }
    }

    private void updateProgress() {
        if (navBackdrop != null) navBackdrop.invalidate();
        if (activityProgress == null) return;
        boolean active = !dial.busy.isEmpty()
                || (tab == 2 && (loading || !scanning.isEmpty() || !dial.diagnosing.isEmpty()))
                || (tab == 1 && dial.remaining > 0);
        activityProgress.setVisibility(active ? View.VISIBLE : View.GONE);
        activityProgress.setContentDescription(dial.busy.isEmpty() ? "处理中" : dial.busy);
        if (connectionsButton != null) loading(connectionsButton, dial.readingConnections);
        if (presetButton != null) loading(presetButton, dial.working("preset"));
        if (updateButton != null && !dial.downloadingUpdate) loading(updateButton, dial.checkingUpdate);
    }

    private String presetLabel() {
        String name = dial.presetName();
        if (name.length() > 8) name = name.substring(0, 8) + "…";
        return name;
    }

    private void render() {
        Design.applyPalette(dial.themeIndex());
        syncSystemBars();
        root.setBackgroundColor(BG);
        int dashboardY = dashboardScroll == null ? 0 : dashboardScroll.getScrollY();
        int subscriptionY = subscriptionsScroll == null ? 0 : subscriptionsScroll.getScrollY();
        dashboardScroll = null;
        subscriptionsScroll = null;
        root.removeAllViews();
        connectionsButton = null;
        clock = up = down = downTotalView = upTotalView = nodeDelay = nodeTitle = testButton = presetButton = updateSummaryView = updateButton = null;
        downSparkline = upSparkline = null;
        updateIdleBox = updateDownloadBox = updateBarTrack = null;
        updateDlTitle = updateDlPercent = updateDlSize = updateDlSpeed = null;
        updateBarFill = updateBarRest = null;
        updateBarIndeterminate = null;
        strategyHeader = null;
        rows = null;
        list = null;
        shownProfile = dial.current();
        shownPreset = dial.currentPresetId();
        LinearLayout top = box(true);
        pad(top, 20, 15);
        if (tab == 0) {
            ImageView icon = new ImageView(this);
            icon.setImageResource(LIGHT_THEME ? R.drawable.icon_light : R.drawable.icon);
            top.addView(icon, dp(34), dp(34));
            gap(top, 9);
        }
        flex(top, label(tab == 0 ? "PathDial" : TABS[tab], 23, TEXT, true));
        activityProgress = new ProgressBar(this, null, android.R.attr.progressBarStyleSmall);
        activityProgress.setIndeterminateTintList(android.content.res.ColorStateList.valueOf(MINT));
        LinearLayout.LayoutParams progressParams = new LinearLayout.LayoutParams(dp(20), dp(20));
        progressParams.rightMargin = dp(10);
        top.addView(activityProgress, progressParams);
        if (tab == 0) top.addView(action("设置", false, this::openSettings));
        if (tab == 1) {
            testButton = action(testText(), false, this::testVisible);
            top.addView(testButton);
        } else if (tab == 2) {
            presetButton = withIcon(action(presetLabel(), false, this::openPresetManager), 9, true, SUB);
            top.addView(presetButton);
        } else if (tab == 3) top.addView(iconAction(10, false, this::openAddSubscriptionMenu, "添加订阅", dial.working("import")));
        add(root, top, 0);
        content = box(false);
        content.setGravity(Gravity.TOP);
        pad(content, 18, 0);
        LinearLayout.LayoutParams space = new LinearLayout.LayoutParams(MATCH_PARENT, 0, 1);
        if (tab == 0 || tab == 3) {
            ScrollView scroll = new ScrollView(this);
            scroll.addView(content);
            root.addView(scroll, space);
            if (!dial.error.isEmpty())
                add(content, label(dial.error, 14, WARN, false), 4);
            if (tab == 0) {
                dashboardScroll = scroll;
                dashboard();
                if (dashboardY > 0) scroll.post(() -> scroll.scrollTo(0, dashboardY));
            } else {
                subscriptionsScroll = scroll;
                subscriptions();
                if (subscriptionY > 0) scroll.post(() -> scroll.scrollTo(0, subscriptionY));
            }
            content.addView(new Space(this), 1, dp(96));
        } else {
            root.addView(content, space);
            picker();
        }
        updateProgress();
    }

    private void dashboard() {
        boolean on = dial.connected();
        shownConnected = on;
        shownBusy = dial.busy;
        boolean noNode = dial.node().isEmpty();
        boolean noApps = dial.apps().isEmpty();

        // Modern Bento Hero Card: Status + Action Toggle
        LinearLayout hero = heroCard(on);
        LinearLayout heroTop = box(true);
        LinearLayout statusCol = box(false);
        LinearLayout badgeRow = box(true);
        View dot = new View(this);
        dot.setBackground(shape(on ? MINT : SUB, 5, 0));
        badgeRow.addView(dot, dp(9), dp(9));
        gap(badgeRow, 8);
        TextView stateTitle = label(on ? "已连接" : noNode ? "未添加订阅" : noApps ? "未选应用" : "未连接", 20, TEXT, true);
        badgeRow.addView(stateTitle);
        add(statusCol, badgeRow, 0);
        String subDesc = on ? "已连接 · 00:00" : noNode ? "添加订阅后开启代理" : noApps ? "选择代理应用后开启" : "准备就绪";
        clock = label(subDesc, 12, on ? MINT : SUB, false);
        add(statusCol, clock, 4);
        flex(heroTop, statusCol);
        gap(heroTop, 12);

        String btnDesc = on ? "断开代理" : (noNode ? "添加订阅" : (noApps ? "选择应用" : "开启代理"));
        FrameLayout powerBtn = new FrameLayout(this);
        int glassFill = on ? INSET : ((MINT & 0x00ffffff) | (LIGHT_THEME ? 0x1a000000 : 0x26000000));
        int glassEdge = on ? LINE : ((MINT & 0x00ffffff) | (LIGHT_THEME ? 0x48000000 : 0x58000000));
        int iconTint = on ? TEXT : MINT;
        powerBtn.setBackground(shape(glassFill, 15, glassEdge));
        powerBtn.setContentDescription(btnDesc);
        if (!shownBusy.isEmpty()) {
            ProgressBar bar = new ProgressBar(this, null, android.R.attr.progressBarStyleSmall);
            bar.setIndeterminateTintList(android.content.res.ColorStateList.valueOf(iconTint));
            powerBtn.addView(bar, new FrameLayout.LayoutParams(dp(22), dp(22), Gravity.CENTER));
        } else {
            ImageView iv = new ImageView(this);
            iv.setScaleType(ImageView.ScaleType.CENTER);
            iv.setImageDrawable(iconDrawable(0, 23, iconTint));
            powerBtn.addView(iv, new FrameLayout.LayoutParams(dp(26), dp(26), Gravity.CENTER));
        }
        click(powerBtn, this::connect);
        heroTop.addView(powerBtn, dp(52), dp(52));
        add(hero, heroTop, 0);

        if (on) {
            LinearLayout heroFooter = box(true);
            flex(heroFooter, label(dial.presetName() + " · 按应用分流", 12, SUB, false));
            connectionsButton = action("活跃连接", false, this::showConnections);
            connectionsButton.setTextSize(12);
            connectionsButton.setMinHeight(dp(30));
            pad(connectionsButton, 10, 4);
            heroFooter.addView(connectionsButton);
            add(hero, heroFooter, 10);
        }
        add(content, hero, 4);

        // 2-Column Bento Speed Tiles (live sparklines appear only while connected)
        LinearLayout bentoRow = box(true);
        LinearLayout downTile = card(false, false);
        pad(downTile, 15, 13);
        LinearLayout downHead = box(true);
        downHead.addView(miniBadge(8, MINT));
        gap(downHead, 7);
        flex(downHead, label("下载", 12, SUB, false));
        if (on) {
            downSparkline = new SparklineView(MINT);
            downSparkline.setSamples(dial.downHistory, dial.historyCursor);
            downHead.addView(downSparkline, dp(52), dp(20));
        }
        add(downTile, downHead, 0);
        down = line("0B/s", 19, TEXT, true);
        add(downTile, down, 6);
        downTotalView = line("累计 0 B", 11, SUB, false);
        add(downTile, downTotalView, 3);
        flex(bentoRow, downTile);

        gap(bentoRow, 10);

        LinearLayout upTile = card(false, false);
        pad(upTile, 15, 13);
        LinearLayout upHead = box(true);
        upHead.addView(miniBadge(7, UP_COLOR));
        gap(upHead, 7);
        flex(upHead, label("上传", 12, SUB, false));
        if (on) {
            upSparkline = new SparklineView(UP_COLOR);
            upSparkline.setSamples(dial.upHistory, dial.historyCursor);
            upHead.addView(upSparkline, dp(52), dp(20));
        }
        add(upTile, upHead, 0);
        up = line("0B/s", 19, TEXT, true);
        add(upTile, up, 6);
        upTotalView = line("累计 0 B", 11, SUB, false);
        add(upTile, upTotalView, 3);
        flex(bentoRow, upTile);
        add(content, bentoRow, 10);

        if (on) refreshDashboardMetrics();

        LinearLayout node = dashboardRow(1, MINT, "当前节点", noNode ? "尚未选择" : dial.activeDisplayLabel(),
                () -> { if (noNode) go(3); else openQuickNodeSwitcher(); });
        nodeTitle = (TextView) ((LinearLayout) node.getChildAt(2)).getChildAt(1);
        if (!noNode) {
            nodeDelay = latencyLabel(() -> {
                if (!dial.selectedGroupId().isEmpty()) dial.pollGroupHits();
                else dial.testNode(dial.node());
            });
            showActiveLatency(nodeDelay);
            node.addView(nodeDelay);
        } else node.addView(glyph(5, SUB), dp(22), dp(22));
        int depCount = dial.activeDeps().size();
        String appSummary = dial.apps().size() + " 个主应用 · " + depCount + " 个关联";
        LinearLayout apps = dashboardRow(2, LIGHT_THEME ? 0xff2563eb : 0xff60a5fa, "按应用代理", appSummary, () -> go(2));
        TextView preset = withIcon(action(presetLabel(), false, this::openPresetManager), 9, true, SUB);
        preset.setMaxWidth(dp(120));
        preset.setSingleLine();
        preset.setEllipsize(TextUtils.TruncateAt.END);
        apps.addView(preset);
        JSONObject activeProfile = dial.active();
        String subText = activeProfile.optString("name", "尚未添加");
        String shortUsage = usageBrief(activeProfile.optJSONObject("usage"));
        if (!shortUsage.isEmpty()) subText += " · " + shortUsage;
        LinearLayout sub = dashboardRow(3, LIGHT_THEME ? 0xff7c3aed : 0xffa78bfa, "当前订阅", subText, () -> go(3));
        sub.addView(glyph(5, SUB), dp(22), dp(22));

        AppUpdate.Release release = dial.availableUpdate;
        boolean hasUpdate = release != null;
        LinearLayout updateCard = card(false, false);
        pad(updateCard, 15, 12);

        updateIdleBox = box(true);
        updateIdleBox.addView(iconBadge(6, LIGHT_THEME ? 0xffd97706 : 0xfff59e0b));
        gap(updateIdleBox, 13);
        LinearLayout updateDetail = box(false);
        add(updateDetail, label("程序更新", 12, SUB, false), 0);
        updateSummaryView = line(dial.updateSummary(), 16, TEXT, true);
        add(updateDetail, updateSummaryView, 4);
        flex(updateIdleBox, updateDetail);
        gap(updateIdleBox, 9);
        updateButton = loading(action(hasUpdate ? "更新到 " + release.version : "检查更新", hasUpdate, this::onUpdateAction), dial.checkingUpdate);
        updateIdleBox.addView(updateButton);
        add(updateCard, updateIdleBox, 0);

        updateDownloadBox = box(false);
        LinearLayout dlTop = box(true);
        dlTop.addView(glyph(6, MINT), dp(18), dp(18));
        gap(dlTop, 8);
        updateDlTitle = line("正在下载", 14, TEXT, true);
        flex(dlTop, updateDlTitle);
        gap(dlTop, 8);
        updateDlPercent = label("0%", 14, MINT, true);
        dlTop.addView(updateDlPercent);
        add(updateDownloadBox, dlTop, 0);

        updateBarTrack = box(true);
        updateBarTrack.setBackground(shape(INSET, 3, 0));
        updateBarFill = new View(this);
        updateBarFill.setBackground(shape(MINT, 3, 0));
        updateBarRest = new View(this);
        updateBarTrack.addView(updateBarFill, new LinearLayout.LayoutParams(0, dp(5), 0f));
        updateBarTrack.addView(updateBarRest, new LinearLayout.LayoutParams(0, dp(5), 1f));
        add(updateDownloadBox, updateBarTrack, 10);

        updateBarIndeterminate = new ProgressBar(this, null, android.R.attr.progressBarStyleHorizontal);
        updateBarIndeterminate.setIndeterminate(true);
        updateBarIndeterminate.setIndeterminateTintList(android.content.res.ColorStateList.valueOf(MINT));
        add(updateDownloadBox, updateBarIndeterminate, 8);

        LinearLayout dlMeta = box(true);
        updateDlSize = line("", 12, SUB, false);
        flex(dlMeta, updateDlSize);
        gap(dlMeta, 8);
        updateDlSpeed = label("", 12, MINT, true);
        dlMeta.addView(updateDlSpeed);
        add(updateDownloadBox, dlMeta, 8);

        add(updateCard, updateDownloadBox, 0);
        click(updateCard, this::onUpdateAction);
        add(content, updateCard, 10);
        refreshUpdateRow();
    }

    private void onUpdateAction() {
        if (dial.checkingUpdate || dial.downloadingUpdate) return;
        if (dial.availableUpdate == null) {
            dial.checkUpdate(true);
            return;
        }
        if (!getPackageManager().canRequestPackageInstalls()) {
            dialogBuilder()
                    .setTitle("允许安装应用更新")
                    .setMessage("需要授予 PathDial「安装未知应用」权限，以便下载校验完成后直接覆盖更新。")
                    .setPositiveButton("去设置", (d, w) -> {
                        pendingInstall = true;
                        startActivityForResult(new Intent(android.provider.Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                                Uri.parse("package:" + getPackageName())), INSTALL_PERM);
                    })
                    .setNegativeButton("取消", null)
                    .show();
            return;
        }
        dial.applyUpdate();
    }

    private LinearLayout dashboardRow(int index, int tint, String title, String text, Runnable action) {
        LinearLayout row = card(true, false);
        pad(row, 14, 12);
        row.addView(iconBadge(index, tint));
        gap(row, 13);
        LinearLayout detail = box(false);
        add(detail, label(title, 12, SUB, false), 0);
        add(detail, line(text, 16, TEXT, true), 4);
        flex(row, detail);
        gap(row, 9);
        click(row, action);
        add(content, row, 10);
        return row;
    }

    private void showConnections() {
        if (dial.readingConnections) return;
        dial.connections(choices(), report -> {
            if (isFinishing() || isDestroyed() || dial.listener != this) return;
            dialogBuilder().setTitle("活跃连接").setMessage(report)
                .setPositiveButton("刷新", (d, w) -> showConnections()).setNegativeButton("关闭", null).show();
        });
        updateProgress();
    }

    private void openSettings() {
        LinearLayout body = box(false);
        pad(body, 20, 10);

        add(body, label("外观主题", 12, SUB, false), 2);
        LinearLayout themeRow = box(true);
        String[] themeNames = {"石墨翡翠", "深灰暗夜", "清透浅色"};
        int currentTheme = dial.themeIndex();
        final AlertDialog[] holder = new AlertDialog[1];
        for (int i = 0; i < themeNames.length; i++) {
            final int idx = i;
            boolean on = idx == currentTheme;
            TextView chip = action(themeNames[i], false, () -> {
                if (idx != dial.themeIndex()) {
                    dial.setThemeIndex(idx);
                    Design.applyPalette(idx);
                    syncChrome();
                    if (holder[0] != null) holder[0].dismiss();
                    render();
                }
            });
            chip.setTextSize(12);
            chip.setMinHeight(dp(36));
            pad(chip, 8, 6);
            chip.setBackground(shape(on ? ACTIVE : INSET, 11, on ? ACTIVE_LINE : LINE));
            chip.setTextColor(on ? MINT : SUB);
            flex(themeRow, chip);
            if (i < themeNames.length - 1) gap(themeRow, 6);
        }
        add(body, themeRow, 6);

        LinearLayout compactRow = card(true, false);
        pad(compactRow, 14, 12);
        LinearLayout compactInfo = box(false);
        add(compactInfo, label("精简节点名称", 15, TEXT, true), 0);
        add(compactInfo, label("隐藏推荐、倍率等后缀", 12, SUB, false), 3);
        flex(compactRow, compactInfo);
        gap(compactRow, 10);
        Switch compactSwitch = new Switch(this);
        compactSwitch.setChecked(dial.compactNodeNames());
        compactSwitch.setOnCheckedChangeListener((v, checked) -> dial.setCompactNodeNames(checked));
        compactRow.addView(compactSwitch);
        click(compactRow, () -> compactSwitch.setChecked(!compactSwitch.isChecked()));
        add(body, compactRow, 12);

        holder[0] = themed(dialogBuilder()
                .setTitle("设置")
                .setView(body)
                .setPositiveButton("完成", null)
                .create());
        holder[0].show();
    }

    private View iconAction(int iconIndex, boolean accent, Runnable tap, String desc, boolean busy) {
        FrameLayout btn = new FrameLayout(this);
        btn.setBackground(shape(accent ? PRIMARY_BG : INSET, 10, accent ? 0 : LINE));
        btn.setContentDescription(desc);
        if (busy) {
            ProgressBar bar = new ProgressBar(this, null, android.R.attr.progressBarStyleSmall);
            bar.setIndeterminateTintList(android.content.res.ColorStateList.valueOf(accent ? PRIMARY_TEXT : TEXT));
            btn.addView(bar, new FrameLayout.LayoutParams(dp(18), dp(18), Gravity.CENTER));
        } else {
            ImageView iv = new ImageView(this);
            iv.setScaleType(ImageView.ScaleType.CENTER);
            iv.setImageDrawable(iconDrawable(iconIndex, 17, accent ? PRIMARY_TEXT : TEXT));
            btn.addView(iv, new FrameLayout.LayoutParams(dp(20), dp(20), Gravity.CENTER));
        }
        click(btn, tap);
        btn.setLayoutParams(new LinearLayout.LayoutParams(dp(36), dp(36)));
        return btn;
    }

    private void openAddSubscriptionMenu() {
        themed(dialogBuilder()
                .setTitle("添加订阅")
                .setItems(new String[]{"添加远程订阅链接", "从本地文件导入"}, (d, which) -> {
                    if (which == 0) edit(null, null);
                    else pickFile();
                }).create()).show();
    }

    private void openQuickNodeSwitcher() {
        LinearLayout body = box(false);
        pad(body, 14, 8);
        EditText query = input("搜索节点或协议");
        add(body, query, 0);

        List<String[]> items = new ArrayList<>();
        ListView pickerList = new ListView(this);
        pickerList.setDivider(null);
        pickerList.setVerticalScrollBarEnabled(false);
        pickerList.setSelector(new ColorDrawable(0));

        final AlertDialog[] holder = new AlertDialog[1];
        BaseAdapter adapter = new BaseAdapter() {
            public int getCount() { return Math.max(1, items.size()); }
            public String[] getItem(int i) { return items.isEmpty() ? null : items.get(i); }
            public long getItemId(int i) { return i; }
            public View getView(int i, View recycled, ViewGroup parent) {
                String[] entry = getItem(i);
                if (entry == null) {
                    TextView empty = label("没有匹配的节点", 13, SUB, false);
                    pad(empty, 8, 18);
                    return empty;
                }
                boolean isGroup = "G".equals(entry[0]);
                String idOrName = entry[1];
                String display = entry[2];
                String subtitle = entry[3];
                boolean active = isGroup ? idOrName.equals(dial.selectedGroupId())
                        : (dial.selectedGroupId().isEmpty() && idOrName.equals(dial.node()));

                LinearLayout wrap = box(false);
                LinearLayout row = card(true, active);
                pad(row, 12, 9);
                LinearLayout info = box(false);
                add(info, line(display, 14, active ? MINT : TEXT, true), 0);
                add(info, line(subtitle, 12, SUB, false), 3);
                flex(row, info);
                gap(row, 8);
                if (!isGroup) {
                    if ("1".equals(entry[4])) {
                        ImageView favIcon = new ImageView(MainActivity.this);
                        favIcon.setScaleType(ImageView.ScaleType.CENTER);
                        favIcon.setImageDrawable(iconDrawable(13, 15, GOLD));
                        favIcon.setContentDescription("已收藏");
                        row.addView(favIcon, dp(22), dp(22));
                        gap(row, 6);
                    }
                    TextView delayView = latencyLabel(() -> dial.testNode(idOrName));
                    showLatency(delayView, idOrName);
                    row.addView(delayView);
                } else {
                    Core.GroupHit hit = dial.groupHit(idOrName);
                    String badge = (hit != null && hit.delayMs > 0) ? hit.delayMs + " ms" : "策略组";
                    TextView tag = label(badge, 12, MINT, true);
                    pad(tag, 8, 0);
                    row.addView(tag);
                }
                click(row, () -> {
                    if (isGroup) dial.selectGroup(idOrName);
                    else dial.select(idOrName);
                    if (holder[0] != null) holder[0].dismiss();
                });
                add(wrap, row, 6);
                return wrap;
            }
        };
        pickerList.setAdapter(adapter);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(MATCH_PARENT, dp(340));
        lp.topMargin = dp(8);
        body.addView(pickerList, lp);

        Runnable rebuild = () -> {
            items.clear();
            String q = query.getText().toString().trim().toLowerCase(Locale.ROOT);
            JSONArray groups = dial.groups();
            for (int i = 0; i < groups.length(); i++) {
                JSONObject g = groups.optJSONObject(i);
                if (g == null) continue;
                String gId = g.optString("id");
                String gName = g.optString("name");
                if (!q.isEmpty() && !gName.toLowerCase(Locale.ROOT).contains(q)) continue;
                String mode = "url-test".equals(g.optString("mode")) ? "自动测速" : "故障转移";
                Core.GroupHit hit = dial.groupHit(gId);
                String sub = "策略组 · " + mode + (hit != null && !hit.nodeName.isEmpty() ? " · " + dial.displayNodeName(hit.nodeName) : "");
                items.add(new String[]{"G", gId, gName, sub, "0"});
            }
            Set<String> favs = dial.favorites();
            List<String[]> favNodes = new ArrayList<>();
            List<String[]> otherNodes = new ArrayList<>();
            JSONArray nodes = dial.nodes();
            for (int i = 0; i < nodes.length(); i++) {
                JSONObject n = nodes.optJSONObject(i);
                if (n == null) continue;
                String raw = n.optString("name");
                String type = n.optString("type");
                String shown = dial.displayNodeName(raw);
                if (!q.isEmpty() && !(raw + " " + shown + " " + type).toLowerCase(Locale.ROOT).contains(q)) continue;
                boolean fav = favs.contains(raw);
                String[] row = {"N", raw, shown, type, fav ? "1" : "0"};
                if (fav) favNodes.add(row);
                else otherNodes.add(row);
            }
            items.addAll(favNodes);
            items.addAll(otherNodes);
            adapter.notifyDataSetChanged();
        };
        query.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            public void onTextChanged(CharSequence s, int start, int before, int count) {}
            public void afterTextChanged(Editable s) { rebuild.run(); }
        });
        rebuild.run();

        final boolean[] autoProbed = { false };
        if (!dial.locked() && dial.remaining == 0) {
            List<String> untested = new ArrayList<>();
            for (String[] entry : items) {
                if ("N".equals(entry[0]) && dial.latency(entry[1]) == null) {
                    untested.add(entry[1]);
                    if (untested.size() >= 12) break;
                }
            }
            if (!untested.isEmpty()) {
                autoProbed[0] = true;
                dial.test(untested);
            }
        }

        AlertDialog dialog = themed(dialogBuilder()
                .setTitle("切换节点")
                .setView(body)
                .setNeutralButton("全部节点", (d, w) -> go(1))
                .setNegativeButton("关闭", null)
                .create());
        holder[0] = dialog;
        quickNodeRefresh = adapter::notifyDataSetChanged;
        dialog.setOnDismissListener(d -> {
            if (quickNodeRefresh != null) quickNodeRefresh = null;
            if (autoProbed[0] && dial.remaining > 0) dial.stopTests();
        });
        dialog.show();
    }

    private void diagnostics() {
        PowerManager power = getSystemService(PowerManager.class);
        boolean unrestricted = power != null && power.isIgnoringBatteryOptimizations(getPackageName());
        String status = !dial.connected() ? "未连接" : dial.health.isEmpty() ? "已连接，暂无检测结果" : dial.health;
        String target = Uri.parse(Dial.PROBES[dial.probeIndex()]).getHost();
        String report = status + " · " + dial.activeDisplayLabel()
                + "\n已选应用 " + dial.apps().size() + " 个，关联 " + dial.activeDeps().size() + " 个"
                + "\n电池优化" + (unrestricted ? "已豁免" : "未豁免")
                + "\n测速目标 " + target
                + "\n策略组沿用内核探测结果\n\n最近事件\n" + dial.history();
        AlertDialog.Builder dialog = dialogBuilder().setTitle("连接诊断").setMessage(report)
                .setNegativeButton("关闭", null)
                .setNeutralButton("测速地址", (d, w) -> dialogBuilder()
                    .setTitle("单节点测速和连接检测")
                    .setSingleChoiceItems(new String[]{"Google 静态资源", "Cloudflare", "Google"},
                        dial.probeIndex(), (choice, index) -> {
                            choice.dismiss();
                            if (index != dial.probeIndex()) dial.changeProbe(index);
                        }).show());
        if (dial.connected()) dialog.setPositiveButton("重新检测", (d, w) -> {
            if (!dial.locked()) dial.serial.execute(dial::checkHealth);
        });
        dialog.show();
    }

    private void connect() {
        Tunnel current = dial.service;
        if (current != null) { current.disconnect(); return; }
        if (dial.locked()) return;
        if (dial.node().isEmpty()) { go(3); return; }
        if (dial.apps().isEmpty()) { go(2); return; }
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                != PackageManager.PERMISSION_GRANTED && !getPreferences(0).getBoolean("asked", false)) {
            getPreferences(0).edit().putBoolean("asked", true).apply();
            requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, NOTIFY);
        } else authorize();
    }
    @Override public void onRequestPermissionsResult(int id, String[] permissions, int[] granted) {
        super.onRequestPermissionsResult(id, permissions, granted);
        if (id == NOTIFY) authorize();
    }
    private void authorize() {
        try {
            Intent request = VpnService.prepare(this);
            if (request != null) startActivityForResult(request, VPN);
            else startVpn();
        } catch (Exception e) { dial.hint("当前设备无法发起 VPN 授权"); }
    }
    private void startVpn() {
        if (!dial.locked() && dial.service == null)
            startForegroundService(new Intent(this, Tunnel.class));
    }
    @Override protected void onActivityResult(int code, int result, Intent data) {
        super.onActivityResult(code, result, data);
        if (code == VPN) {
            if (result == RESULT_OK) startVpn(); else dial.hint("未授权 VPN，连接已取消");
        } else if (code == DOCUMENT && result == RESULT_OK && data != null && data.getData() != null)
            edit(null, data.getData());
        else if (code == INSTALL_PERM) {
            if (pendingInstall && getPackageManager().canRequestPackageInstalls()) {
                pendingInstall = false;
                dial.applyUpdate();
            } else {
                pendingInstall = false;
                dial.hint("未授予安装权限，更新已取消");
            }
        }
    }

    private void subscriptions() {
        int count = dial.profiles().length();
        add(content, label(dial.locked() ? dial.busy : "共 " + count + " 个订阅", 13, SUB, false), 3);
        if (count == 0) {
            LinearLayout empty = card(false, false);
            add(empty, label("添加订阅", 20, TEXT, true), 0);
            add(empty, label("支持远程订阅链接或本地 YAML 文件", 14, SUB, false), 8);
            add(empty, action("添加订阅链接", true, () -> edit(null, null)), 20);
            add(empty, action("从文件导入", false, this::pickFile), 10);
            add(content, empty, 20);
        }
        for (int i = 0; i < count; i++) {
            JSONObject p = dial.profiles().optJSONObject(i);
            String name = p.optString("name"), id = p.optString("id"), url = p.optString("url");
            boolean active = id.equals(dial.current());
            boolean valid = p.has("cache");
            LinearLayout item = card(false, active);
            LinearLayout title = box(true);
            flex(title, line(name, 18, TEXT, true));
            if (active) title.addView(label("当前", 13, MINT, true));
            else if (valid) title.addView(loading(action("使用", false, () -> dial.choose(id)), dial.working("use:" + id)));
            add(item, title, 0);
            String host = url.isEmpty() ? "本地文件" : Uri.parse(url).getHost();
            add(item, line(host + "  ·  " + (valid ? p.optJSONArray("nodes").length()+" 个节点" : "尚无节点"), 14, SUB, false), 8);
            if (valid) add(item, line("上次更新  " + new SimpleDateFormat("MM-dd HH:mm", Locale.CHINA)
                    .format(new Date(p.optLong("updated"))), 13, SUB, false), 5);
            JSONObject usage = p.optJSONObject("usage");
            if (usage != null) addUsageBlock(item, usage);
            if (p.has("issue")) add(item, label(p.optString("issue") + (valid ? "，沿用缓存" : "，可重试"), 13, WARN, false), 9);
            LinearLayout actions = box(true);
            if (!url.isEmpty()) {
                flex(actions, loading(action("更新", false, () -> dial.refresh(id, name, url)), dial.working("refresh:" + id)));
                gap(actions, 8);
                flex(actions, action("编辑", false, () -> edit(p, null)));
                gap(actions, 8);
            }
            TextView delete = action("删除", false, () -> dialogBuilder()
                    .setTitle("删除订阅？").setMessage("将移除「" + name + "」及其本机节点缓存。")
                    .setPositiveButton("删除", (d, which) -> dial.remove(id)).setNegativeButton("取消", null).show());
            delete.setTextColor(WARN);
            flex(actions, loading(delete, dial.working("delete:" + id)));
            add(item, actions, 15);
            add(content, item, 13);
        }
        if (count > 0) {
            int hours = dial.refreshHours();
            add(content, action("当前远程订阅自动更新 · " + (hours == 0 ? "关闭" : "每 " + hours + " 小时"), false, () ->
                dialogBuilder().setTitle("在连接页空闲且 VPN 断开时更新")
                    .setItems(new String[]{"关闭", "每 6 小时", "每 12 小时", "每 24 小时"}, (dialog, index) -> {
                        dial.setRefreshHours(new int[]{0, 6, 12, 24}[index]);
                        render();
                    }).show()), 16);
        }
    }

    private String usageBrief(JSONObject usage) {
        if (usage == null) return "";
        long total = usage.optLong("total", 0);
        if (total <= 0) return "";
        long used = usage.optLong("upload", 0) + usage.optLong("download", 0);
        long remain = Math.max(0L, total - used);
        return "剩余 " + Dial.formatBytes(remain);
    }

    private void addUsageBlock(LinearLayout parent, JSONObject usage) {
        long upload = usage.optLong("upload", 0);
        long download = usage.optLong("download", 0);
        long total = usage.optLong("total", 0);
        long expire = usage.optLong("expire", 0);
        long used = upload + download;
        boolean expired = expire > 0 && expire * 1000L < System.currentTimeMillis();
        boolean low = total > 0 && (used >= total || used * 100L / total >= 85);
        int color = (expired || low) ? WARN : MINT;

        StringBuilder sb = new StringBuilder();
        if (total > 0) {
            long remain = Math.max(0L, total - used);
            sb.append(used >= total ? "流量已用尽" : "剩余 " + Dial.formatBytes(remain));
            sb.append("  ·  已用 ").append(Dial.formatBytes(used)).append(" / ").append(Dial.formatBytes(total));
        } else if (used > 0) {
            sb.append("已用 ").append(Dial.formatBytes(used));
        }
        if (expire > 0) {
            if (sb.length() > 0) sb.append("  ·  ");
            String date = new SimpleDateFormat("yyyy-MM-dd", Locale.CHINA).format(new Date(expire * 1000L));
            sb.append(expired ? "已过期 " : "到期 ").append(date);
        }
        if (sb.length() == 0) return;
        add(parent, label(sb.toString(), 13, color, true), 8);

        if (total > 0) {
            float ratio = Math.min(1f, Math.max(0f, (float) used / (float) total));
            LinearLayout track = box(true);
            track.setBackground(shape(INSET, 4, 0));
            View fill = new View(this);
            fill.setBackground(shape(color, 4, 0));
            View rest = new View(this);
            track.addView(fill, new LinearLayout.LayoutParams(0, dp(5), ratio));
            track.addView(rest, new LinearLayout.LayoutParams(0, dp(5), Math.max(0f, 1f - ratio)));
            add(parent, track, 6);
        }
    }

    private void pickFile() {
        try {
            startActivityForResult(new Intent(Intent.ACTION_OPEN_DOCUMENT)
                    .addCategory(Intent.CATEGORY_OPENABLE).setType("*/*"), DOCUMENT);
        } catch (ActivityNotFoundException e) { dial.hint("设备没有可用的文件选择器"); }
    }

    private void edit(JSONObject p, Uri file) {
        if (dial.locked()) return;
        LinearLayout form = box(false);
        pad(form, 22, 10);
        EditText name = input("订阅名称 · 选填");
        EditText url = input("https://…");
        url.setInputType(InputType.TYPE_CLASS_TEXT | InputType.TYPE_TEXT_VARIATION_URI | InputType.TYPE_TEXT_FLAG_NO_SUGGESTIONS);
        url.setImportantForAutofill(View.IMPORTANT_FOR_AUTOFILL_NO_EXCLUDE_DESCENDANTS);
        if (p != null) { name.setText(p.optString("name")); url.setText(p.optString("url")); }
        add(form, name, 8);
        if (file == null) {
            add(form, url, 12);
            add(form, action("从剪贴板粘贴", false, () -> {
                ClipboardManager clipboard = getSystemService(ClipboardManager.class);
                ClipData clip = clipboard == null ? null : clipboard.getPrimaryClip();
                CharSequence text = clip == null || clip.getItemCount() == 0 ? null : clip.getItemAt(0).getText();
                String address = text == null ? "" : text.toString().trim();
                try {
                    Core.validate(address);
                    url.setText(address);
                    url.setSelection(address.length());
                } catch (Core.Problem invalid) { dial.hint("剪贴板中没有有效的订阅链接"); }
            }), 8);
            add(form, label("建议使用 HTTPS。地址可能包含密钥，请勿分享。", 13, SUB, false), 12);
        }
        AlertDialog dialog = dialogBuilder().setTitle(file != null ? "导入文件" : p == null ? "添加订阅" : "编辑订阅")
                .setView(form).setPositiveButton(file == null ? "保存并更新" : "导入", null)
                .setNegativeButton("取消", null).create();
        dialog.getWindow().addFlags(WindowManager.LayoutParams.FLAG_SECURE);
        dialog.show();
        dialog.getButton(DialogInterface.BUTTON_POSITIVE).setOnClickListener(v -> {
            String link = url.getText().toString().trim();
            String title = name.getText().toString().trim();
            if (file == null) {
                try { Core.validate(link); }
                catch (Core.Problem e) { url.setError(e.getMessage()); return; }
            }
            if (title.isEmpty()) title = file == null ? Uri.parse(link).getHost() : "本地订阅 " + (dial.profiles().length()+1);
            if (p == null) dial.add(title, link, file);
            else dial.refresh(p.optString("id"), title, link);
            dialog.dismiss();
        });
    }

    private String summary() {
        if (tab == 1) return dial.nodes().length() + " 个节点  ·  点击切换，点右侧测延迟";
        int depCount = dial.activeDeps().size();
        return "已存 " + dial.library().size() + " · 开启 " + dial.apps().size() + " · 关联 " + depCount;
    }
    private void testVisible() {
        if (dial.remaining != 0) { dial.stopTests(); return; }
        if (rows == null) return;
        List<String> targets = new ArrayList<>();
        for (AppInfo info : rows.visible) targets.add(info.name);
        dial.test(targets);
    }

    private String testText() {
        return dial.remaining > 0 ? "停止 · 剩余 " + dial.remaining :
                (search.isEmpty() ? "全部测速" : "测速筛选结果");
    }
    private TextView latencyLabel(Runnable onTap) {
        TextView v = action("", false, onTap);
        v.setBackground(shape(INSET, 10, LINE));
        v.setTextSize(12);
        v.setMinWidth(dp(58));
        v.setMinHeight(dp(34));
        v.setGravity(Gravity.CENTER);
        pad(v, 10, 5);
        return v;
    }

    private void showLatency(TextView view, String name) {
        Integer ms = dial.latency(name);
        loading(view, Integer.valueOf(0).equals(ms));
        view.setText(ms == null ? "测速" : ms == 0 ? "检测中" : ms < 0 ? "超时" : ms + " ms");
        view.setTextColor(ms == null || ms == 0 ? SUB : ms < 0 || ms > 500 ? WARN : MINT);
    }

    private void showActiveLatency(TextView view) {
        if (!dial.selectedGroupId().isEmpty()) {
            loading(view, false);
            Integer ms = dial.activeDelay();
            view.setText(ms == null ? "策略组" : ms + " ms");
            view.setTextColor(ms == null ? MINT : ms > 500 ? WARN : MINT);
            return;
        }
        showLatency(view, dial.node());
        if ("检测中".equals(dial.health)) loading(view, true);
    }

    private void picker() {
        headline = label(summary(), 13, SUB, false);
        add(content, headline, 1);
        if (tab == 1 && dial.nodes().length() == 0) {
            testButton.setVisibility(View.GONE);
            headline.setText("还没有可用节点");
            add(content, action("前往订阅页导入节点", true, () -> go(3)), 20);
            return;
        }
        if (tab == 1 && !lastNodeProfile.equals(dial.current())) {
            if (!lastNodeProfile.isEmpty()) {
                search = queries[1] = "";
                positions[1] = offsets[1] = 0;
            }
            nodeVisited = false;
            lastNodeProfile = dial.current();
        }
        EditText filter = input(tab == 1 ? "搜索节点或协议" : "搜索应用或包名");
        filter.setText(search);
        LinearLayout tools = box(true);
        flex(tools, filter);
        TextView clear = action("清空", false, () -> filter.setText(""));
        clear.setVisibility(search.isEmpty() ? View.GONE : View.VISIBLE);
        LinearLayout.LayoutParams params = new LinearLayout.LayoutParams(WRAP_CONTENT, dp(48));
        params.leftMargin = dp(6);
        tools.addView(clear, params);
        add(content, tools, 12);
        list = new ListView(this);
        list.setDivider(null);
        list.setVerticalScrollBarEnabled(false);
        list.setSelector(new ColorDrawable(0));
        list.setClipToPadding(false);
        list.setPadding(0, 0, 0, dp(96));
        if (tab == 1) {
            strategyHeader = box(false);
            refreshStrategyHeader();
            list.addHeaderView(strategyHeader, null, false);
        }
        rows = new Rows();
        list.setAdapter(rows);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(MATCH_PARENT, 0, 1);
        lp.topMargin = dp(10);
        content.addView(list, lp);
        filter.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s,int start,int count,int after) {}
            public void onTextChanged(CharSequence s,int start,int before,int count) {}
            public void afterTextChanged(Editable s) {
                search = s.toString();
                clear.setVisibility(s.length() == 0 ? View.GONE : View.VISIBLE);
                positions[tab] = offsets[tab] = 0;
                rows.filter();
                list.setSelection(0);
            }
        });
        if (tab == 2) loadApps();
        rows.filter();
        restore();
        if (tab == 1 && !nodeVisited) {
            nodeVisited = true;
            list.setSelection(0);
        }
    }

    // ==================== Strategy Groups ====================

    private void refreshStrategyHeader() {
        if (strategyHeader == null) return;
        strategyHeader.removeAllViews();
        LinearLayout bar = box(true);
        pad(bar, 2, 4);
        flex(bar, line("策略组 · " + dial.presetName(), 14, TEXT, true));
        if (dial.hasOtherPresetGroups()) {
            TextView importBtn = action("从预设添加", false, this::openImportGroupDialog);
            importBtn.setTextSize(12);
            importBtn.setMinHeight(dp(34));
            pad(importBtn, 10, 6);
            bar.addView(loading(importBtn, dial.working("importGroup")));
            gap(bar, 6);
        }
        bar.addView(iconAction(10, false, () -> openStrategyGroupEditor(null), "新建策略组", dial.working("newGroup")));
        add(strategyHeader, bar, 0);

        JSONArray groups = dial.groups();
        String activeId = dial.selectedGroupId();
        for (int i = 0; i < groups.length(); i++) {
            JSONObject g = groups.optJSONObject(i);
            if (g == null) continue;
            String gId = g.optString("id");
            String gName = g.optString("name");
            String mode = "url-test".equals(g.optString("mode")) ? "自动测速" : "故障转移";
            JSONArray members = g.optJSONArray("members");
            int mCount = members == null ? 0 : members.length();
            boolean active = gId.equals(activeId);

            Core.GroupHit hit = dial.groupHit(gId);
            StringBuilder sub = new StringBuilder();
            sub.append(mode).append(" · ").append(mCount).append(" 个节点");
            if (hit != null && !hit.nodeName.isEmpty()) {
                sub.append(" · ").append(dial.displayNodeName(hit.nodeName));
                if (hit.delayMs > 0) sub.append(" · ").append(hit.delayMs).append(" ms");
            } else {
                sub.append(mCount == 0 ? " · 请添加节点" : " · 等待检测");
            }

            LinearLayout item = card(true, active);
            pad(item, 13, 10);
            LinearLayout info = box(false);
            add(info, line(gName + (active ? "  ·  当前" : ""), 15, active ? MINT : TEXT, true), 0);
            add(info, line(sub.toString(), 12, SUB, false), 4);
            flex(item, info);
            if (dial.working("group:" + gId)) item.addView(new ProgressBar(this), dp(20), dp(20));
            click(item, () -> dial.selectGroup(gId));

            TextView editBtn = action("编辑", false, () -> openStrategyGroupEditor(g));
            editBtn.setTextSize(12);
            editBtn.setMinHeight(dp(32));
            pad(editBtn, 9, 5);
            gap(item, 6);
            item.addView(loading(editBtn, dial.working("editGroup:" + gId)));

            TextView delBtn = action("删除", false, () -> dialogBuilder()
                    .setTitle("删除策略组？")
                    .setMessage("确定删除策略组「" + gName + "」？")
                    .setPositiveButton("删除", (d, w) -> dial.deleteGroup(gId))
                    .setNegativeButton("取消", null).show());
            delBtn.setTextColor(WARN);
            delBtn.setTextSize(12);
            delBtn.setMinHeight(dp(32));
            pad(delBtn, 9, 5);
            gap(item, 5);
            item.addView(loading(delBtn, dial.working("removeGroup:" + gId)));

            add(strategyHeader, item, 7);
        }
        if (groups.length() > 0) {
            TextView divider = label("普通节点", 12, SUB, false);
            pad(divider, 2, 10);
            add(strategyHeader, divider, 4);
        }
    }

    private void openImportGroupDialog() {
        if (dial.locked()) { dial.hint("请等待当前操作完成"); return; }
        JSONArray allPresets = dial.presets();
        String curId = dial.currentPresetId();
        List<String> labels = new ArrayList<>();
        List<JSONObject> sources = new ArrayList<>();
        for (int i = 0; i < allPresets.length(); i++) {
            JSONObject p = allPresets.optJSONObject(i);
            if (p == null || curId.equals(p.optString("id"))) continue;
            String pName = p.optString("name");
            JSONArray gs = p.optJSONArray("groups");
            if (gs == null) continue;
            for (int j = 0; j < gs.length(); j++) {
                JSONObject g = gs.optJSONObject(j);
                if (g == null) continue;
                String mode = "url-test".equals(g.optString("mode")) ? "自动测速" : "故障转移";
                JSONArray m = g.optJSONArray("members");
                int cnt = m == null ? 0 : m.length();
                labels.add("[" + pName + "] " + g.optString("name") + " · " + mode + " · " + cnt + " 节点");
                sources.add(g);
            }
        }
        if (sources.isEmpty()) { dial.hint("其他预设暂无策略组"); return; }
        dialogBuilder()
                .setTitle("从其他预设复制")
                .setItems(labels.toArray(new String[0]), (d, which) -> dial.importGroupFromPreset(sources.get(which)))
                .setNegativeButton("取消", null).show();
    }

    private void openStrategyGroupEditor(JSONObject existing) {
        if (dial.locked()) { dial.hint("请等待当前操作完成"); return; }
        boolean isNew = existing == null;
        ScrollView scroll = new ScrollView(this);
        LinearLayout form = box(false);
        pad(form, 18, 10);
        scroll.addView(form);

        form.setFocusableInTouchMode(true);
        EditText nameInput = input("策略组名称");
        if (!isNew) nameInput.setText(existing.optString("name"));
        add(form, nameInput, 4);

        List<JSONObject> members = new ArrayList<>();
        if (!isNew) {
            JSONArray old = existing.optJSONArray("members");
            if (old != null) for (int i = 0; i < old.length(); i++) {
                JSONObject m = old.optJSONObject(i);
                if (m != null) members.add(m);
            }
        }

        MemberList membersContainer = new MemberList(this, dial, scroll, members);
        final String[] mode = { isNew ? "fallback" : ("url-test".equals(existing.optString("mode")) ? "url-test" : "fallback") };
        LinearLayout modeRow = box(true);
        TextView fbChip = action("故障转移", false, null);
        TextView utChip = action("自动测速", false, null);
        Runnable refreshMode = () -> {
            boolean fb = "fallback".equals(mode[0]);
            membersContainer.showMode(fb);
            fbChip.setSelected(fb);
            utChip.setSelected(!fb);
            fbChip.setBackground(shape(fb ? ACTIVE : PANEL, 12, fb ? ACTIVE_LINE : LINE));
            fbChip.setTextColor(fb ? MINT : SUB);
            utChip.setBackground(shape(!fb ? ACTIVE : PANEL, 12, !fb ? ACTIVE_LINE : LINE));
            utChip.setTextColor(!fb ? MINT : SUB);
        };
        click(fbChip, () -> { mode[0] = "fallback"; refreshMode.run(); });
        click(utChip, () -> { mode[0] = "url-test"; refreshMode.run(); });
        flex(modeRow, fbChip);
        gap(modeRow, 8);
        flex(modeRow, utChip);
        refreshMode.run();
        add(form, modeRow, 12);

        LinearLayout memberHeader = box(true);
        flex(memberHeader, label("节点顺序", 13, SUB, false));
        memberHeader.addView(iconAction(10, false, () -> {
            nameInput.clearFocus();
            openCrossSubNodePicker(members, membersContainer::render);
        }, "添加节点", false));
        add(form, memberHeader, 14);
        add(form, membersContainer, 6);

        AlertDialog dialog = dialogBuilder()
                .setTitle(isNew ? "新建策略组" : "编辑策略组")
                .setView(scroll)
                .setPositiveButton("保存", null)
                .setNegativeButton("取消", null).create();
        dialog.show();
        dialog.getButton(DialogInterface.BUTTON_POSITIVE).setOnClickListener(v -> {
            String title = nameInput.getText().toString().trim();
            if (title.isEmpty()) { nameInput.setError("请输入名称"); return; }
            if (members.isEmpty()) { dial.hint("请至少添加一个节点"); return; }
            try {
                JSONObject out = new JSONObject()
                        .put("id", isNew ? UUID.randomUUID().toString() : existing.getString("id"))
                        .put("name", title)
                        .put("mode", mode[0])
                        .put("interval", isNew ? 60 : existing.optInt("interval", 60))
                        .put("tolerance", isNew ? 150 : existing.optInt("tolerance", 150))
                        .put("members", new JSONArray(members));
                dial.saveGroup(out, isNew);
                dialog.dismiss();
            } catch (JSONException e) { dial.hint("保存失败"); }
        });
    }

    private void openCrossSubNodePicker(List<JSONObject> targetMembers, Runnable onChanged) {
        LinearLayout body = box(false);
        pad(body, 16, 10);

        final String[] subFilter = { "" };
        final String[] query = { "" };
        Set<String> selectedKeys = new LinkedHashSet<>();
        for (JSONObject m : targetMembers) selectedKeys.add(m.optString("subId") + "\0" + m.optString("name"));

        HorizontalScrollView subScroll = new HorizontalScrollView(this);
        subScroll.setHorizontalScrollBarEnabled(false);
        LinearLayout subChips = box(true);
        subScroll.addView(subChips);
        add(body, subScroll, 0);

        EditText searchBox = input("搜索节点或协议");
        add(body, searchBox, 8);

        LinearLayout selectBar = box(true);
        TextView selectedCountView = label("已选 " + selectedKeys.size() + " 个", 12, SUB, false);
        flex(selectBar, selectedCountView);
        TextView toggleAllBtn = action("全选", false, null);
        toggleAllBtn.setTextSize(12);
        toggleAllBtn.setMinHeight(dp(32));
        pad(toggleAllBtn, 10, 5);
        selectBar.addView(toggleAllBtn);
        add(body, selectBar, 8);

        ListView listScroll = new ListView(this);
        listScroll.setDivider(null);
        listScroll.setVerticalScrollBarEnabled(false);
        listScroll.setSelector(new ColorDrawable(0));
        List<String[]> matches = new ArrayList<>();
        Runnable updateCount = () -> {
            selectedCountView.setText("已选 " + selectedKeys.size() + " 个 · 当前 " + matches.size() + " 个");
            boolean allSelected = !matches.isEmpty();
            for (String[] item : matches) {
                if (!selectedKeys.contains(item[0])) { allSelected = false; break; }
            }
            toggleAllBtn.setText(allSelected ? "取消全选" : "全选");
            toggleAllBtn.setEnabled(!matches.isEmpty());
        };
        BaseAdapter adapter = new BaseAdapter() {
            public int getCount() { return Math.max(1, matches.size()); }
            public String[] getItem(int i) { return matches.isEmpty() ? null : matches.get(i); }
            public long getItemId(int i) { return i; }
            public View getView(int i, View recycled, ViewGroup parent) {
                String[] item = getItem(i);
                if (item == null) {
                    TextView empty = label("没有匹配的可用节点", 13, SUB, false);
                    pad(empty, 8, 18);
                    return empty;
                }
                boolean checked = selectedKeys.contains(item[0]);
                LinearLayout wrap = box(false);
                LinearLayout row = card(true, checked);
                pad(row, 13, 10);

                LinearLayout info = box(false);
                add(info, line(item[1], 14, checked ? MINT : TEXT, true), 0);
                if (!item[2].isEmpty()) add(info, line(item[2], 12, SUB, false), 3);
                flex(row, info);
                gap(row, 10);

                ImageView checkIcon = new ImageView(MainActivity.this);
                checkIcon.setScaleType(ImageView.ScaleType.CENTER);
                checkIcon.setBackground(shape(checked ? MINT : INSET, 7, checked ? 0 : LINE));
                checkIcon.setImageDrawable(checked ? iconDrawable(4, 14, BG) : null);
                row.addView(checkIcon, dp(22), dp(22));

                click(row, () -> {
                    if (selectedKeys.contains(item[0])) selectedKeys.remove(item[0]);
                    else selectedKeys.add(item[0]);
                    updateCount.run();
                    notifyDataSetChanged();
                });
                add(wrap, row, 6);
                return wrap;
            }
        };
        listScroll.setAdapter(adapter);
        click(toggleAllBtn, () -> {
            boolean allSelected = !matches.isEmpty();
            for (String[] item : matches) {
                if (!selectedKeys.contains(item[0])) { allSelected = false; break; }
            }
            if (allSelected) {
                for (String[] item : matches) selectedKeys.remove(item[0]);
            } else {
                for (String[] item : matches) selectedKeys.add(item[0]);
            }
            updateCount.run();
            adapter.notifyDataSetChanged();
        });
        LinearLayout.LayoutParams listLp = new LinearLayout.LayoutParams(MATCH_PARENT, dp(320));
        listLp.topMargin = dp(8);
        body.addView(listScroll, listLp);

        JSONArray allProfiles = dial.profiles();
        final Runnable[] renderNodes = new Runnable[1];
        final Runnable[] renderChips = new Runnable[1];

        renderChips[0] = () -> {
            subChips.removeAllViews();
            List<String[]> choices = new ArrayList<>();
            choices.add(new String[]{"", "全部订阅"});
            for (int i = 0; i < allProfiles.length(); i++) {
                JSONObject p = allProfiles.optJSONObject(i);
                if (p != null && p.has("cache")) choices.add(new String[]{p.optString("id"), p.optString("name")});
            }
            for (String[] c : choices) {
                boolean on = c[0].equals(subFilter[0]);
                TextView chip = action(c[1], false, () -> {
                    subFilter[0] = c[0];
                    renderChips[0].run();
                    renderNodes[0].run();
                });
                chip.setTextSize(12);
                chip.setMinHeight(dp(32));
                pad(chip, 10, 5);
                chip.setBackground(shape(on ? ACTIVE : PANEL, 10, on ? ACTIVE_LINE : LINE));
                chip.setTextColor(on ? MINT : SUB);
                subChips.addView(chip);
                gap(subChips, 6);
            }
        };

        renderNodes[0] = () -> {
            matches.clear();
            String q = query[0].trim().toLowerCase(Locale.ROOT);
            for (int i = 0; i < allProfiles.length(); i++) {
                JSONObject p = allProfiles.optJSONObject(i);
                if (p == null || !p.has("cache")) continue;
                String sId = p.optString("id");
                String sName = p.optString("name");
                if (!subFilter[0].isEmpty() && !subFilter[0].equals(sId)) continue;
                JSONArray nList = p.optJSONArray("nodes");
                if (nList == null) continue;
                for (int j = 0; j < nList.length(); j++) {
                    JSONObject n = nList.optJSONObject(j);
                    if (n == null) continue;
                    String nName = n.optString("name");
                    String nType = n.optString("type");
                    String shownName = dial.displayNodeName(nName);
                    if (!q.isEmpty() && !(nName + " " + shownName + " " + nType + " " + sName).toLowerCase(Locale.ROOT).contains(q)) continue;
                    String key = sId + "\0" + nName;
                    String meta = nType + (allProfiles.length() > 1 ? (nType.isEmpty() ? "" : " · ") + sName : "");
                    matches.add(new String[]{key, shownName, meta});
                }
            }
            updateCount.run();
            adapter.notifyDataSetChanged();
            listScroll.setSelection(0);
        };

        searchBox.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int a, int b, int c) {}
            public void onTextChanged(CharSequence s, int a, int b, int c) {}
            public void afterTextChanged(Editable s) {
                query[0] = s.toString();
                handler.removeCallbacks(renderNodes[0]);
                handler.postDelayed(renderNodes[0], 150);
            }
        });

        renderChips[0].run();
        renderNodes[0].run();

        dialogBuilder()
                .setTitle("选择节点")
                .setView(body)
                .setPositiveButton("确定", (d, w) -> {
                    Set<String> existingSet = new HashSet<>();
                    for (JSONObject m : targetMembers) existingSet.add(m.optString("subId") + "\0" + m.optString("name"));
                    // Remove unchecked items, append newly checked items preserving order.
                    targetMembers.removeIf(m -> !selectedKeys.contains(m.optString("subId") + "\0" + m.optString("name")));
                    for (String k : selectedKeys) {
                        if (existingSet.contains(k)) continue;
                        int sep = k.indexOf('\0');
                        if (sep <= 0) continue;
                        try {
                            targetMembers.add(new JSONObject()
                                    .put("subId", k.substring(0, sep))
                                    .put("name", k.substring(sep + 1)));
                        } catch (JSONException ignored) {}
                    }
                    onChanged.run();
                })
                .setNegativeButton("取消", null).show();
    }

    // ==================== Preset Switcher & Manager ====================

    private void openPresetManager() {
        if (dial.locked() || !scanning.isEmpty()) { dial.hint("请等待当前操作完成"); return; }
        JSONArray all = dial.presets();
        String currentId = dial.currentPresetId();

        ScrollView scroll = new ScrollView(this);
        LinearLayout body = box(false);
        pad(body, 18, 10);
        scroll.addView(body);

        AlertDialog dialog = dialogBuilder()
                .setTitle("切换预设")
                .setView(scroll)
                .setPositiveButton("＋ 新建预设", (d, w) -> openCreatePresetDialog())
                .setNegativeButton("关闭", null)
                .create();

        for (int i = 0; i < all.length(); i++) {
            JSONObject p = all.optJSONObject(i);
            String id = p.optString("id");
            String name = p.optString("name");
            JSONArray pApps = p.optJSONArray("apps");
            int count = pApps == null ? 0 : pApps.length();
            JSONArray pGroups = p.optJSONArray("groups");
            int gCount = pGroups == null ? 0 : pGroups.length();
            boolean active = id.equals(currentId);

            LinearLayout item = card(true, active);
            pad(item, 14, 12);
            LinearLayout info = box(false);
            add(info, line(name + (active ? "  ·  当前" : ""), 15, active ? MINT : TEXT, true), 0);
            add(info, line("已选 " + count + " 个应用 · " + gCount + " 个策略组", 12, SUB, false), 3);
            flex(item, info);
            click(item, () -> {
                dialog.dismiss();
                if (!active) {
                    if (dial.connected() && dial.presetEmpty(id)) {
                        dialogBuilder().setTitle("切换后将断开连接")
                                .setMessage("「" + name + "」还没有选择应用，切换后将停止 VPN。")
                                .setPositiveButton("断开并切换", (d, w) -> dial.switchPreset(id, true))
                                .setNegativeButton("取消", null).show();
                    } else dial.switchPreset(id, false);
                }
            });

            TextView renameBtn = action("改名", false, () -> {
                dialog.dismiss();
                openRenamePresetDialog(id, name);
            });
            renameBtn.setMinHeight(dp(34));
            pad(renameBtn, 10, 6);
            gap(item, 8);
            item.addView(renameBtn);

            if (all.length() > 1) {
                TextView delBtn = action("删除", false, () -> {
                    dialog.dismiss();
                    dialogBuilder()
                            .setTitle("删除预设？")
                            .setMessage("将删除预设「" + name + "」及其独立依赖设置。全局依赖仍会保留。")
                            .setPositiveButton("删除", (d2, w2) -> dial.deletePreset(id))
                            .setNegativeButton("取消", null).show();
                });
                delBtn.setTextColor(WARN);
                delBtn.setMinHeight(dp(34));
                pad(delBtn, 10, 6);
                gap(item, 6);
                item.addView(delBtn);
            }
            add(body, item, 8);
        }
        dialog.show();
    }

    private void openCreatePresetDialog() {
        LinearLayout form = box(false);
        pad(form, 20, 10);
        EditText nameInput = input("预设名称");
        CheckBox copyBox = new CheckBox(this);
        copyBox.setText("复制当前预设「" + dial.presetName() + "」的应用、线路与策略组");
        copyBox.setTextColor(SUB);
        add(form, nameInput, 6);
        add(form, copyBox, 12);
        copyBox.setChecked(!dial.library().isEmpty() || dial.groups().length() > 0);
        CheckBox switchBox = new CheckBox(this);
        switchBox.setText("创建后立即切换");
        switchBox.setTextColor(SUB);
        add(form, switchBox, 6);
        if (dial.connected()) {
            add(form, label("连接期间不能直接切换到空预设。", 13, SUB, false), 4);
            switchBox.setEnabled(copyBox.isChecked());
            copyBox.setOnCheckedChangeListener((v, checked) -> {
                switchBox.setEnabled(checked);
                if (!checked) switchBox.setChecked(false);
            });
        }

        AlertDialog dialog = dialogBuilder()
                .setTitle("新建预设")
                .setView(form)
                .setPositiveButton("创建", null)
                .setNegativeButton("取消", null)
                .create();
        dialog.show();
        dialog.getButton(DialogInterface.BUTTON_POSITIVE).setOnClickListener(v -> {
            String name = nameInput.getText().toString().trim();
            if (name.isEmpty()) { nameInput.setError("请输入名称"); return; }
            if (duplicateName(name, "")) { nameInput.setError("已有同名预设"); return; }
            dial.createPreset(name, copyBox.isChecked(), switchBox.isChecked());
            dialog.dismiss();
        });
    }

    private boolean duplicateName(String name, String except) {
        JSONArray all = dial.presets();
        for (int i = 0; i < all.length(); i++) {
            JSONObject p = all.optJSONObject(i);
            if (!except.equals(p.optString("id")) && name.equalsIgnoreCase(p.optString("name"))) return true;
        }
        return false;
    }

    private void openRenamePresetDialog(String id, String currentName) {
        LinearLayout form = box(false);
        pad(form, 20, 10);
        EditText nameInput = input("新的预设名称");
        nameInput.setText(currentName);
        nameInput.setSelection(currentName.length());
        add(form, nameInput, 6);

        AlertDialog dialog = dialogBuilder()
                .setTitle("重命名预设")
                .setView(form)
                .setPositiveButton("保存", null)
                .setNegativeButton("取消", null)
                .create();
        dialog.show();
        dialog.getButton(DialogInterface.BUTTON_POSITIVE).setOnClickListener(v -> {
            String name = nameInput.getText().toString().trim();
            if (name.isEmpty()) { nameInput.setError("请输入名称"); return; }
            if (duplicateName(name, id)) { nameInput.setError("已有同名预设"); return; }
            dial.renamePreset(id, name);
            dialog.dismiss();
        });
    }

    // ==================== Per-App Dependency Config ====================

    static final class AppInfo {
        String name, pkg;
        Drawable icon;
        AppInfo(String name, String pkg, Drawable icon) {
            this.name = name; this.pkg = pkg; this.icon = icon;
        }
    }

    private boolean hasUnlistedSelected() {
        if (applications == null) return false;
        Set<String> listed = new HashSet<>();
        for (AppInfo a : applications) listed.add(a.pkg);
        for (String pkg : dial.effectiveApps()) if (!listed.contains(pkg)) return true;
        return false;
    }

    String appLabel(String pkg) {
        try {
            PackageManager pm = getPackageManager();
            return pm.getApplicationLabel(pm.getApplicationInfo(pkg, 0)).toString();
        } catch (Exception e) { return pkg; }
    }

    void packageDetails(String pkg, String info) {
        dialogBuilder().setTitle(appLabel(pkg)).setMessage(info + "\n\n" + pkg)
                .setPositiveButton("知道了", null).show();
    }

    private String ownerNames(String pkg) {
        List<String> names = new ArrayList<>();
        for (String owner : dial.owners(pkg)) names.add(appLabel(owner));
        return String.join("、", names);
    }

    private void chooseApp(AppInfo app) {
        if (dial.locked() || !scanning.isEmpty()) { dial.hint("请等待当前操作完成"); return; }
        if (!dial.library().contains(app.pkg)) {
            if (dial.activeDeps().contains(app.pkg)) {
                dialogBuilder().setTitle(app.name + " · 关联中")
                    .setMessage("当前跟随 " + ownerNames(app.pkg) + "。添加到我的应用后，独立开关优先，默认关闭。")
                    .setPositiveButton("添加并关闭", (d,w) -> dial.saveApp(app.pkg,true,""))
                    .setNegativeButton("取消",null).show();
            } else dial.saveApp(app.pkg,true,"");
            return;
        }
        if (!dial.apps().contains(app.pkg)) activate(app);
        else if (dial.connected() && dial.apps().size() == 1)
            dialogBuilder().setTitle("关闭最后一个应用？")
                .setMessage("VPN 将断开，应用和线路设置会保留。").setNegativeButton("取消", null)
                .setPositiveButton("关闭并断开", (d,w) -> dial.setAppSelected(app.pkg, false)).show();
        else dial.setAppSelected(app.pkg, false);
    }

    private void manageApp(AppInfo app) {
        if (!dial.library().contains(app.pkg)) { chooseApp(app); return; }
        String[] options = {"选择线路 · " + routeLabel(app.pkg), "管理关联依赖", "查看包名", "从我的应用移除", "诊断应用线路"};
        dialogBuilder().setTitle(app.name).setItems(options, (d,i) -> {
            if (i == 0) pickRoute(app);
            if (i == 1) openDepsEditor(app);
            if (i == 2) packageDetails(app.pkg, routeLabel(app.pkg));
            if (i == 4) {
                if (!rows.routes.containsKey(dial.route(app.pkg))) { dial.hint("线路失效，请重新选择"); return; }
                String route = routeLabel(app.pkg);
                dial.diagnoseApp(app.pkg, report -> {
                    if (isFinishing() || isDestroyed() || dial.listener != this) return;
                    dialogBuilder().setTitle(app.name + " · " + route).setMessage(report)
                        .setPositiveButton("关闭", null).show();
                });
            }
            if (i == 3) dialogBuilder().setTitle("移除 " + app.name + "？")
                .setMessage("将清除该应用的独立线路。若有其他主应用关联它，将恢复跟随关联来源。")
                .setNegativeButton("取消",null).setPositiveButton("移除",(a,b) -> dial.saveApp(app.pkg,false,"")).show();
        }).show();
    }

    private Map<String,String> choices() {
        Map<String,String> map = new LinkedHashMap<>();
        map.put("", "跟随全局");
        JSONArray groups = dial.groups();
        for (int i=0; i<groups.length(); i++) {
            JSONObject g = groups.optJSONObject(i);
            map.put(Core.groupWireName(g.optString("id")), "策略组 · " + g.optString("name"));
        }
        JSONArray profiles = dial.profiles();
        for (int i=0; i<profiles.length(); i++) {
            JSONObject p = profiles.optJSONObject(i);
            JSONArray nodes = p.optJSONArray("nodes");
            if (nodes == null) continue;
            String id = p.optString("id");
            for (int j=0; j<nodes.length(); j++) {
                String name = nodes.optJSONObject(j).optString("name");
                map.put(Core.prefixFor(id)+name, dial.profileName(id)+" / "+dial.displayNodeName(name));
            }
        }
        return map;
    }

    private String routeLabel(String pkg) {
        return (dial.ruleMode(pkg) ? "规则代理 · " : "全局代理 · ") + rows.routes.getOrDefault(dial.route(pkg), "线路失效 · 已阻断");
    }

    private void pickRoute(AppInfo app) {
        String current = dial.route(app.pkg);
        String[] selected = {current};
        Map<String,String> choices = choices();
        List<String> keys = new ArrayList<>();
        LinearLayout layout = box(false);
        pad(layout, 16, 10);
        CheckBox mode = new CheckBox(this);
        mode.setText("规则代理 · 国内及局域网直连");
        mode.setChecked(dial.ruleMode(app.pkg));
        add(layout, mode, 0);
        EditText query = input("搜索订阅、节点或策略组");
        add(layout, query, 0);
        ListView list = new ListView(this);
        layout.addView(list, MATCH_PARENT, dp(270));
        ArrayAdapter<String> labels = new ArrayAdapter<>(this,android.R.layout.simple_list_item_single_choice);
        list.setChoiceMode(ListView.CHOICE_MODE_SINGLE);
        list.setAdapter(labels);
        list.setOnItemClickListener((v,row,index,id) -> selected[0] = keys.get(index));
        Runnable refresh = () -> {
            String term = query.getText().toString().trim().toLowerCase(Locale.ROOT);
            keys.clear();
            labels.setNotifyOnChange(false);
            labels.clear();
            list.clearChoices();
            for (Map.Entry<String,String> e : choices.entrySet())
                if (e.getKey().isEmpty() || e.getValue().toLowerCase(Locale.ROOT).contains(term)) {
                    keys.add(e.getKey());
                    labels.add(e.getValue());
                }
            labels.notifyDataSetChanged();
            int index = keys.indexOf(selected[0]);
            if (index >= 0) list.setItemChecked(index,true);
        };
        query.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s,int start,int count,int after) {}
            public void onTextChanged(CharSequence s,int start,int before,int count) {}
            public void afterTextChanged(Editable s) { refresh.run(); }
        });
        refresh.run();
        AlertDialog dialog = dialogBuilder().setTitle(app.name + " · 代理线路")
            .setView(layout).setNegativeButton("取消",null)
            .setPositiveButton("保存", (d,w) -> {
                String wire = selected[0];
                if (!wire.equals(current) || mode.isChecked() != dial.ruleMode(app.pkg))
                    dial.saveApp(app.pkg, true, wire, mode.isChecked());
            }).create();
        dialog.show();
    }

    private void activate(AppInfo app) {
        if (dial.hasDepsConfig(app.pkg)) dial.setAppSelected(app.pkg, true);
        else probe(app, true);
    }

    private void openDepsEditor(AppInfo app) { probe(app, false); }

    void openDepsByPackage(String pkg) {
        openDepsEditor(new AppInfo(appLabel(pkg), pkg, null));
    }

    private void probe(AppInfo app, boolean activating) {
        if (dial.locked() || !scanning.isEmpty()) { dial.hint("请等待当前操作完成"); return; }
        scanning = app.pkg;
        updateProgress();
        if (rows != null) rows.notifyDataSetChanged();
        String preset = dial.currentPresetId();
        headline.setText("正在探测 " + app.name + " 的关联组件…");
        new Thread(() -> {
            Map<String,AppDeps.Match> detected;
            try { detected = AppDeps.resolve(this, app.pkg); }
            catch (RuntimeException error) {
                handler.post(() -> {
                    scanning = "";
                    updateProgress();
                    if (tab == 2 && rows != null) rows.filter();
                    dial.hint("关联组件探测失败，请重试");
                });
                return;
            }
            handler.post(() -> {
                scanning = "";
                updateProgress();
                if (tab == 2 && rows != null) rows.notifyDataSetChanged();
                if (isFinishing() || isDestroyed() || dial.listener != this || tab != 2 ||
                        !preset.equals(dial.currentPresetId())) return;
                headline.setText(summary());
                if (activating && detected.isEmpty()) dial.setAppSelected(app.pkg, true);
                else new DependencySheet(this, dial, app, activating, detected).show();
            });
        }, "dep-probe").start();
    }

    private void loadApps() {
        int task = ++loadId;
        loading = true;
        updateProgress();
        new Thread(() -> {
            List<AppInfo> result;
            try { result = readApplications(); }
            catch (RuntimeException error) {
                handler.post(() -> {
                    if (task != loadId || isDestroyed()) return;
                    loading = false;
                    updateProgress();
                    if (tab == 2) headline.setText("读取失败，请重新进入应用页");
                });
                return;
            }
            handler.post(() -> {
                if (task != loadId || isDestroyed()) return;
                loading = false;
                updateProgress();
                applications = result;
                if (tab == 2 && rows != null) {
                    rows.filter();
                    restore();
                }
            });
        }, "launcher-apps").start();
    }

    private List<AppInfo> readApplications() {
        PackageManager pm = getPackageManager();
        Map<String, AppInfo> map = new HashMap<>();
        Set<String> saved = dial.effectiveApps();
        saved.addAll(dial.library());
        Intent intent = new Intent(Intent.ACTION_MAIN).addCategory(Intent.CATEGORY_LAUNCHER);
        for (ResolveInfo info : pm.queryIntentActivities(intent, 0)) {
            String pkg = info.activityInfo.packageName;
            if (!pkg.equals(getPackageName()) && !map.containsKey(pkg))
                map.put(pkg, new AppInfo(info.loadLabel(pm).toString(), pkg, info.loadIcon(pm)));
        }
        for (String pkg : saved) if (!map.containsKey(pkg)) {
            try {
                ApplicationInfo info = pm.getApplicationInfo(pkg, 0);
                map.put(pkg, new AppInfo(info.loadLabel(pm).toString(), pkg, info.loadIcon(pm)));
            } catch (PackageManager.NameNotFoundException missing) {
                map.put(pkg, new AppInfo("已卸载", pkg, pm.getDefaultActivityIcon()));
            }
        }
        List<AppInfo> result = new ArrayList<>(map.values());
        Collator collator = Collator.getInstance(Locale.CHINA);
        result.sort((a, b) -> collator.compare(a.name, b.name));
        return result;
    }

    private final class Rows extends BaseAdapter {
        Map<String,String> routes = Collections.emptyMap();
        final List<AppInfo> visible = new ArrayList<>();
        private Set<String> stars = Collections.emptySet(), mainApps = Collections.emptySet(),
                linked = Collections.emptySet(), library = Collections.emptySet();

        void filter() {
            visible.clear();
            String key = search.trim().toLowerCase(Locale.ROOT);
            if (tab == 1) {
                JSONArray items = dial.nodes();
                stars = dial.favorites();
                for (int i = 0; i < items.length(); i++) {
                    JSONObject p = items.optJSONObject(i);
                    AppInfo node = new AppInfo(p.optString("name"), p.optString("type"), null);
                    if (!matches(node, key)) continue;
                    visible.add(node);
                }
                visible.sort(Comparator.comparingInt(a -> stars.contains(a.name) ? 0 : 1));
                testButton.setText(testText());
            } else if (applications != null) {
                library = dial.library();
                routes = choices();
                mainApps = dial.apps();
                linked = dial.activeDeps();
                for (AppInfo a : applications) {
                    if (matches(a, key)) visible.add(a);
                }
                visible.sort(Comparator.comparingInt(a ->
                        mainApps.contains(a.pkg) ? 0 : library.contains(a.pkg) ? 1 : linked.contains(a.pkg) ? 2 : 3));
            }
            if (visible.isEmpty()) headline.setText(loading && tab == 2 ? "正在读取应用…" : "无匹配结果");
            else headline.setText(tab == 1 ? visible.size() + " / " + dial.nodes().length() + " 个节点" : summary());
            notifyDataSetChanged();
        }
        boolean matches(AppInfo a, String key) {
            return (a.name + " " + a.pkg).toLowerCase(Locale.ROOT).contains(key);
        }
        public int getCount() { return visible.size(); }
        public Object getItem(int i) { return visible.get(i); }
        public long getItemId(int i) { return i; }
        public View getView(int i, View recycled, ViewGroup parent) {
            AppInfo a = visible.get(i);
            Row row = recycled == null ? new Row(a.icon == null) : (Row) recycled.getTag();
            row.bind(a);
            return row.outer;
        }
    }

    private final class Row {
        final LinearLayout outer = box(false);
        final LinearLayout card = card(true, false);
        final TextView title = line("", 15, TEXT, true);
        final TextView info = line("", 12, SUB, false);
        final boolean node;
        TextView latency, depsBtn;
        ImageView icon, star;
        TextView check;
        FrameLayout addBtn;
        ImageView addIcon;
        ProgressBar addSpin;
        AppInfo data;

        Row(boolean node) {
            this.node = node;
            pad(card, 13, 11);
            if (!node) {
                icon = new ImageView(MainActivity.this);
                card.addView(icon, dp(35), dp(35));
                gap(card, 12);
            }
            LinearLayout names = box(false);
            add(names, title, 0);
            add(names, info, 4);
            flex(card, names);
            gap(card, 8);
            if (node) {
                star = new ImageView(MainActivity.this);
                star.setScaleType(ImageView.ScaleType.CENTER);
                click(star, () -> dial.favorite(data.name));
                card.addView(star, dp(42), dp(44));
                latency = latencyLabel(() -> dial.testNode(data.name));
                card.addView(latency);
                click(card, () -> dial.select(data.name));
                card.setOnLongClickListener(v -> {
                    String name = data.name;
                    dialogBuilder().setTitle(name).setMessage(dial.latencyHistory(name))
                        .setPositiveButton("重新测速", (d, w) -> dial.testNode(name))
                        .setNegativeButton("关闭", null).show();
                    return true;
                });
            } else {
                depsBtn = action("线路", false, () -> pickRoute(data));
                depsBtn.setMinHeight(dp(34));
                depsBtn.setTextSize(12);
                pad(depsBtn, 10, 6);
                card.addView(depsBtn);
                gap(card, 8);
                check = action("", false, () -> chooseApp(data));
                check.setTextSize(13);
                pad(check, 10, 6);
                card.addView(check, dp(58), dp(38));
                addBtn = new FrameLayout(MainActivity.this);
                addIcon = new ImageView(MainActivity.this);
                addIcon.setScaleType(ImageView.ScaleType.CENTER);
                addBtn.addView(addIcon, new FrameLayout.LayoutParams(dp(18), dp(18), Gravity.CENTER));
                addSpin = new ProgressBar(MainActivity.this, null, android.R.attr.progressBarStyleSmall);
                addSpin.setVisibility(View.GONE);
                addBtn.addView(addSpin, new FrameLayout.LayoutParams(dp(18), dp(18), Gravity.CENTER));
                click(addBtn, () -> chooseApp(data));
                card.addView(addBtn, dp(38), dp(38));
                click(card, () -> manageApp(data));
                card.setOnLongClickListener(v -> {
                    packageDetails(data.pkg, info.getText().toString());
                    return true;
                });
            }
            add(outer, card, 8);
            outer.setTag(this);
        }

        void bind(AppInfo a) {
            data = a;
            boolean selected = node ? (dial.selectedGroupId().isEmpty() && dial.node().equals(a.name))
                    : rows.mainApps.contains(a.pkg);
            boolean linked = !node && rows.linked.contains(a.pkg);
            int blue = LINK_INK;
            card.setBackground(shape(selected ? ACTIVE : PANEL, 18, selected ? ACTIVE_LINE : LINE));
            title.setText(node ? dial.displayNodeName(a.name) : a.name);
            title.setTextColor(selected ? MINT : TEXT);
            if (node) {
                boolean favorite = rows.stars.contains(a.name);
                star.setImageDrawable(iconDrawable(favorite ? 13 : 12, 17, favorite ? GOLD : SUB));
                star.setContentDescription((favorite ? "取消收藏 " : "收藏 ") + a.name);
                info.setText((selected ? "当前  ·  " : "") + a.pkg);
                showLatency(latency, a.name);
                if (dial.working("node:" + a.name)) loading(latency, true);
            } else {
                if (linked) {
                    card.setBackground(shape(LINK_BG, 18, LINK_LINE));
                    title.setTextColor(blue);
                }
                boolean saved = rows.library.contains(a.pkg);
                String state = linked ? "由 " + ownerNames(a.pkg) + " 关联" :
                        saved ? routeLabel(a.pkg) : "直连";
                if (a.name.equals("已卸载")) state = a.pkg;
                info.setText(state);
                info.setTextColor(saved && !rows.routes.containsKey(dial.route(a.pkg)) ? WARN : linked ? blue : SUB);
                depsBtn.setVisibility(saved ? View.VISIBLE : View.GONE);
                depsBtn.setText("线路");
                icon.setImageDrawable(a.icon);
                boolean busy = a.pkg.equals(scanning) || dial.working("app:" + a.pkg);
                if (saved) {
                    addBtn.setVisibility(View.GONE);
                    check.setVisibility(View.VISIBLE);
                    check.setText(selected ? "已开" : "已关");
                    check.setTextColor(selected ? ON_MINT : SUB);
                    check.setBackground(shape(selected ? MINT : INSET, 10, selected ? MINT : FAINT));
                    check.setSelected(selected);
                    loading(check, busy);
                    check.setContentDescription(a.name + (selected ? "，关闭代理" : "，开启代理"));
                } else {
                    check.setVisibility(View.GONE);
                    addBtn.setVisibility(View.VISIBLE);
                    addBtn.setBackground(shape(INSET, 10, LINE));
                    addIcon.setImageDrawable(iconDrawable(10, 16, TEXT));
                    addIcon.setVisibility(busy ? View.GONE : View.VISIBLE);
                    addSpin.setIndeterminateTintList(android.content.res.ColorStateList.valueOf(MINT));
                    addSpin.setVisibility(busy ? View.VISIBLE : View.GONE);
                    addBtn.setContentDescription(a.name + "，添加到我的应用");
                }
                loading(depsBtn, dial.working("route:" + a.pkg) || a.pkg.equals(dial.diagnosing));
            }
        }
    }
}
