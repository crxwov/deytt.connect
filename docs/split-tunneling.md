# Split Tunneling & Local DPI Bypass

## Domain & App Split Tunneling

### Android (`ConnectVpnService`, `SplitTunnelProfile`, `UserSplitTunnelStore`)
- Normal VPN connections own one Android VPN interface via `ConnectVpnService`.
- The subscription feed provides the authoritative bypass domain list; the runtime appends Happ suffix rules for `.ru` and `.xn--p1ai` plus `cp.cloudflare.com`, and attaches bundled offline `geosite-ru.srs` + `geoip-ru.srs` local binary rule sets (`app/src/main/assets/geo/`) in bypass mode. No external GeoIP/Geosite files are downloaded at runtime.
- `SplitTunnelProfile` routes matching DNS queries through the physical network resolver and enables DNS reverse mapping so matching domains use `direct` while remaining traffic traverses the selected VLESS, Trojan, Hysteria 2, AnyTLS, TUIC, l3ap/2 (`SplitTunnelProfile.forL3ap`), chained, or automatic outbound.
- Users can also configure per-app and custom domain split rules in `UserSplitTunnelStore` (`SplitTunnelingSheet`).
- **AmneziaWG (`awg-tunnel`)**: Uses a loopback SOCKS5 bridge inside the same `libbox` routing layer with per-connection random control credentials, protecting outer UDP sockets via `SocketProtector` before handshakes. All AWG JNI calls run on a dedicated process-lifetime Java thread separate from `libbox` Go runtime threads (see [Go issue 73841](https://github.com/golang/go/issues/73841)).

### Windows & Linux (`WindowsSplitTunnelStore`, `TunnelProfileBuilder`)
- Desktop clients share the same subscription-supplied domain bypass rules (`direct`) combined with user-configured split-tunnel entries from `WindowsSplitTunnelStore` and the bundled offline `geosite-ru.srs` + `geoip-ru.srs` local binary rule sets in `TunnelProfileBuilder` inside `DeyttConnect.Windows.Service`, including `l3ap/2` outbounds routed via `L3apSidecarController`.

### Limits
- Domain routing depends on visible DNS queries or TLS SNI/protocol metadata. Applications using private encrypted DNS (DoH/DoT) that bypass the tunnel resolver or hide hostnames cannot be matched by domain name and fall back to the default tunnel route.
- On Android, SOCKS5 UDP pins its first local source after TCP association and rejects mismatched sources.

---

## Local DPI Bypass (`ByeDPI` & `Zapret2`)

For networks where users want local DPI circumvention without routing through a remote VPN server, `deytt./connect` provides a dedicated local bypass route:

- **Android (`ByeDpiBackend`, `LocalBypassProfile`, `LocalStrategyProbe`)**:
  - Uses vendored `third_party/byedpi` over a local VPN/SOCKS loop with concurrent strategy probing across YouTube (`YouTubeMediaProbe` verifying actual GoogleVideo media segments), Discord, and Cloudflare targets.
- **Windows (`LocalBypass`, `EngineController.LocalBypass.cs`, `MainWindow.LocalBypass.cs`)**:
  - Uses vendored `third_party/flowseal` strategies with `winws2` (`bol-van/zapret2` + WinDivert 2.2.2) under `local:zapret` (default `ALT11`).
  - Probes 16 targets (YouTube, GoogleVideo redirect, Discord web/gateway/CDN/updates, Google/gstatic, Cloudflare, and ICMP DNS probes `1.1.1.1`/`1.0.0.1`/`8.8.8.8`/`8.8.4.4`) using structured HTTP/1.1, TLS 1.2, and TLS 1.3 checks (`ipset=any` without mutating list files) and warns if an external `winws` / `winws2` process is already active.
  - Linux packages omit Windows-only `winws2` / Flowseal assets.

## Validation Commands

- **Android JVM & Lint**: `./android/gradlew -p android :app:testDebugUnitTest :app:lintDebug`
- **AWG JNI Dispatch**: `./android/gradlew -p android :awg-tunnel:testDebugUnitTest`
- **AWG Go Proxy**: `go test -race ./proxy` and `go vet ./proxy` in `awg-tunnel/src/main/go`
- **Android Isolated QA Instrumentation**: build with `-PisolatedQa=true -PqaRunner=space.deytt.connect.SplitTunnelInstrumentation` (or `SplitTunnelLiveInstrumentation` for live subscription verification).
- **Desktop Protocol & Local Bypass**: `dotnet test windows/DeyttConnect.Protocol.Tests/DeyttConnect.Protocol.Tests.csproj`
