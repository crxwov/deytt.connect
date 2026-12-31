# l3ap/2 Android Tunnel Module

Wraps `third_party/l3ap-core` (`pkg/l3aplib`) as a JNI shared library (`libl3ap_jni.so`) exposing an authenticated loopback SOCKS5 proxy (TCP `CONNECT` + UDP `ASSOCIATE`) with `VpnService.protect(fd)` support, `uTLS` Chrome TLS 1.3 + ClientHello fragmentation, CDN-safe `split` lane, `h3` UDP port hopping, mid-stream TCP resumption, and background EWMA lane monitoring.

## API

`L3apProxyBackend.start(profileJson, username, password, SocketProtector)` returns a handle exposing:
- `port()`, `isConnected()`, `bytesSent()`, `bytesReceived()`, `statsJson()`, `triggerReprobe()`, `close()`.

## `ConnectVpnService` wiring plan

The app service still needs to route its libbox profile through this local SOCKS5 backend. Follow the existing `pendingOpenFlux` ownership pattern in `ConnectVpnService.kt`:

1. Load the selected profile JSON and start a pending backend with per-session SOCKS credentials:

   ```kotlin
   val pendingL3ap = L3apProxyBackend.start(
       profileJson,
       socksUser,
       socksPassword,
       object : L3apProxyBackend.SocketProtector {
           override fun protect(fd: Int): Boolean =
               this@ConnectVpnService.protect(fd)
       },
   )
   ```

   The JNI bridge merges those SOCKS credentials into the profile options and binds an ephemeral loopback listener. Use `pendingL3ap.port()` to build the route.

2. In the synchronized runtime-routing branch, add an authenticated sing-box `socks` outbound for the loopback port and route the selected L3ap profile through it before `RuntimeProfile.forTunnel`. Follow `SplitTunnelProfile.forOpenFlux` so the existing split-tunnel and domain rules remain applied.

3. Keep the handle pending until the current operation still owns startup, then transfer it to a service field before starting libbox. Close a still-pending handle on the existing startup failure path. Include the service-owned handle in `stopTunnel`'s early-return guard, then close and clear it in `closeTunnelRuntime` so failure and recovery use the same cleanup.

4. Always pass `SocketProtector` backed by `VpnService.protect(fd)` so l3ap carrier sockets stay outside the TUN they feed. Keep the existing `verifyTunnel` canary after libbox starts: `isConnected()` reports local backend startup and does not replace an end-to-end route check. Forward network changes to `triggerReprobe()` when the selected profile uses automatic lane selection.
