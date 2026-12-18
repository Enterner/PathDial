// Included by hev-socks5-tunnel.c. One query per new flow, before DNS unmapping.
// lwIP's remote endpoint is the Android app, its local endpoint the destination.
#include <jni.h>
#include <sys/socket.h>
#include <sys/time.h>

static int owner_fd = -1;

JNIEXPORT void JNICALL
Java_io_pathdial_android_AppRouter_setSocket(JNIEnv *env, jclass clazz, jint fd)
{
    // Java changes the borrowed descriptor only while the tunnel is stopped.
    owner_fd = fd;
    if (fd >= 0) {
        struct timeval timeout = { 0, 750000 };
        setsockopt(fd, SOL_SOCKET, SO_RCVTIMEO, &timeout, sizeof timeout);
        setsockopt(fd, SOL_SOCKET, SO_SNDTIMEO, &timeout, sizeof timeout);
    }
}

static int app_port(int proto, const ip_addr_t *src, unsigned sport,
                    const ip_addr_t *dst, unsigned dport)
{
    if (owner_fd == -1) return 0;
    if (owner_fd < 0) return -1;
    unsigned char len = IP_IS_V6(src) ? 16 : 4;
    unsigned char msg[38] = {proto, len, sport >> 8, sport, dport >> 8, dport};
    unsigned char reply[4];
    memcpy(msg + 6, src, len);
    memcpy(msg + 22, dst, len);
    if (send(owner_fd, msg, sizeof msg, MSG_NOSIGNAL) != sizeof msg ||
        recv(owner_fd, reply, 4, MSG_WAITALL) != 4) {
        // Never use a stale reply for the next application.
        owner_fd = -2;
        return -1;
    }
    if (reply[0] || reply[1]) return -1;
    return reply[2] * 256 + reply[3];
}
