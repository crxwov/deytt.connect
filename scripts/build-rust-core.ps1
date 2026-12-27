$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$manifest = Join-Path $repoRoot 'rust\deytt-core\Cargo.toml'
$targetDir = Join-Path $repoRoot 'rust\deytt-core\target\release'
$outDir = Join-Path $repoRoot 'windows\DeyttConnect.Protocol\native\win-x64'

Write-Host "Building deytt-core (release)..."
cargo build --release --manifest-path $manifest
if ($LASTEXITCODE -ne 0) {
    throw "cargo build failed with exit code $LASTEXITCODE"
}

$dll = Join-Path $targetDir 'deytt_core.dll'
if (-not (Test-Path -LiteralPath $dll -PathType Leaf)) {
    throw "Expected native library not found: $dll"
}

New-Item -ItemType Directory -Force -Path $outDir | Out-Null
$dest = Join-Path $outDir 'deytt_core.dll'
Copy-Item -LiteralPath $dll -Destination $dest -Force
$sizeKb = [Math]::Round((Get-Item -LiteralPath $dest).Length / 1KB, 1)
Write-Host "Copied deytt_core.dll ($sizeKb KB) -> $dest"
