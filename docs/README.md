# `deytt./connect` Documentation

End-user downloads and overview live in the [root README](../README.md).  
Before changing brand copy or visual assets, consult the [brand guide](brand-guide.md).

## Architecture & Internals

| Area | Summary | Doc |
|---|---|---|
| Platform overview | Differences from upstream engines across Android, Windows & Linux | [DIFFERENCES.md](DIFFERENCES.md) |
| Subscription loading | Mobile/desktop slots, retry/TLS/host policies, atomic storage | [subscription-reliability.md](subscription-reliability.md) |
| Split tunneling & DPI bypass | Domain routing, AWG bridge, ByeDPI (Android), Zapret2 (Windows) | [split-tunneling.md](split-tunneling.md) |
| Protocol marks | Vector symbol provenance for VLESS, Hysteria, AWG, Trojan, AnyTLS, TUIC, l3ap/2 | [protocol-marks.md](protocol-marks.md) |
| OpenFlux module | Managed OpenFlux Cups carrier proxy & Linux exit helper | [../openflux-tunnel/README.md](../openflux-tunnel/README.md) |
| l3ap/2 module | Android JNI bridge (`libl3ap_jni.so`) wrapping `third_party/l3ap-core` | [../l3ap-tunnel/README.md](../l3ap-tunnel/README.md) |
| Shared Rust core | Pure-logic `deytt-core` crate, C ABI contract & Windows FFI build | [rust-core.md](rust-core.md) |

## Build, Packaging & Security

| Area | Summary | Doc |
|---|---|---|
| Release signing & builds | Android universal APK, Windows MSI/portable, Linux packages | [release-security.md](release-security.md) |
| Windows installer | MSI build, WebView2 bootstrapper, service recovery, uninstall | [../windows/installer/README.md](../windows/installer/README.md) |
| Contributing & security | Issue templates, PR checklist, private security reporting | [../.github/CONTRIBUTING.md](../.github/CONTRIBUTING.md), [../.github/SECURITY.md](../.github/SECURITY.md) |

## Acceptance, UI Reviews & Notices

| Area | Summary | Doc |
|---|---|---|
| Windows 10 acceptance | Operator checklist for signed MSI lifecycle & egress matrix | [windows-10-native-acceptance.md](windows-10-native-acceptance.md) |
| Windows UI refinement | Calm desktop instrument tokens & layout specification | [windows-interface-refinement.md](windows-interface-refinement.md) |
| Windows redesign reviews | Historical review notes (`0.8.50`–`0.8.53`) | [windows-redesign/README.md](windows-redesign/README.md) |
| Mobile QA (historical) | Archived mobile release `0.8.6` QA notes | [mobile-qa-0.8.6.md](mobile-qa-0.8.6.md) |
| Third-party notices | Local DPI bypass, OpenFlux, sing-box/libbox, AmneziaWG, fonts, Avalonia | [../licenses/THIRD-PARTY-NOTICES.md](../licenses/THIRD-PARTY-NOTICES.md), [../windows/THIRD-PARTY-NOTICES.md](../windows/THIRD-PARTY-NOTICES.md) |
