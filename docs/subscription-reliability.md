# Subscription Loading Reliability

Both Android (`app/src/main/java/space/deytt/connect/subscription/`) and Desktop (`windows/DeyttConnect.Windows/Services/`) share the same subscription and device-slot contract with `vpn-admin`.

## Device Slot & Session Contract

- Authenticated requests to `/sub/token/{token}` identify the client with `X-Deytt-Client: deytt-connect`, a stable installation `X-HWID`, platform/device metadata, and `X-TG-App-Token`.
- Server-side `deytt_app_devices` grants **1 mobile slot** (`android`, `ios`, `ipados`) and **1 desktop slot** (`windows`, `linux`, `macos`) per active VPN account, independent of `happ_devices`.
- Explicit errors (`401 session_expired`, `403 device_blocked`, `403 subscription_inactive`, `409 app_device_limit_reached`) stop cached profile reuse and prompt re-authentication or slot release rather than silently dropping to a broken state.

## Failure & Storage Handling

- **Read-only retries**: Transient DNS/socket/HTTP failures retry up to three times with bounded `Retry-After` handling (`SubscriptionRetryPolicy`); mutating Telegram POST actions are never replayed automatically.
- **Transport safety**: Strict TLS certificate and hostname validation (`SubscriptionHostPolicy`); subscription redirects are never followed and bearer tokens are never sent to unexpected origins/ports.
- **Validation before commit**:
  - Android (`ProfileValidator`, `AtomicSubscriptionFile`, `SubscriptionStore`) validates the full sing-box profile and route catalog before atomically swapping active files with an undo journal. Optional AmneziaWG failures retain only same-subscription AWG profiles.
  - Desktop (`WindowsSubscriptionImportCoordinator`, `WindowsSubscriptionProfileNormalizer`, `WindowsImportedSubscriptionStore`) validates and normalizes sing-box / Xray / AWG routes in parallel before committing preferences and route caches (`WindowsRouteCatalog`).
- **Concurrency & privacy**: Session mutations and subscription commits share a lock so stale responses cannot overwrite newer logins. Only safe stage/error codes are stored or reported (e.g. via `POST /api/tg/app-events`), never raw tokens, URLs, or profile bodies.

## Verification Commands

- **Android unit & lint**:
  ```sh
  ./android/gradlew -p android :app:testDebugUnitTest :app:lintDebug
  ```
- **Android isolated device QA**:
  ```sh
  ./android/gradlew -p android :app:assembleDebug :app:assembleDebugAndroidTest -PisolatedQa=true
  adb install -r app/build/outputs/apk/debug/app-arm64-v8a-debug.apk
  adb install -r app/build/outputs/apk/androidTest/debug/app-debug-androidTest.apk
  adb shell am instrument -w space.deytt.connect.qa.test/space.deytt.connect.SubscriptionReliabilityInstrumentation
  adb uninstall space.deytt.connect.qa.test
  adb uninstall space.deytt.connect.qa
  ```
- **Windows / Desktop suites**:
  ```powershell
  dotnet test windows/DeyttConnect.Protocol.Tests/DeyttConnect.Protocol.Tests.csproj
  dotnet test windows/DeyttConnect.Windows.Tests/DeyttConnect.Windows.Tests.csproj
  dotnet test windows/DeyttConnect.Windows.HeadlessTests/DeyttConnect.Windows.HeadlessTests.csproj
  ```
- Distributable APKs must be built **without** `-PisolatedQa=true` and verified with `scripts/release.py`.
