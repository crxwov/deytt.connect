# l3ap/2 Android Tunnel Module

Wraps `third_party/l3ap-core` (`pkg/l3aplib`) as a JNI shared library (`libl3ap_jni.so`) exposing an authenticated loopback SOCKS5 proxy (TCP `CONNECT` + UDP `ASSOCIATE`) with `VpnService.protect(fd)` support, `uTLS` Chrome TLS 1.3 + ClientHello fragmentation, CDN-safe `split` lane, `h3` UDP port hopping, mid-stream TCP resumption, and background EWMA lane monitoring.

## API

`L3apProxyBackend.start(profileJson, username, password, SocketProtector)` returns a handle exposing:
- `port()`, `isConnected()`, `bytesSent()`, `bytesReceived()`, `statsJson()`, `triggerReprobe()`, `close()`.

## Integration status

`l3ap/2` is wired across both platforms:

- **Android**: `L3apTunnelService` owns the `L3apProxyBackend` instance with `VpnService.protect(fd)` socket protection and per-session loopback SOCKS5 credentials, and `ConnectVpnService` routes the `libbox` profile through `SplitTunnelProfile.forL3ap` so existing split-tunnel and domain rules apply. Reprobe and cleanup run alongside the existing VPN lifecycle.
- **Windows & Linux**: `L3apSidecarController` in `DeyttConnect.Windows.Service` manages the `l3ap/2` sidecar process behind an authenticated loopback SOCKS5 bridge integrated with `TunnelProfileBuilder` and split-tunnel routing.
