package io.pathdial.android;

import android.app.*;
import android.content.pm.*;
import android.graphics.Color;
import android.graphics.drawable.ColorDrawable;
import android.text.*;
import android.view.*;
import android.widget.*;
import java.text.Collator;
import java.util.*;
import static android.view.ViewGroup.LayoutParams.*;
import static io.pathdial.android.Design.*;

/** Edits a draft. Nothing is routed until the user saves. */
final class DependencySheet {
    private final MainActivity ui;
    private final Dial dial;
    private final String pkg, name, preset;
    private final boolean enable;
    private final LinkedHashSet<String> choices = new LinkedHashSet<>(), selected = new LinkedHashSet<>();
    private final Set<String> added = new HashSet<>();
    private final Map<String,AppDeps.Match> matches;
    private final Dialog sheet;
    private final LinearLayout body, items;
    private final TextView caption, save, scan;
    private boolean local;

    DependencySheet(MainActivity ui, Dial dial, MainActivity.AppInfo app, boolean enable,
                    Map<String,AppDeps.Match> detected) {
        this.ui = ui;
        this.dial = dial;
        this.enable = enable;
        this.pkg = app.pkg;
        this.name = app.name;
        preset = dial.currentPresetId();
        matches = detected;
        local = dial.localDeps(pkg);
        choices.addAll(detected.keySet());
        choices.addAll(dial.depsOf(pkg));
        if (dial.hasDepsConfig(pkg)) selected.addAll(dial.depsOf(pkg));
        else for (String dep : choices) if (matches.get(dep).rank > 0) selected.add(dep);

        sheet = new Dialog(ui);
        sheet.requestWindowFeature(Window.FEATURE_NO_TITLE);
        body = ui.box(false);
        body.setBackground(ui.shape(PANEL, 22, 0));
        ui.pad(body, 18, 14);
        LinearLayout header = ui.box(true);
        ui.flex(header, ui.line(name + " · 关联代理", 19, TEXT, true));
        scan = ui.action("重新探测", false, this::rescan);
        header.addView(scan);
        ui.add(body, header, 0);
        caption = ui.label("", 13, SUB, false);
        ui.add(body, caption, 8);

        ScrollView scroll = new ScrollView(ui);
        LinearLayout center = ui.box(false);
        scroll.addView(center);
        items = ui.box(false);
        ui.add(center, items, 0);
        ui.add(center, ui.withIcon(ui.action("添加应用或系统服务", false, this::pick), 10, false, Design.MINT), 10);

        CheckBox only = new CheckBox(ui);
        only.setText("仅对「" + dial.presetName() + "」生效");
        only.setTextColor(TEXT);
        only.setTextSize(14);
        only.setChecked(local);
        only.setOnCheckedChangeListener((v, checked) -> { local = checked; render(); });
        ui.add(center, only, 10);
        if (dial.localDeps(pkg)) {
            ui.add(center, ui.action("恢复跟随全局配置", false, () -> confirm(Dial.Scope.INHERIT)), 6);
        }
        body.addView(scroll, new LinearLayout.LayoutParams(MATCH_PARENT, WRAP_CONTENT, 1));
        LinearLayout actions = ui.box(true);
        if (enable) {
            ui.flex(actions, ui.action("只选主应用", false, () -> {
                selected.clear();
                render();
                submit();
            }));
            ui.gap(actions, 8);
        } else {
            ui.flex(actions, ui.action("取消", false, sheet::dismiss));
            ui.gap(actions, 8);
        }
        save = ui.action("", true, this::submit);
        ui.flex(actions, save);
        ui.add(body, actions, 12);
        sheet.setContentView(body);
        sheet.setCanceledOnTouchOutside(true);
        Window w = sheet.getWindow();
        w.setBackgroundDrawable(new ColorDrawable(Color.TRANSPARENT));
        w.setGravity(Gravity.BOTTOM);
        w.setDimAmount(.52f);
        render();
    }

    void show() {
        sheet.show();
        sheet.getWindow().setLayout(MATCH_PARENT, WRAP_CONTENT);
    }

    private void render() {
        caption.setText(local ? "只修改当前预设，其他预设保持原样。" :
                "保存后会同步到所有跟随全局配置的预设。");
        save.setText((enable ? "启用" : "保存") + " · " + selected.size() + " 项");
        items.removeAllViews();
        List<String> dependents = dial.allOwners(pkg);
        if (!dependents.isEmpty()) {
            LinearLayout revBox = ui.card(false, false);
            ui.pad(revBox, 12, 10);
            ui.add(revBox, ui.label("依赖它的软件（" + dependents.size() + "）", 12, 0xff84baff, true), 0);
            Set<String> activePrimary = dial.apps();
            for (String ownerPkg : dependents) {
                boolean active = activePrimary.contains(ownerPkg);
                LinearLayout r = ui.box(true);
                ui.pad(r, 0, 5);
                ui.flex(r, ui.line(ui.appLabel(ownerPkg), 14, TEXT, true));
                r.addView(ui.label(active ? "主动 · 已启用" : "未启用", 12, active ? MINT : SUB, active));
                ui.click(r, () -> {
                    sheet.dismiss();
                    ui.openDepsByPackage(ownerPkg);
                });
                ui.add(revBox, r, 4);
            }
            ui.add(items, revBox, 6);
            ui.add(items, ui.label("它依赖的组件", 12, SUB, true), 12);
        }
        if (choices.isEmpty()) ui.add(items, ui.label("暂无推荐，可手动添加。", 14, SUB, false), 14);
        for (String dep : choices) {
            AppDeps.Match match = matches.get(dep);
            int rank = match == null ? 0 : match.rank;
            boolean valid = AppDeps.isEligibleDependency(ui.getPackageManager(), dep);
            String badge = !valid ? "不可用" : rank == 2 ? "强关联" : rank == 1 ? "推荐"
                    : match == null ? "手动" : "可选";
            if (added.contains(dep)) badge = "新增 · " + badge;
            LinearLayout row = ui.box(true);
            ui.pad(row, 0, 6);
            CheckBox cb = new CheckBox(ui);
            cb.setChecked(selected.contains(dep));
            cb.setContentDescription(ui.appLabel(dep));
            row.addView(cb);
            LinearLayout info = ui.box(false);
            LinearLayout title = ui.box(true);
            ui.flex(title, ui.line(ui.appLabel(dep), 15, TEXT, true));
            title.addView(ui.label(badge, 12, !valid ? WARN : rank > 0 ? MINT : SUB, true));
            ui.add(info, title, 0);
            String reason = !valid ? "已卸载、停用或无联网权限，请取消选择"
                    : match == null ? "手动配置，未发现自动关联" : match.reason;
            ui.add(info, ui.label(reason, 12, SUB, false), 3);
            ui.add(info, ui.line(dep, 11, FAINT, false), 2);
            ui.flex(row, info);
            cb.setOnCheckedChangeListener((v, checked) -> {
                if (checked) selected.add(dep); else selected.remove(dep);
                save.setText((enable ? "启用" : "保存") + " · " + selected.size() + " 项");
            });
            ui.click(row, cb::toggle);
            row.setOnLongClickListener(v -> { ui.packageDetails(dep, reason); return true; });
            ui.add(items, row, 6);
        }
    }

    private void submit() {
        if (dial.localDeps(pkg) && !local) { confirm(Dial.Scope.GLOBAL); return; }
        apply(local ? Dial.Scope.PRESET : Dial.Scope.GLOBAL);
    }

    private void confirm(Dial.Scope scope) {
        boolean inherit = scope == Dial.Scope.INHERIT;
        new AlertDialog.Builder(ui).setTitle(inherit ? "恢复全局配置？" : "更新全局配置？")
                .setMessage(inherit ? "移除本预设的单独设置，恢复使用全局的 " + dial.globalDeps(pkg).size() + " 个依赖。"
                        : "将覆盖跟随全局配置的预设中「" + name + "」的依赖，并移除当前预设的单独设置。")
                .setNegativeButton("取消", null)
                .setPositiveButton("确认", (d, w) -> apply(scope)).show();
    }

    private void apply(Dial.Scope scope) {
        if (dial.locked()) { dial.hint("请等待当前操作完成"); return; }
        if (!preset.equals(dial.currentPresetId())) { sheet.dismiss(); return; }
        dial.setAppDeps(pkg, selected, enable, scope);
        sheet.dismiss();
    }

    private void rescan() {
        scan.setEnabled(false);
        scan.setText("探测中…");
        new Thread(() -> {
            Map<String,AppDeps.Match> now = AppDeps.resolve(ui, pkg);
            ui.runOnUiThread(() -> {
                if (!sheet.isShowing()) return;
                added.clear();
                for (String p : now.keySet()) if (choices.add(p)) added.add(p);
                matches.clear();
                matches.putAll(now);
                scan.setEnabled(true);
                scan.setText("重新探测");
                render();
                dial.hint("新增 " + added.size() + " 项，已保留你的选择");
            });
        }, "deps-refresh").start();
    }

    private void pick() {
        LinearLayout wrap = ui.box(false);
        ui.pad(wrap, 16, 8);
        EditText query = ui.input("搜索应用名或包名");
        ui.add(wrap, query, 0);
        TextView status = ui.label("正在读取联网组件…", 13, SUB, false);
        ui.add(wrap, status, 8);
        ListView lv = new ListView(ui);
        lv.setDivider(null);
        wrap.addView(lv, new LinearLayout.LayoutParams(MATCH_PARENT, ui.dp(290)));
        List<MainActivity.AppInfo> all = new ArrayList<>(), filtered = new ArrayList<>();
        BaseAdapter adapter = new BaseAdapter() {
            public int getCount() { return filtered.size(); }
            public Object getItem(int pos) { return filtered.get(pos); }
            public long getItemId(int pos) { return pos; }
            public View getView(int pos, View recycled, ViewGroup parent) {
                MainActivity.AppInfo a = filtered.get(pos);
                LinearLayout row = ui.box(false);
                ui.pad(row, 4, 9);
                ui.add(row, ui.line((selected.contains(a.pkg) ? "✓  " : "") + a.name, 15,
                        selected.contains(a.pkg) ? MINT : TEXT, true), 0);
                ui.add(row, ui.label(a.pkg, 12, SUB, false), 2);
                return row;
            }
        };
        lv.setAdapter(adapter);
        AlertDialog dlg = new AlertDialog.Builder(ui).setTitle("添加关联组件")
                .setView(wrap).setNegativeButton("关闭", null).create();
        lv.setOnItemClickListener((p, v, pos, id) -> {
            String dep = filtered.get(pos).pkg;
            choices.add(dep);
            selected.add(dep);
            render();
            dlg.dismiss();
        });
        Runnable filter = () -> {
            String key = query.getText().toString().trim().toLowerCase(Locale.ROOT);
            filtered.clear();
            for (MainActivity.AppInfo a : all)
                if ((a.name + " " + a.pkg).toLowerCase(Locale.ROOT).contains(key)) filtered.add(a);
            status.setText(filtered.isEmpty() ? "没有符合条件的组件" : "共 " + filtered.size() + " 个组件 · 点选添加");
            adapter.notifyDataSetChanged();
        };
        query.addTextChangedListener(new TextWatcher() {
            public void beforeTextChanged(CharSequence s, int start, int count, int after) {}
            public void onTextChanged(CharSequence s, int start, int before, int count) {}
            public void afterTextChanged(Editable s) { filter.run(); }
        });
        dlg.show();
        new Thread(() -> {
            PackageManager pm = ui.getPackageManager();
            List<MainActivity.AppInfo> loaded = new ArrayList<>();
            for (ApplicationInfo info : pm.getInstalledApplications(0)) {
                String id = info.packageName;
                if (id.equals(pkg) || id.equals(ui.getPackageName()) || !info.enabled) continue;
                if (pm.checkPermission(android.Manifest.permission.INTERNET, id) != PackageManager.PERMISSION_GRANTED) continue;
                loaded.add(new MainActivity.AppInfo(info.loadLabel(pm).toString(), id, null));
            }
            Collator cmp = Collator.getInstance(Locale.CHINA);
            loaded.sort((a,b) -> cmp.compare(a.name,b.name));
            ui.runOnUiThread(() -> {
                if (!dlg.isShowing()) return;
                all.addAll(loaded);
                filter.run();
            });
        }, "network-apps").start();
    }
}
