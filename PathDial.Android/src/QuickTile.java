package io.pathdial.android;

import android.app.PendingIntent;
import android.content.Intent;
import android.net.VpnService;
import android.os.Build;
import android.service.quicksettings.Tile;
import android.service.quicksettings.TileService;

public final class QuickTile extends TileService {
    private Dial dial;

    @Override public void onStartListening() {
        super.onStartListening();
        dial = (Dial)getApplication();
        dial.tile = this;
        refresh();
    }

    @Override public void onStopListening() {
        if (dial != null && dial.tile == this) dial.tile = null;
        super.onStopListening();
    }

    void refresh() {
        Tile tile = getQsTile();
        if (tile == null || dial == null) return;
        boolean busy = !dial.busy.isEmpty();
        tile.setState(busy ? Tile.STATE_UNAVAILABLE :
                dial.connected() ? Tile.STATE_ACTIVE : Tile.STATE_INACTIVE);
        tile.setSubtitle(busy ? dial.busy : dial.connected() ? "已连接" : "未连接");
        tile.updateTile();
    }

    @Override public void onClick() {
        super.onClick();
        if (isLocked()) unlockAndRun(this::toggle);
        else toggle();
    }

    @SuppressWarnings("deprecation") // Android 10–13 require the Intent overload.
    private void toggle() {
        if (dial == null || !dial.busy.isEmpty()) return;
        if (dial.service != null) {
            dial.service.disconnect();
            return;
        }
        try {
            if (dial.ready && !dial.node().isEmpty() && !dial.apps().isEmpty()
                    && VpnService.prepare(this) == null) {
                startForegroundService(new Intent(this, Tunnel.class));
                return;
            }
        } catch (RuntimeException unavailable) { /* Continue in the foreground. */ }
        Intent open = new Intent(this, MainActivity.class).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK);
        if (Build.VERSION.SDK_INT >= 34)
            startActivityAndCollapse(PendingIntent.getActivity(this, 2, open, PendingIntent.FLAG_IMMUTABLE));
        else startActivityAndCollapse(open);
    }
}
