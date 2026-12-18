package io.pathdial.android;

import android.os.ParcelFileDescriptor;
import java.io.*;
import java.net.*;
import java.util.*;

/** The native lwIP tasks run on small coroutine stacks. Keep Binder calls on a Java thread. */
final class AppRouter implements Closeable {
    static { System.loadLibrary("hev-socks5-tunnel"); }
    private static native void setSocket(int fd);
    private final ParcelFileDescriptor[] pair;

    interface Owner {
        int lookup(int protocol, InetSocketAddress local, InetSocketAddress remote);
    }

    AppRouter(Owner manager, Map<Integer,Integer> routes) throws IOException {
        pair = ParcelFileDescriptor.createSocketPair();
        setSocket(pair[0].getFd());
        new Thread(() -> serve(manager, routes), "pathdial-uid").start();
    }

    private void serve(Owner manager, Map<Integer,Integer> routes) {
        try (DataInputStream in = new DataInputStream(new ParcelFileDescriptor.AutoCloseInputStream(pair[1]));
             DataOutputStream out = new DataOutputStream(new FileOutputStream(pair[1].getFileDescriptor()))) {
            byte[] message = new byte[38];
            Set<Integer> ports = new HashSet<>(routes.values());
            boolean reported = false;
            while (true) {
                in.readFully(message);
                int target = -1;
                if (ports.size() == 1) target = ports.iterator().next();
                else try {
                    int len = message[1];
                    InetSocketAddress local = endpoint(message, 6, len, 2);
                    InetSocketAddress remote = endpoint(message, 22, len, 4);
                    int uid = manager.lookup(message[0], local, remote);
                    target = routes.getOrDefault(uid, -1);
                    if (target > 0 && !reported) {
                        android.util.Log.i("PathDial", "VPN flow owner matched");
                        reported = true;
                    }
                } catch (RuntimeException ignored) { /* Unknown owners cannot safely use a different route. */ }
                out.writeInt(target);
            }
        } catch (IOException ignored) { /* peer closed when tunnel stopped */ }
    }

    private static InetSocketAddress endpoint(byte[] data, int offset, int len, int port) throws IOException {
        return new InetSocketAddress(InetAddress.getByAddress(Arrays.copyOfRange(data, offset, offset + len)),
                (data[port] & 255) * 256 + (data[port + 1] & 255));
    }

    public void close() {
        setSocket(-1);
        try { pair[0].close(); } catch (IOException ignored) {}
    }
}
