package io.pathdial.android;

final class RuntimePolicy {
    private long lastRecovery;
    private int attempts;

    boolean allowRecovery(long now) {
        if (now - lastRecovery >= 120000) attempts = 0;
        lastRecovery = now;
        return ++attempts <= 2;
    }

    static boolean refreshDue(int hours, long updated, long now) {
        return (hours == 6 || hours == 12 || hours == 24)
                && updated > 0 && now >= updated && now - updated >= hours * 3600000L;
    }
}
