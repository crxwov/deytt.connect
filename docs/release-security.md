# Release Signing, Packaging & Verification

## Android Distribution Contract

- Public APKs use the `release` build type with Java and native debugging disabled (`isDebuggable = false`, `isJniDebuggable = false`). `assembleRelease` produces unsigned artifacts; signing is an explicit verified step via `scripts/release.py`.
- Each release publishes one universal APK (`app-universal-release.apk`, mirrored as `connect-android-<version>.apk`) covering `arm64-v8a`, `armeabi-v7a`, and `x86_64`, keeping size below the updater's `120 MiB` budget (note: if local builds exceed `120 MiB`, verify symbol stripping and ABI filters before mirror upload).
- Required Android permissions: `BIND_VPN_SERVICE`, foreground service notifications, and `REQUEST_INSTALL_PACKAGES` for explicit user-confirmed in-app updates. Accessibility, SMS, contacts, and device-admin permissions are never requested.
- Packaged native engines: `libwg-go.so` / `libdeytt-awg.so` (`awg-tunnel`), `libopenflux_jni.so` (`openflux-tunnel`), `libl3ap_jni.so` (`l3ap-tunnel`), `libbox` (`1.14.1`), `libXray.aar`, and ByeDPI; unused `libwg.so` / `libwg-quick.so` root tools are excluded.

### Android Signing Identity & Build

`release/signing-policy.json` pins the standard signing certificate fingerprints (`API 24–27` previous standard signer + `API 28+` successor with `release/signing-lineage.bin`; `release/signing-lineage-legacy.bin` is retained only for historical recovery). Private keystores and password files must never be committed.

Use JDK 17, Android SDK `compileSdk = 35` / build-tools `35.0.0`, NDK `26.1.10909125`, and pinned Go `1.26.6` (`scripts/fetch-libxray.sh android` and [`openflux-tunnel/README.md`](../openflux-tunnel/README.md)):

```sh
./android/gradlew -p android :app:testDebugUnitTest :app:lintRelease :app:assembleRelease \
  --no-daemon --console=plain --max-workers=2

python3 scripts/release.py sign \
  app/build/outputs/apk/release/app-release-unsigned.apk \
  --output output/release/app-universal-release.apk \
  --keystore /secure/signing/release.p12 \
  --password-file /secure/signing/release.password \
  --legacy-keystore /secure/signing/previous-standard.p12 \
  --legacy-key-alias deytt-connect \
  --legacy-password-env DEYTT_LEGACY_PASSWORD \
  --expected-version <version> --expected-version-code <code_int>

python3 scripts/release.py verify output/release/app-universal-release.apk
```

`scripts/release.py` rejects debuggable APKs, unexpected package IDs (`space.deytt.connect` vs `.qa`), missing AWG/OpenFlux/`libl3ap_jni.so` native libraries, unstripped/legacy tools, bad alignment, or mismatched certificates, and outputs a `.sha256` sidecar. Gradle verifies dependency checksums and wrapper integrity; never pass `--write-verification-metadata` to bypass a verification error.

---

## Windows & Linux Desktop Packaging

- **Engine build (`windows/scripts/build-engine.sh`)**: Builds the pinned Amnezia Box commit (`16724484cfa00d9b2c14d8280dc055564e2e12ba`, `with_awg` tag) for `win-x64` (`DeyttVpnEngine.exe`) or `linux-x64` (`sing-box`) and writes `DeyttVpnEngine.sha256` + `source/VPN-ENGINE-SOURCE.txt`. `scripts/prepare-awg-windows.py` prepares the pinned patched Go SDK without altering a shared Go install.
- **Windows MSI & Portable (`windows/installer/README.md`, `windows/scripts/`)**:
  - `windows/installer/Build-Msi.ps1` builds `DEYTTConnect-Windows-<version>.msi` (published and mirrored as `connect-windows-<version>.msi`, with Microsoft WebView2 Evergreen bootstrapper signature validation and WiX ICE checks).
  - `windows/scripts/package-windows-portable.ps1` packages `deytt-connect-<version>-portable.zip` from a staged package containing `build-info.json` (`Write-PackageProvenance.ps1`).
  - `scripts/vendor-local-bypass.py` & `scripts/package-local-bypass-sources.py` retain Flowseal / `zapret2` (`winws2`), WinDivert, Cygwin, and ByeDPI licenses under `licenses/local-bypass/` and source archives under `sources/`.
- **Linux x86_64 packages (`windows/scripts/Build-LinuxPackages.ps1`)**:
  - Publishes self-contained `linux-x64` UI + systemd daemon (`deytt-connect.service` + `deytt-connect.socket`), bundles the verified Amnezia Box `DeyttVpnEngine` and `xray`, and packages `.deb`, `.rpm`, and `.pkg.tar.zst` via `nfpm` (`windows/linux/nfpm.yaml`) with `.sha256` sidecars (omitting Windows-only `local-bypass` / `winws2` files).

### Windows MSI Detached Ed25519 Signing

Every Windows MSI distributed via in-app updates is signed offline with Ed25519 over the domain-separated payload `deytt-connect-windows-msi-v1:<sha256_hex_lower>`. Private keys stay strictly outside git and servers:

```sh
python3 scripts/release.py sign-msi path/to/connect-windows-<version>.msi \
  --key /secure/signing/windows-msi-ed25519.key

python3 scripts/release.py verify-msi path/to/connect-windows-<version>.msi \
  --signature path/to/connect-windows-<version>.msi.sig \
  --public-key /secure/signing/windows-msi-ed25519.pub
```

`update.json` carries `windows_msi_signature` (synced by `sync_connect_releases.py` from a `.sig` asset, an inline `msi-sig:<base64>` marker in the GitHub release body, or `--msi-sig-file`). `WindowsUpdateClient` embeds the 32-byte Ed25519 public key and verifies the signature both after download and immediately before launching `msiexec.exe`.

Detached Ed25519 signing protects the in-app update channel against mirror or metadata tampering; it is independent of Windows Authenticode / SmartScreen code signing.

---

## Device Checks & Vendor Review

Before public release, verify upgrades over the previous signed installer, data retention, cold start, subscription import, and real tunnel HTTPS egress on hardware. Keep build artifacts under `E:\projects\deytt\build` and sync public releases to `deytt.space/connect/releases/` (`update.json` + GitHub `connect./<version>` release).

Release signing does not imply Play Protect, Samsung Auto Blocker, or Xiaomi scanner approval; never disable OS protections or upload private profiles/secrets to third-party scanners.
