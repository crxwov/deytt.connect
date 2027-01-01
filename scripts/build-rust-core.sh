#!/usr/bin/env bash
set -euo pipefail

repo_root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
manifest="$repo_root/rust/deytt-core/Cargo.toml"
target_dir="$repo_root/rust/deytt-core/target/release"
out_dir="$repo_root/windows/DeyttConnect.Protocol/native/linux-x64"

echo "Building deytt-core (release)..."
cargo build --release --manifest-path "$manifest"

so_path="$target_dir/libdeytt_core.so"
if [[ ! -f "$so_path" ]]; then
  echo "Expected native library not found: $so_path" >&2
  exit 1
fi

mkdir -p "$out_dir"
cp -f "$so_path" "$out_dir/libdeytt_core.so"
size_kb="$(awk -v b="$(wc -c < "$out_dir/libdeytt_core.so")" 'BEGIN { printf "%.1f", b / 1024 }')"
echo "Copied libdeytt_core.so (${size_kb} KB) -> $out_dir/libdeytt_core.so"
