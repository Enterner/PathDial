package io.pathdial.android;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInstaller;

public final class InstallReceiver extends BroadcastReceiver {
    @Override public void onReceive(Context context, Intent intent) {
        if (intent == null) return;
        int status = intent.getIntExtra(PackageInstaller.EXTRA_STATUS, PackageInstaller.STATUS_FAILURE);
        Dial dial = (Dial) context.getApplicationContext();
        if (status == PackageInstaller.STATUS_PENDING_USER_ACTION) {
            Intent confirm = intent.getParcelableExtra(Intent.EXTRA_INTENT);
            if (confirm != null) {
                confirm.addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
                context.startActivity(confirm);
                dial.onInstallPrompted();
            } else {
                dial.onInstallResult(false, "无法打开系统安装确认页");
            }
            return;
        }
        if (status == PackageInstaller.STATUS_SUCCESS) {
            AppUpdate.clearCache(context);
            dial.onInstallResult(true, "更新已完成");
            return;
        }
        String raw = intent.getStringExtra(PackageInstaller.EXTRA_STATUS_MESSAGE);
        String reason;
        switch (status) {
            case PackageInstaller.STATUS_FAILURE_ABORTED:
                reason = "已取消安装";
                break;
            case PackageInstaller.STATUS_FAILURE_CONFLICT:
            case PackageInstaller.STATUS_FAILURE_INCOMPATIBLE:
                reason = "签名或版本不兼容，无法覆盖安装";
                break;
            case PackageInstaller.STATUS_FAILURE_STORAGE:
                reason = "存储空间不足，无法安装更新";
                break;
            default:
                reason = raw == null || raw.isEmpty() ? "安装失败（状态码 " + status + "）" : "安装失败：" + raw;
                break;
        }
        dial.onInstallResult(false, reason);
    }
}
