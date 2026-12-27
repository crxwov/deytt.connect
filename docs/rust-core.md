# Shared Rust Core (`rust/deytt-core`)

`rust/deytt-core` is the shared pure-logic Rust crate for `deytt./connect`. It holds platform-independent validation, configuration assembly, route-tag parsing, and scoring rules so Windows and Android can share one implementation without duplicating edge cases.

## Modules

| Module | Purpose |
|---|---|
| `src/lib.rs` | Shared domain, canonical UUID (`D`), TLS fingerprint, and selector helpers |
| `src/route_region.rs` | `route:<CC>:<PROTOCOL>` tag parsing, country-code checks, and flag emoji formatting |
| `src/local_bypass.rs` | Zapret2 local strategy catalog and tie-breaking recommender |
| `src/probe_scoring.rs` | Latency statistics (median/summary) and latency/throughput route grading |
| `src/cdn_lte.rs` | `route:DE:LTE` metadata validation, attachment, Xray config builder, and sing-box port rewriting |
| `src/xray_route.rs` | `deytt.xray_routes` validation, host discovery, and sing-box/Xray runtime preparation |
| `src/ffi.rs` | C ABI entry points returning JSON envelopes (`{"ok": ...}` or `{"err": "..."}`) |
| `src/jni_bridge.rs` | Android JNI placeholder (gated under `#[cfg(target_os = "android")]`) |

## C ABI Contract

Every exported function in `src/ffi.rs` takes UTF-8 null-terminated `*const c_char` arguments (nullable for optional parameters) and returns a heap-allocated UTF-8 JSON string:

- Success: `{"ok": <value>}`
- Error: `{"err": "<message>"}`

Callers must release every returned pointer with `deytt_core_free_string(ptr)`.

Network I/O stays outside the crate: DNS resolution and ephemeral loopback port reservation are performed by the host (`C#` / `Kotlin`) and passed into `deytt-core` as plain values/maps so the Rust core stays deterministic and fast to test.

## Windows Build & Integration

Build the release DLL (`deytt_core.dll`) with:

```powershell
powershell -ExecutionPolicy Bypass -File scripts/build-rust-core.ps1
```

The script compiles `rust/deytt-core` and copies `target/release/deytt_core.dll` to `windows/DeyttConnect.Protocol/native/win-x64/deytt_core.dll` (gitignored). `DeyttConnect.Protocol.csproj` runs this script automatically on Windows when the DLL is missing and copies it to every consuming output directory. `NativeCore.cs` wraps the C ABI symbols via P/Invoke.

Run unit tests with:

```powershell
cargo test --manifest-path rust/deytt-core/Cargo.toml
```

## Android Integration (Next Step)

Android cross-compilation is not yet enabled on the Windows build host because `rustup` and Android Rust targets (`aarch64-linux-android`, `armv7-linux-androideabi`, `x86_64-linux-android`) are not installed. Once installed with `cargo-ndk`, build `libdeytt_core.so` per ABI into `app/src/main/jniLibs/` and wire Kotlin via `src/jni_bridge.rs` or UniFFI.
