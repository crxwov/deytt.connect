# Third-party notices

## Local DPI bypass

- Flowseal zapret-discord-youtube, bol-van and Flowseal, revision
  `7ae24b4cb97b25bdeea8ddd20c5abeae1dab0dda`:
  https://github.com/Flowseal/zapret-discord-youtube . MIT license and original
  strategies are retained under `third_party/flowseal`. The Windows integration
  executes only winws2, never service.bat or the upstream process-killing tester.
  The embedded winws2 identifies source commit
  `038c97e5819df10f8e8c22a2f1fffe57f2f7379b` of bol-van/zapret2 (MIT).
  WinDivert 2.2.2 by Basil/basil00 is dynamically linked under LGPL-3.0;
  Cygwin 3.4.10 by the Cygwin contributors is under LGPL-3.0-or-later with
  its linking exception. Complete notices are in `licenses/local-bypass`.
  Corresponding source archives accompany local packages in `sources/`.
  Compatible modified libraries may be substituted; Windows driver signing
  requirements still apply.
- ByeDPI, hufrea, revision `e2684772fbda45f2ff4fc220922a010370534216`:
  https://github.com/hufrea/byedpi . MIT license, sources and build instructions
  are retained under `third_party/byedpi`; Android native build script is
  `scripts/build-byedpi-native.ps1`.
- Integration reference: romanvht/ByeByeDPI, revision
  `e0061427e7d1fea14b4178c908c5f8c2d60d8b3f`,
  https://github.com/romanvht/ByeByeDPI . No application code was copied.

## OpenFlux

The Android transport adapter includes a source subset of OpenFlux pinned to
`edcf77a1848a72370cfba9f346d3b897b61e7e7d` under `../third_party/openflux-core`.
It is licensed under GNU GPL v3.0-or-later. Original notices and the upstream
license remain in that directory; the local integration and source modifications
are described in `../openflux-tunnel/README.md`. The distributed release source must
include this code, its build scripts and the dependency/module version pins.

- Upstream: <https://github.com/p1neappleXpress/OpenFlux>
- License: GNU GPL v3.0-or-later
- Initial supported carrier: cups.online collaborative editing rooms

## sing-box / libbox

The Android app links against the pinned `com.github.singbox-android:libbox:1.14.1`
artifact. It is based on sing-box and is distributed under GNU GPL v3.0-or-later.

- Upstream: <https://github.com/SagerNet/sing-box>
- Android library: <https://github.com/singbox-android/libbox>
- License: GNU GPL v3.0-or-later

The corresponding source and license notices must remain available to users of
any binary distributed from this repository. DEYTTT is an independent project
and is not affiliated with, endorsed by, or an official SagerNet application.

## AmneziaWG Android tunnel

The app vendors the official `amnezia-vpn/amneziawg-android` repository as a
pinned Git submodule and compiles its `tunnel` sources and native userspace
backend. The Android tunnel module is distributed under Apache License 2.0;
its nested native dependencies retain their own upstream notices.
The build keeps the upstream submodule unchanged and generates a small
DEYTTT-owned source overlay for the Android foreground-service lifecycle;
the original Apache-2.0 copyright and license header are retained in the
generated source.

- Upstream: <https://github.com/amnezia-vpn/amneziawg-android>
- Protocol backend: <https://github.com/amnezia-vpn/amneziawg-go>
- License: Apache License 2.0 (Android tunnel module)

DEYTTT is an independent project and is not an official Amnezia application.
