# Architecture & Upstream Differences

`deytt./connect` is an independent cross-platform VPN client for **Android**, **Windows**, and **Linux** built around the `deytt./vpn` subscription contract, account/session pairing, local DPI bypass, and native OS networking lifecycles. It is not affiliated with or an official build of SagerNet (`sing-box`), XTLS (`Xray-core`), AmneziaVPN, OpenFlux, ByeDPI, or Zapret.

## Android (`app/`, `awg-tunnel/`, `openflux-tunnel/`, `l3ap-tunnel/`)

- **Core engines**:
  - `com.github.singbox-android:libbox:1.14.1` (pinned dependency) for VLESS, Trojan, Hysteria 2, TUIC, AnyTLS, and split-tunnel routing inside `ConnectVpnService`.
  - Pinned `libXray.aar` (`CdnLteXrayService`, `XrayRouteProfile`) for Xray-native routes (`route_engines=xray-v1`) and Personal LTE CDN transport.
  - `awg-tunnel`: vendored `amnezia-vpn/amneziawg-android` + `amneziawg-go` v3 (`libwg-go.so`, `libdeytt-awg.so`) dispatched on a dedicated JNI thread.
  - `openflux-tunnel`: managed OpenFlux L4 exit adapter (`libopenflux_jni.so`, Cups carrier) — see [../openflux-tunnel/README.md](../openflux-tunnel/README.md).
  - `l3ap-tunnel`: JNI wrapper (`libl3ap_jni.so`) around `third_party/l3ap-core` exposing an authenticated loopback SOCKS5 proxy for `l3ap/2` routes (`L3apTunnelService`, `SplitTunnelProfile.forL3ap`) — see [../l3ap-tunnel/README.md](../l3ap-tunnel/README.md).
  - `third_party/byedpi`: vendored ByeDPI native library (`ByeDpiBackend`, `LocalBypassProfile`, `YouTubeMediaProbe`) for local DPI bypass without a remote VPN server.
- **Owns**: Android foreground VPN lifecycle & crash recovery (`VpnRecoveryReceiver`), WebView route globe & `DaytiMascotView`, subscription import/validation, per-app & domain split tunneling, and in-app APK updates (`UpdateChecker`).

## Windows (`windows/`)

- **UI & Shell**: `.NET 10`, **Avalonia 12.1.3**, embedded **Microsoft Edge WebView2** rendering the route atlas (`Assets/route-map/`) and interactive mascot (`dayti`).
- **Privileged Service**: `DeyttConnect.Windows.Service` (`DEYTTConnectVpn`) communicating with the UI over a named pipe (`WindowsPipeProtocol`, `PipeServer`), installed via WiX MSI (`windows/installer/`) or portable setup scripts (`windows/scripts/`).
- **Networking & Local DPI Bypass**:
  - `DeyttVpnEngine.exe` (built from Amnezia Box with `with_awg` tag, commit `16724484cfa00d9b2c14d8280dc055564e2e12ba`) + `xray` for VLESS, Trojan, Hysteria 2, AnyTLS, and AmneziaWG 1.5 / 3.1 (`TunnelProfileBuilder`).
  - `L3apSidecarController` managing the `l3ap/2` sidecar process for `l3ap/2` routes over a loopback SOCKS5 bridge.
  - `third_party/flowseal` + `winws2` (`bol-van/zapret2` + WinDivert 2.2.2) managed strictly by `EngineController.LocalBypass.cs` and `LocalBypass.cs` (only `winws2` is executed, never upstream `service.bat`).

## Linux (`windows/linux/`, `windows/scripts/Build-LinuxPackages.ps1`)

- Shares the `.NET 10` / Avalonia 12 codebase with WebKitGTK (`libwebkit2gtk-4.1-0` / `webkit2gtk4.1`) for the route atlas and is packaged via `nfpm` into `.deb`, `.rpm`, and `.pkg.tar.zst` (`x86_64`).
- Runs the unprivileged UI against a systemd socket-activated daemon (`deytt-connect.service` + `deytt-connect.socket`, user via `deytt-connect.sysusers`) bundling `DeyttVpnEngine` (Amnezia Box), `xray`, and `L3apSidecarController` for `l3ap/2`.
- Windows-only `winws2` / Flowseal tooling is excluded from Linux builds (`Condition="!$(RuntimeIdentifier.StartsWith('linux'))"`).
