package io.pathdial.android;

public final class RuntimePolicyCheck {
    public static void main(String[] args) {
        RuntimePolicy policy = new RuntimePolicy();
        if (!policy.allowRecovery(1000) || !policy.allowRecovery(3000)
                || policy.allowRecovery(5000) || !policy.allowRecovery(125000))
            throw new AssertionError("Recovery limit");
        for (int h : new int[]{6, 12, 24}) {
            long due = 1000 + h * 3600000L;
            if (RuntimePolicy.refreshDue(h, 1000, due - 1) || !RuntimePolicy.refreshDue(h, 1000, due))
                throw new AssertionError("Refresh threshold");
        }
        if (RuntimePolicy.refreshDue(0, 1000, Long.MAX_VALUE)
                || RuntimePolicy.refreshDue(6, 0, Long.MAX_VALUE)
                || RuntimePolicy.refreshDue(6, 1000, 500))
            throw new AssertionError("Invalid schedule");
        System.out.println("Recovery and refresh checks passed");
    }
}
