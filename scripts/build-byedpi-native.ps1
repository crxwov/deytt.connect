$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path $PSScriptRoot
$sdkRoot = Join-Path $env:LOCALAPPDATA 'Android\Sdk'
$clangRoot = Join-Path $sdkRoot 'ndk\26.1.10909125\toolchains\llvm\prebuilt\windows-x86_64\bin'
$sourceRoot = Join-Path $repoRoot 'third_party\byedpi'
$expectedRevision = 'e2684772fbda45f2ff4fc220922a010370534216'
if ((Get-Content (Join-Path $sourceRoot 'REVISION') -Raw).Trim() -ne $expectedRevision) { throw 'Unexpected ByeDPI revision' }
$manifest = Get-Content (Join-Path $sourceRoot 'SHA256SUMS.json') -Raw | ConvertFrom-Json
foreach ($entry in $manifest.PSObject.Properties) {
    if ((Get-FileHash (Join-Path $sourceRoot $entry.Name) -Algorithm SHA256).Hash.ToLowerInvariant() -ne $entry.Value) {
        throw "ByeDPI hash mismatch: $($entry.Name)"
    }
}
$sources = @('packets.c', 'main.c', 'conev.c', 'proxy.c', 'desync.c', 'mpool.c', 'extend.c') | ForEach-Object { Join-Path $sourceRoot $_ }
$sources += Join-Path $PSScriptRoot 'native\byedpi-entry.c'
foreach ($abi in @(
    @{Name='arm64-v8a'; Target='aarch64-linux-android24'},
    @{Name='armeabi-v7a'; Target='armv7a-linux-androideabi24'},
    @{Name='x86_64'; Target='x86_64-linux-android24'}
)) {
    $outputDir = Join-Path $repoRoot "app\src\main\jniLibs\$($abi.Name)"
    New-Item -ItemType Directory -Force $outputDir | Out-Null
    # A PIE executable named .so is extracted by the Android native-library installer.
    & (Join-Path $clangRoot 'clang.exe') "--target=$($abi.Target)" -D_DEFAULT_SOURCE -Dmain=byedpi_main -std=c99 -O2 -fPIE -pie '-Wl,-z,max-page-size=16384' "-I$sourceRoot" @sources -o (Join-Path $outputDir 'libbyedpi.so')
    if ($LASTEXITCODE -ne 0) { throw "ByeDPI build failed: $($abi.Name)" }
}
