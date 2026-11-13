#!/usr/bin/env bash
# Copies the LLVM libc++ runtime that WebGPUSharp's Linux Dawn binary needs into a publish folder,
# so the app runs on machines without those packages. Fedora/RHEL (dnf) only; on other distros
# install libc++1/libc++abi1/libunwind from the package manager instead.
# Usage: eng/bundle-libcxx.sh <publish-dir>
set -euo pipefail
dest="${1:?usage: $0 <publish-dir>}"
work="$(mktemp -d)"; trap 'rm -rf "$work"' EXIT
( cd "$work" && dnf download --arch "$(uname -m)" libcxx libcxxabi llvm-libunwind >/dev/null )
for rpm in "$work"/*.rpm; do (cd "$work" && rpm2cpio "$rpm" | cpio -idm --quiet); done
cp -L "$work"/usr/lib64/libc++.so.1 "$work"/usr/lib64/libc++abi.so.1 "$work"/usr/lib64/libunwind.so.1 "$dest"/
echo "bundled libc++ runtime into $dest (LLVM, Apache-2.0 WITH LLVM-exception)"
