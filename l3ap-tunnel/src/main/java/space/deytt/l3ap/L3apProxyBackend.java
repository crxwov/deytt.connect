package space.deytt.l3ap;

import java.util.Objects;

/** Embedded l3ap/2 client exposed via authenticated loopback SOCKS5 (TCP + UDP). */
public final class L3apProxyBackend implements AutoCloseable {
    public interface SocketProtector {
        boolean protect(int fd);
    }

    private static boolean libraryLoaded;
    private long handle;
    private final int boundPort;

    private L3apProxyBackend(long handle, int port) {
        this.handle = handle;
        this.boundPort = port;
    }

    public static synchronized L3apProxyBackend start(
        String profileJson, String username, String password, SocketProtector protector
    ) {
        Objects.requireNonNull(profileJson);
        Objects.requireNonNull(username);
        Objects.requireNonNull(password);
        Objects.requireNonNull(protector);
        if (username.isEmpty() || password.isEmpty()) {
            throw new IllegalArgumentException("SOCKS5 credentials must not be empty");
        }
        if (!libraryLoaded) {
            System.loadLibrary("l3ap_jni");
            libraryLoaded = true;
        }
        long handle = nativeStart(profileJson, username, password, protector);
        if (handle == 0) {
            throw new IllegalStateException(nativeError());
        }
        int port = nativePort(handle);
        if (port <= 0) {
            nativeStop(handle);
            throw new IllegalStateException("l3ap SOCKS5 listener unavailable");
        }
        return new L3apProxyBackend(handle, port);
    }

    public synchronized int port() { return handle == 0 ? 0 : boundPort; }
    public synchronized boolean isConnected() { return handle != 0 && nativeConnected(handle); }
    public synchronized long bytesSent() { return handle == 0 ? 0 : nativeBytesSent(handle); }
    public synchronized long bytesReceived() { return handle == 0 ? 0 : nativeBytesReceived(handle); }
    public synchronized String statsJson() { return handle == 0 ? "{}" : nativeStatsJson(handle); }
    public synchronized void triggerReprobe() { if (handle != 0) nativeTriggerReprobe(handle); }

    @Override
    public synchronized void close() {
        if (handle == 0) return;
        long current = handle;
        handle = 0;
        nativeStop(current);
    }

    private static native long nativeStart(String profile, String username, String password, SocketProtector protector);
    private static native String nativeError();
    private static native int nativePort(long handle);
    private static native boolean nativeConnected(long handle);
    private static native long nativeBytesSent(long handle);
    private static native long nativeBytesReceived(long handle);
    private static native String nativeStatsJson(long handle);
    private static native void nativeTriggerReprobe(long handle);
    private static native void nativeStop(long handle);
}
